using System.Linq;
using System.Text;

namespace OpenDreamRuntime.Procs.Native;

/// <summary>
/// BYOND's view of a text as UTF-8 bytes. Its procs without "_char" (length, copytext, findtext...) count bytes.
/// A lone surrogate is 3 bytes, as BYOND stores it. A slice that cuts a character turns each broken run of bytes
/// into one U+FFFD. Pure ASCII text, where bytes and chars are the same, takes the fast paths.
/// </summary>
public static class ByteText {
    public static bool IsAscii(string text) => Ascii.IsValid(text);

    public static int Length(string text) {
        if (IsAscii(text))
            return text.Length;

        int length = 0;
        for (int i = 0; i < text.Length; i++)
            length += CharBytes(text, ref i);

        return length;
    }

    private static readonly string[] AsciiChars = Enumerable.Range(0, 128).Select(c => ((char)c).ToString()).ToArray();

    /// <summary>
    /// text[byteIndex] as BYOND gives it (1-based byte index): the whole character that starts at that byte, U+FFFD
    /// for a byte inside a character, null when out of bounds.
    /// </summary>
    public static string? CharAt(string text, int byteIndex) {
        if (byteIndex < 1)
            return null;

        int i = byteIndex - 1;
        if (i < text.Length && text[i] < 0x80 && Ascii.IsValid(text.AsSpan(0, i)))
            return AsciiChars[text[i]];
        if (byteIndex > Length(text))
            return null;

        int start = CharIndex(text, i);
        if (start < 0)
            return "�";

        int count = char.IsHighSurrogate(text[start]) && start + 1 < text.Length && char.IsLowSurrogate(text[start + 1]) ? 2 : 1;
        return text.Substring(start, count);
    }

    /// <summary>The byte offset of UTF-16 index charIndex.</summary>
    public static int ByteOffset(string text, int charIndex) {
        if (IsAscii(text))
            return charIndex;

        int bytes = 0;
        for (int i = 0; i < charIndex && i < text.Length; i++)
            bytes += CharBytes(text, ref i);

        return bytes;
    }

    /// <summary>
    /// The UTF-16 index of the character that starts at byte offset byteOffset, or -1 when the offset falls inside
    /// a character. An offset at or past the end gives text.Length.
    /// </summary>
    public static int CharIndex(string text, int byteOffset) {
        if (IsAscii(text))
            return Math.Min(byteOffset, text.Length);

        int bytes = 0;
        for (int i = 0; i < text.Length; i++) {
            if (bytes == byteOffset)
                return i;

            bytes += CharBytes(text, ref i);
            if (bytes > byteOffset)
                return -1;
        }

        return text.Length;
    }

    /// <summary>The text of bytes [byteStart, byteEnd) as BYOND gives it, with cut characters as U+FFFD.</summary>
    public static string Slice(string text, int byteStart, int byteEnd) {
        if (byteEnd <= byteStart)
            return string.Empty;
        if (IsAscii(text))
            return text.Substring(byteStart, byteEnd - byteStart);

        int start = CharIndex(text, byteStart), end = CharIndex(text, byteEnd);
        if (start >= 0 && end >= 0)
            return text.Substring(start, end - start);

        byte[] bytes = Encode(text);
        return Decode(bytes.AsSpan(byteStart, Math.Min(byteEnd, bytes.Length) - byteStart));
    }

