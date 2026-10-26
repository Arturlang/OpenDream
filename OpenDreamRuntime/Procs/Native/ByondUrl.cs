using System.Text;

namespace OpenDreamRuntime.Procs.Native;

/// <summary>
/// URL encoding as BYOND does it. Format 0 (url_encode's default, and params) keeps letters, digits and -_. only,
/// writes a space as + and a line break as %0d%0a. Format 1 also keeps ~+&amp;=?/:!*@,; and writes a space as %20.
/// Hex digits are lower case. Decoding reads bytes that are not valid UTF-8 as Windows-1252, one byte at a time.
/// </summary>
public static class ByondUrl {
    private const string HexDigits = "0123456789abcdef";

    /// <summary>The characters Windows-1252 has at 0x80-0x9F. Bytes it leaves unused stay as the same code point.</summary>
    private static readonly char[] Windows1252High = [
        '€', '\u0081', '‚', 'ƒ', '„', '…', '†', '‡',
        'ˆ', '‰', 'Š', '‹', 'Œ', '\u008D', 'Ž', '\u008F',
        '\u0090', '‘', '’', '“', '”', '•', '–', '—',
        '˜', '™', 'š', '›', 'œ', '\u009D', 'ž', 'Ÿ'
    ];

    /// <summary>Format 1 also keeps a % that already starts an escape, and writes a line break as %0a.</summary>
    public static string Encode(string text, bool format1 = false) {
        var builder = new StringBuilder(text.Length * 3);
        byte[] bytes = ByteText.Encode(text);
        for (int i = 0; i < bytes.Length; i++) {
            byte b = bytes[i];
            char c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ||
                format1 && c is '~' or '+' or '&' or '=' or '?' or '/' or ':' or '!' or '*' or '@' or ',' or ';') {
                builder.Append(c);
            } else if (c == ' ') {
                builder.Append(format1 ? "%20" : "+");
            } else if (format1 && c == '%' && i + 2 < bytes.Length && char.IsAsciiHexDigit((char)bytes[i + 1]) && char.IsAsciiHexDigit((char)bytes[i + 2])) {
                builder.Append(c);
            } else if (c == '\n' && !format1) {
                builder.Append("%0d%0a");
            } else {
                builder.Append('%').Append(HexDigits[b >> 4]).Append(HexDigits[b & 0xF]);
            }
        }

        return builder.ToString();
    }

    /// <summary>Reverses <see cref="Encode"/>. + is a space. %00 and a % without two hex digits stay as they are.</summary>
    public static string Decode(string text) {
        if (text.IndexOfAny(['%', '+']) < 0)
            return text;

        var bytes = new List<byte>(text.Length);
        for (int i = 0; i < text.Length; i++) {
            char c = text[i];
            if (c == '+') {
                bytes.Add((byte)' ');
            } else if (c == '%' && i + 2 < text.Length &&char.IsAsciiHexDigit(text[i + 1]) && char.IsAsciiHexDigit(text[i + 2]) &&
                       (text[i + 1] != '0' || text[i + 2] != '0')) {
                bytes.Add((byte)Convert.ToInt32(text.Substring(i + 1, 2), 16));
                i += 2;
            } else if (c < 0x80) {
                bytes.Add((byte)c);
            } else {
                int length = char.IsSurrogatePair(text, i) ? 2 : 1;
                bytes.AddRange(ByteText.Encode(text.Substring(i, length)));
                i += length - 1;
            }
        }

        return DecodeBytes(bytes);
    }

    /// <summary>UTF-8 text, with bytes that are not valid UTF-8 read as Windows-1252</summary>
    internal static string DecodeBytes(byte[] bytes) => DecodeBytes(new List<byte>(bytes));

    private static string DecodeBytes(List<byte> bytes) {
        var builder = new StringBuilder(bytes.Count);
        var decoder = new UTF8Encoding(false, true);
        for (int i = 0; i < bytes.Count;) {
            byte b = bytes[i];
            int length = b switch { < 0x80 => 1, >= 0xC2 and < 0xE0 => 2, >= 0xE0 and < 0xF0 => 3, >= 0xF0 and < 0xF5 => 4, _ => 0 };
            if (length > 1 && i + length <= bytes.Count) {
                try {
                    builder.Append(decoder.GetString(bytes.GetRange(i, length).ToArray()));
                    i += length;
                    continue;
                } catch (ArgumentException) {
                    // Not valid UTF-8, so the lead byte is read alone below
                }
            }

            builder.Append(b is >= 0x80 and < 0xA0 ? Windows1252High[b - 0x80] : (char)b);
            i++;
        }

        return builder.ToString();
    }
}
