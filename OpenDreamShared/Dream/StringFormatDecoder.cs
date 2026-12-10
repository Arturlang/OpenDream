using System.Text;

namespace OpenDreamShared.Dream;

public static class StringFormatDecoder {
    /// <summary>
    /// Refer to DMCompiler.Bytecode.StringFormatEncoder for documentation (can't cref cross-project)
    /// </summary>
    private static readonly ushort FormatPrefix = 0xFF00;

    private static readonly StringBuilder UnformattedStringBuilder = new();

    /// <returns>The string with all formatting characters removed (the same string when it has none).</returns>
    public static string RemoveFormatting(string input) {
        // Most text has no format characters: give it back as it is, with no new string
        int first = 0;
        while (first < input.Length && (input[first] & FormatPrefix) != FormatPrefix)
            first++;
        if (first == input.Length)
            return input;

        UnformattedStringBuilder.Clear();
        UnformattedStringBuilder.EnsureCapacity(input.Length); // Trying to keep it to one malloc here
        foreach(char c in input) {
            ushort bytes = c;
            if((bytes & FormatPrefix) != FormatPrefix)
                UnformattedStringBuilder.Append(c);
        }

        return UnformattedStringBuilder.ToString();
    }

    // StringFormatEncoder.FormatSuffix.Proper and Improper
    private const char ProperMarker = (char)0xFF10;
    private const char ImproperMarker = (char)0xFF11;
    private static readonly char[] NounMarkers = { ProperMarker, ImproperMarker };

    /// <summary>
    /// The string with no \proper and \improper markers (the same string when it has none).
    /// BYOND removes them when text is put in text ("[t]", jointext()); other macros stay.
    /// </summary>
    public static string RemoveNounMarkers(string input) {
        if (input.IndexOfAny(NounMarkers) < 0)
            return input;

        return input.Replace(ProperMarker.ToString(), string.Empty).Replace(ImproperMarker.ToString(), string.Empty);
    }
}
