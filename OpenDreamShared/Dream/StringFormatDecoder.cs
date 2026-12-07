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
}
