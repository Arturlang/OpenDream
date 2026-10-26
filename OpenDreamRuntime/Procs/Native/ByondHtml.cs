using System.Text;
using OpenDreamShared.Dream;

namespace OpenDreamRuntime.Procs.Native;

/// <summary>
/// html_encode() and html_decode() as BYOND does them. Encoding escapes only &amp; &lt; &gt; " ' and removes text
/// macros. An &amp; in a URL (scheme://, up to whitespace, a quote, &lt; or &gt;) stays as it is. Decoding knows the
/// named entities for Latin-1 characters (&amp;nbsp; is a plain space) and numeric entities for 32-126 and 160-255 only.
/// </summary>
public static class ByondHtml {
    public static string Encode(string text) {
        text = StringFormatDecoder.RemoveFormatting(text);
        var builder = new StringBuilder(text.Length + 16);
        bool inUrl = false;
        for (int i = 0; i < text.Length; i++) {
            char c = text[i];
            if (c is ' ' or '\t' or '\n' or '\r' or '"' or '\'' or '<' or '>')
                inUrl = false;
            else if (!inUrl && char.IsAsciiLetter(c) && (i == 0 || !char.IsAsciiLetterOrDigit(text[i - 1])))
                inUrl = StartsUrl(text, i);

            switch (c) {
                case '&' when !inUrl: builder.Append("&amp;"); break;
                case '<': builder.Append("&lt;"); break;
                case '>': builder.Append("&gt;"); break;
                case '"': builder.Append("&#34;"); break;
                case '\'': builder.Append("&#39;"); break;
                default: builder.Append(c); break;
            }
        }

        return builder.ToString();
    }

    /// <summary>Whether a URL scheme ("letters://") starts at index.</summary>
    private static bool StartsUrl(string text, int index) {
        int i = index;
        while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] is '+' or '-' or '.'))
            i++;
        return i > index && text.AsSpan(i).StartsWith("://");
    }

    public static string Decode(string text) {
        if (!text.Contains('&'))
            return text;

        var builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++) {
            int end = text[i] == '&' ? text.IndexOf(';', i + 1) : -1;
            string? decoded = end > i ? DecodeEntity(text.AsSpan(i + 1, end - i - 1)) : null;
            if (decoded == null) {
                builder.Append(text[i]);
                continue;
            }

            builder.Append(decoded);
            i = end;
        }

        return builder.ToString();
    }

    private static string? DecodeEntity(ReadOnlySpan<char> name) {
        if (name.Length == 0)
            return null;
        if (name[0] != '#') {
            // Named entities: only those for Latin-1 characters, and &nbsp; is a plain space
            string named = System.Net.WebUtility.HtmlDecode($"&{name};");
            if (named.Length != 1 || named[0] is < ' ' or > 'ÿ' || named[0] == '&' && !name.SequenceEqual("amp"))
                return null;
            return named[0] == ' ' ? " " : named;
        }

        if (name.Length < 2)
            return null;

        int code;
        if (name[1] == 'x') {
            if (!int.TryParse(name[2..], System.Globalization.NumberStyles.AllowHexSpecifier, null, out code))
                return null;
        } else if (!int.TryParse(name[1..], System.Globalization.NumberStyles.None, null, out code)) {
            return null;
        }

        return code switch {
            >= 32 and <= 126 => ((char)code).ToString(),
            160 => " ",
            >= 161 and <= 254 => ((char)code).ToString(),
            255 => "�",
            _ => null
        };
    }
}