    /// <summary>UTF-8, with a lone surrogate as its own 3 bytes (WTF-8), as BYOND stores text.</summary>
    public static byte[] Encode(string text) {
        var bytes = new List<byte>(text.Length * 2);
        for (int i = 0; i < text.Length; i++) {
            int code = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                code = char.ConvertToUtf32(text[i], text[++i]);

            if (code < 0x80) {
                bytes.Add((byte)code);
            } else if (code < 0x800) {
                bytes.Add((byte)(0xC0 | (code >> 6)));
                bytes.Add((byte)(0x80 | (code & 0x3F)));
            } else if (code < 0x10000) {
                bytes.Add((byte)(0xE0 | (code >> 12)));
                bytes.Add((byte)(0x80 | ((code >> 6) & 0x3F)));
                bytes.Add((byte)(0x80 | (code & 0x3F)));
            } else {
                bytes.Add((byte)(0xF0 | (code >> 18)));
                bytes.Add((byte)(0x80 | ((code >> 12) & 0x3F)));
                bytes.Add((byte)(0x80 | ((code >> 6) & 0x3F)));
                bytes.Add((byte)(0x80 | (code & 0x3F)));
            }
        }

        return bytes.ToArray();
    }

    /// <summary>The reverse of <see cref="Encode"/>. Each run of bytes that is not a whole character becomes one U+FFFD.</summary>
    public static string Decode(ReadOnlySpan<byte> bytes) {
        var builder = new StringBuilder(bytes.Length);
        bool inBadRun = false;
        int i = 0;
        while (i < bytes.Length) {
            int length = SequenceLength(bytes[i]);
            int code = length > 0 && i + length <= bytes.Length ? DecodeSequence(bytes.Slice(i, length)) : -1;
            if (code < 0) {
                if (!inBadRun)
                    builder.Append('�');
                inBadRun = true;
                i++;
                continue;
            }

            inBadRun = false;
            if (code >= 0x10000)
                builder.Append(char.ConvertFromUtf32(code));
            else
                builder.Append((char)code);
            i += length;
        }

        return builder.ToString();
    }

    private static int SequenceLength(byte lead) => lead switch {
        < 0x80 => 1,
        >= 0xC2 and < 0xE0 => 2,
        >= 0xE0 and < 0xF0 => 3,
        >= 0xF0 and < 0xF5 => 4,
        _ => 0
    };

    private static int DecodeSequence(ReadOnlySpan<byte> sequence) {
        int code = sequence.Length switch {
            1 => sequence[0],
            2 => sequence[0] & 0x1F,
            3 => sequence[0] & 0x0F,
            _ => sequence[0] & 0x07
        };

        for (int i = 1; i < sequence.Length; i++) {
            if ((sequence[i] & 0xC0) != 0x80)
                return -1;
            code = (code << 6) | (sequence[i] & 0x3F);
        }

        int minimum = sequence.Length switch { 2 => 0x80, 3 => 0x800, 4 => 0x10000, _ => 0 };
        return code < minimum || code > 0x10FFFF ? -1 : code;
    }

    /// <summary>The UTF-16 index of the first character starting at or after byte offset byteOffset.</summary>
    public static int CharIndexAtOrAfter(string text, int byteOffset) {
        if (IsAscii(text))
            return Math.Clamp(byteOffset, 0, text.Length);

        int bytes = 0;
        for (int i = 0; i < text.Length; i++) {
            if (bytes >= byteOffset)
                return i;
            bytes += CharBytes(text, ref i);
        }

        return text.Length;
    }

    /// <summary>The UTF-16 index of the last character starting at or before byte offset byteOffset.</summary>
    public static int CharIndexAtOrBefore(string text, int byteOffset) {
        if (IsAscii(text))
            return Math.Clamp(byteOffset, 0, text.Length);

        int bytes = 0, last = 0;
        for (int i = 0; i < text.Length; i++) {
            if (bytes > byteOffset)
                return last;
            last = i;
            bytes += CharBytes(text, ref i);
        }

        return bytes > byteOffset ? last : text.Length;
    }

    /// <summary>The bytes of the character at text[i]. Advances i past the low half of a surrogate pair.</summary>
    private static int CharBytes(string text, ref int i) {
        char c = text[i];
        if (c < 0x80)
            return 1;
        if (c < 0x800)
            return 2;
        if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) {
            i++;
            return 4;
        }

        return 3;
    }
}
