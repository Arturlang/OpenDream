namespace OpenDreamRuntime.Procs.Native;

/// <summary>
/// Positions in a text as BYOND counts them: UTF-8 bytes for procs without "_char", code points for the "_char"
/// procs. Converts 0-based unit offsets to UTF-16 indexes and back.
/// </summary>
public readonly struct TextUnits {
    private readonly string _text;
    private readonly int[]? _codePoints; // UTF-16 index of each code point, then text.Length
    private readonly bool _ascii;

    public readonly int Length;

    public TextUnits(string text, bool codePoints) {
        _text = text;
        _ascii = ByteText.IsAscii(text);
        if (_ascii) {
            Length = text.Length;
        } else if (codePoints) {
            var offsets = new List<int>(text.Length + 1);
            for (int i = 0; i < text.Length; i += char.IsSurrogatePair(text, i) ? 2 : 1)
                offsets.Add(i);
            offsets.Add(text.Length);
            _codePoints = offsets.ToArray();
            Length = _codePoints.Length - 1;
        } else {
            Length = ByteText.Length(text);
        }
    }

    /// <summary>The UTF-16 index of unit offset unit, moved forward to a character start when it falls inside one.</summary>
    public int ToCharIndex(int unit) {
        unit = Math.Clamp(unit, 0, Length);
        if (_ascii)
            return unit;
        if (_codePoints != null)
            return _codePoints[unit];

        return ByteText.CharIndexAtOrAfter(_text, unit);
    }

    /// <summary>The UTF-16 index of unit offset unit, moved back to a character start when it falls inside one.</summary>
    public int ToCharIndexFloor(int unit) {
        unit = Math.Clamp(unit, 0, Length);
        if (_ascii)
            return unit;
        if (_codePoints != null)
            return _codePoints[unit];

        return ByteText.CharIndexAtOrBefore(_text, unit);
    }

    /// <summary>The length of text in the same units.</summary>
    public static int UnitLength(string text, bool codePoints) {
        if (ByteText.IsAscii(text))
            return text.Length;
        if (!codePoints)
            return ByteText.Length(text);

        int count = 0;
        for (int i = 0; i < text.Length; i += char.IsSurrogatePair(text, i) ? 2 : 1)
            count++;
        return count;
    }

    /// <summary>The unit offset of UTF-16 index charIndex.</summary>
    public int ToUnit(int charIndex) {
        if (_ascii)
            return charIndex;
        if (_codePoints != null) {
            int found = Array.BinarySearch(_codePoints, charIndex);
            return found >= 0 ? found : ~found;
        }

        return ByteText.ByteOffset(_text, charIndex);
    }
}
