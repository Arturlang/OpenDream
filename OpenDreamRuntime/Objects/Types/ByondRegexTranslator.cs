using System.Globalization;
using System.Linq;
using System.Text;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime.Objects.Types;

/// <summary>
/// Converts a BYOND regular expression to an equivalent .NET pattern, and rejects what BYOND rejects with its messages.
/// BYOND's syntax: . ^ $ \A \Z [..] [^..] \b \B (..) (?:..) (?=..) (?!..) (?&lt;=..) (?&lt;!..) \1-\9, greedy and lazy
/// quantifiers, {n} {n,} {n,m}, \xNN \uNNNN \UNNNNNN, \d \D \w \W \s \S \l \L. Other escaped characters are literals.
/// \d \w \b are ASCII. \s and the negated escapes and . do not match \r or \n. $ and \Z match only at the end, or before
/// \r or \n with the m flag. The i flag folds single characters only. Look-behind must have a fixed length in bytes.
/// 9 groups at most.
/// </summary>
public sealed class ByondRegexTranslator {
    private const int MaxGroups = 9;
    private const int MaxRepeat = 1_000_000;
    private const string WordClass = "[A-Za-z0-9_]";

    private static readonly (int, int)[] Digits = [('0', '9')];
    private static readonly (int, int)[] Letters = [('A', 'Z'), ('a', 'z')];
    private static readonly (int, int)[] Word = [('0', '9'), ('A', 'Z'), ('_', '_'), ('a', 'z')];
    private static readonly (int, int)[] Space = [('\t', '\t'), (0x0B, 0x0C), (' ', ' ')];
    private static readonly (int, int)[] LineBreak = [('\n', '\n'), ('\r', '\r')];
    private static readonly (int, int)[] AnyButLineBreaks = Complement(LineBreak);

    private readonly string _pattern;
    private readonly bool _ignoreCase, _multiline;
    private int _pos;
    private int _groups;

    public int GroupCount => _groups;

    private ByondRegexTranslator(string pattern, bool ignoreCase, bool multiline) {
        _pattern = pattern;
        _ignoreCase = ignoreCase;
        _multiline = multiline;
    }

    /// <summary>The .NET pattern for a BYOND pattern. Throws a DMException with BYOND's message for a bad pattern.</summary>
    public static string Translate(string pattern, bool ignoreCase, bool multiline, out int groupCount) {
        var translator = new ByondRegexTranslator(pattern, ignoreCase, multiline);
        string result = translator.ParseAlternation(out _);
        if (translator._pos < pattern.Length) // Only a stray ) stops the top level early
            throw Fail("unmatched ()");

        groupCount = translator._groups;
        return result;
    }

    private static DMException Fail(string message) => new($"Regex fail: {message}");

    private bool AtEnd => _pos >= _pattern.Length;

    private int Peek() => char.IsSurrogatePair(_pattern, _pos) ? char.ConvertToUtf32(_pattern, _pos) : _pattern[_pos];

    private int Next() {
        int c = Peek();
        _pos += c > 0xFFFF ? 2 : 1;
        return c;
    }

    /// <summary>Branches separated by |, up to a ) or the end. width is the fixed length, or -1 when it varies.</summary>
    private string ParseAlternation(out int width) {
        var builder = new StringBuilder();
        width = ParseSequence(builder);
        while (!AtEnd && Peek() == '|') {
            _pos++;
            builder.Append('|');
            int branchWidth = ParseSequence(builder);
            if (branchWidth != width)
                width = -1;
        }

        return builder.ToString();
    }

    private int ParseSequence(StringBuilder builder) {
        int width = 0;
        while (!AtEnd && Peek() != '|' && Peek() != ')') {
            int atomStart = _pos;
            string atom = ParseAtom(out int atomWidth);
            if (!AtEnd && IsQuantifier(Peek())) {
                if (IsAssertion(atomStart) && Peek() != '?')
                    throw Fail("* + {} operand could be empty");
                atom = $"(?:{atom}){ParseQuantifier(atomWidth, out atomWidth)}";
                if (!AtEnd && IsQuantifier(Peek()))
                    throw Fail("nested *?+");
            }

            builder.Append(atom);
            width = width < 0 || atomWidth < 0 ? -1 : width + atomWidth;
        }

        return width;
    }

    private static bool IsQuantifier(int c) => c is '*' or '+' or '?' or '{';

    /// <summary>Whether the atom at start matches no text: an anchor or a look-around.</summary>
    private bool IsAssertion(int start) {
        string atom = _pattern[start..];
        return atom[0] is '^' or '$' || atom.StartsWith("(?=") || atom.StartsWith("(?!") || atom.StartsWith("(?<") ||
               atom.StartsWith(@"\b") || atom.StartsWith(@"\B") || atom.StartsWith(@"\A") || atom.StartsWith(@"\Z");
    }

    private string ParseQuantifier(int atomWidth, out int width) {
        int c = Next();
        string quantifier;
        width = -1;
        switch (c) {
            case '*': quantifier = "*"; break;
            case '+': quantifier = "+"; break;
            case '?': quantifier = "?"; break;
            default: {
                long min = ReadNumber(), max;
                if (!AtEnd && Peek() == '}') {
                    max = min;
                } else if (!AtEnd && Peek() == ',') {
                    _pos++;
                    max = !AtEnd && char.IsAsciiDigit(_pattern[_pos]) ? ReadNumber() : -1;
                    if (AtEnd || Peek() != '}')
                        throw Fail("expected comma or closing brace");
                } else {
                    throw Fail("expected comma or closing brace");
                }

                _pos++;
                if (max >= 0 && max < min)
                    throw Fail("invalid repeat {n,m}");
                if (min > MaxRepeat)
                    quantifier = "{0}(?!)";
                else if (max < 0 || max > MaxRepeat)
                    quantifier = $"{{{min},}}";
                else
                    quantifier = min == max ? $"{{{min}}}" : $"{{{min},{max}}}";

                if (min == max && atomWidth >= 0)
                    width = (int)(atomWidth * min);
                break;
            }
        }

        if (!AtEnd && Peek() == '?') {
            _pos++;
            quantifier += "?";
        }

        return quantifier;
    }

    private long ReadNumber() {
        long value = 0;
        while (!AtEnd && char.IsAsciiDigit(_pattern[_pos]))
            value = Math.Min(value * 10 + (_pattern[_pos++] - '0'), long.MaxValue / 20);
        return value;
    }

    private string ParseAtom(out int width) {
        int c = Next();
        width = 1;
        switch (c) {
            case '(':
                return ParseGroup(out width);
            case '[':
                return EmitSet(ParseClass(), out width);
            case '.':
                return EmitSet(AnyButLineBreaks, out width);
            case '^':
                width = 0;
                return _multiline ? "(?<![^\\r\\n])" : "^";
            case '$':
                width = 0;
                return _multiline ? "(?=[\\r\\n]|\\z)" : "\\z";
            case '*' or '+' or '?' or '{':
                throw Fail("? + * or { follows nothing");
            case '\\':
                return ParseEscape(out width);
            default:
                return EmitLiteral(c, out width);
        }
    }

    private string ParseGroup(out int width) {
        string open = "(";
        bool lookBehind = false, capturing = false;
        if (!AtEnd && Peek() == '?') {
            _pos++;
            string rest = _pattern[_pos..];
            if (rest.StartsWith(':')) {
                open = "(?:";
                _pos++;
            } else if (rest.StartsWith('=') || rest.StartsWith('!')) {
                open = "(?" + rest[0];
                _pos++;
            } else if (rest.StartsWith("<=") || rest.StartsWith("<!")) {
                open = "(?" + rest[..2];
                lookBehind = true;
                _pos += 2;
            } else {
                throw Fail("? + * or { follows nothing");
            }
        } else {
            if (++_groups > MaxGroups)
                throw Fail("too many ()");
            capturing = true;
        }

        string inner = ParseAlternation(out int innerWidth);
        if (AtEnd)
            throw Fail("unterminated ()");
        _pos++; // )
        if (lookBehind && innerWidth < 0)
            throw Fail("illegal lookbehind (non-constant length)");

        width = open.Length > 1 && open != "(?:" ? 0 : innerWidth;
        if (capturing)
            return $"({inner})";
        return open + inner + ")";
    }

    private string ParseEscape(out int width) {
        width = 1;
        if (AtEnd)
            throw Fail("trailing \\");

        int c = Next();
        switch (c) {
            case 'b':
                width = 0;
                return $"(?:(?<={WordClass})(?!{WordClass})|(?<!{WordClass})(?={WordClass}))";
            case 'B':
                width = 0;
                return $"(?:(?<={WordClass})(?={WordClass})|(?<!{WordClass})(?!{WordClass}))";
            case 'A':
                width = 0;
                return "^";
            case 'Z':
                width = 0;
                return "\\z";
            case >= '1' and <= '9':
                if (c - '0' > _groups)
                    throw Fail("illegal backreference");
                width = -1;
                // A group that did not take part matches nothing
                return _ignoreCase ? $"(?({c - '0'})(?i:\\{c - '0'}))" : $"(?({c - '0'})\\{c - '0'})";
        }

        var set = EscapeSet(c);
        return set != null ? EmitSet(set, out width) : EmitLiteral(EscapedCharacter(c), out width);
    }

    /// <summary>The set for a class escape such as \d, or null for an escape that is one character.</summary>
    private static (int, int)[]? EscapeSet(int c) => c switch {
        'd' => Digits,
        'D' => Complement([..Digits, ..LineBreak]),
        'w' => Word,
        'W' => Complement([..Word, ..LineBreak]),
        's' => Space,
        'S' => Complement([..Space, ..LineBreak]),
        'l' => Letters,
        'L' => Complement([..Letters, ..LineBreak]),
        _ => null
    };

    /// <summary>The character an escape such as \n or \x41 stands for. Unknown escapes are the character itself.</summary>
    private int EscapedCharacter(int c) {
        switch (c) {
            case 'n': return '\n';
            case 't': return '\t';
            case 'r': return '\r';
            case 'f': return '\f';
            case 'v': return '\v';
            case 'x': return ReadHex(c, 2);
            case 'u': return ReadHex(c, 4);
            case 'U': return ReadHex(c, 6);
            default: return c;
        }
    }

    private int ReadHex(int letter, int digits) {
        int start = _pos;
        while (_pos < _pattern.Length && _pos - start < digits && char.IsAsciiHexDigit(_pattern[_pos]))
            _pos++;
        string hex = _pattern[start.._pos];
        if (hex.Length < digits) // The message shows the character that is not a hex digit too
            throw Fail($"bad escape {(char)letter}{hex}{(_pos < _pattern.Length ? _pattern[_pos] : "")}");

        int value = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (value > 0x10FFFF)
            throw Fail($"bad escape {(char)letter}{hex}");
        return value;
    }

    private (int, int)[] ParseClass() {
        bool negate = false;
        if (!AtEnd && Peek() == '^') {
            negate = true;
            _pos++;
        }

        var ranges = new List<(int, int)>();
        bool first = true;
        while (true) {
            if (AtEnd)
                throw Fail("unmatched []");

            int c = Next();
            if (c == ']' && !first)
                break;
            first = false;

            int low;
            if (c == '\\') {
                if (AtEnd)
                    throw Fail("unmatched []");
                int escaped = Next();
                var set = EscapeSet(escaped);
                if (set != null) {
                    ranges.AddRange(set);
                    continue;
                }

                low = EscapedCharacter(escaped);
            } else {
                low = c;
            }

            int high = low;
            if (_pos + 1 < _pattern.Length && Peek() == '-' && _pattern[_pos + 1] != ']') {
                _pos++;
                int end = Next();
                if (end == '\\') {
                    if (AtEnd)
                        throw Fail("unmatched []");
                    end = EscapedCharacter(Next());
                }

                if (end < low)
                    throw Fail("invalid [] range");
                high = end;
            }

            ranges.Add((low, high));
        }

        var result = Normalize(_ignoreCase ? FoldCase(ranges) : ranges);
        return negate ? Complement(result) : result;
    }

    private string EmitLiteral(int c, out int width) {
        width = Utf8Length(c);
        if (c is >= 0xD800 and <= 0xDFFF) // A lone surrogate is never in valid text
            return "(?!)";
        if (_ignoreCase) {
            var folded = FoldCase([(c, c)]);
            if (folded.Count > 1)
                return EmitSet(Normalize(folded), out _);
        }

        return EscapeChar(c);
    }

    private static int Utf8Length(int c) => c switch { < 0x80 => 1, < 0x800 => 2, < 0x10000 => 3, _ => 4 };

    private static string EscapeChar(int c) {
        if (c > 0xFFFF)
            return char.ConvertFromUtf32(c);
        if (char.IsAsciiLetterOrDigit((char)c) || c == '_' || c == ' ')
            return ((char)c).ToString();
        return $"\\u{c:X4}";
    }

    /// <summary>Adds the simple upper and lower case form of each character in small ranges.</summary>
    private static List<(int, int)> FoldCase(List<(int, int)> ranges) {
        var result = new List<(int, int)>(ranges);
        foreach (var (low, high) in ranges) {
            if (high - low > 0x3000)
                continue;
            for (int c = low; c <= high; c++) {
                if (c is >= 0xD800 and <= 0xDFFF)
                    continue;
                string s = char.ConvertFromUtf32(c);
                foreach (var other in new[] { s.ToUpperInvariant(), s.ToLowerInvariant() }) {
                    if (other != s && other.Length == s.Length)
                        result.Add((char.ConvertToUtf32(other, 0), char.ConvertToUtf32(other, 0)));
                }
            }
        }

        return result;
    }

    private static (int, int)[] Normalize(IEnumerable<(int, int)> ranges) {
        var sorted = ranges.OrderBy(r => r.Item1).ToList();
        var merged = new List<(int, int)>();
        foreach (var (low, high) in sorted) {
            if (merged.Count > 0 && low <= merged[^1].Item2 + 1)
                merged[^1] = (merged[^1].Item1, Math.Max(merged[^1].Item2, high));
            else
                merged.Add((low, high));
        }

        return merged.ToArray();
    }

    /// <summary>Every code point not in ranges. Surrogate code points are never in a set.</summary>
    private static (int, int)[] Complement(IEnumerable<(int, int)> ranges) {
        var result = new List<(int, int)>();
        int next = 0;
        foreach (var (low, high) in Normalize(ranges.Append((0xD800, 0xDFFF)))) {
            if (low > next)
                result.Add((next, low - 1));
            next = Math.Max(next, high + 1);
        }

        if (next <= 0x10FFFF)
            result.Add((next, 0x10FFFF));
        return result.ToArray();
    }

    /// <summary>
    /// A .NET pattern that matches one code point of the set. Characters past U+FFFF match as a whole surrogate pair.
    /// A set counts as one unit in a look-behind, whatever the length of its members.
    /// </summary>
    private static string EmitSet((int, int)[] ranges, out int width) {
        width = 1;

        var bmp = new StringBuilder();
        var astral = new List<string>();
        foreach (var (low, high) in ranges) {
            if (low < 0xD800)
                AppendRange(bmp, low, Math.Min(high, 0xD7FF));
            if (high >= 0xE000 && low <= 0xFFFF)
                AppendRange(bmp, Math.Max(low, 0xE000), Math.Min(high, 0xFFFF));
            if (high >= 0x10000)
                astral.Add(EmitAstralRange(Math.Max(low, 0x10000), high));
        }

        var alternatives = new List<string>();
        if (bmp.Length > 0)
            alternatives.Add($"[{bmp}]");
        alternatives.AddRange(astral);
        return alternatives.Count switch {
            0 => "(?!)",
            1 => alternatives[0],
            _ => $"(?:{string.Join('|', alternatives)})"
        };
    }

    private static void AppendRange(StringBuilder builder, int low, int high) {
        builder.Append($"\\u{low:X4}");
        if (high > low)
            builder.Append($"-\\u{high:X4}");
    }

    private static string EmitAstralRange(int low, int high) {
        string lowPair = char.ConvertFromUtf32(low), highPair = char.ConvertFromUtf32(high);
        string Unit(char c) => $"\\u{(int)c:X4}";
        if (lowPair[0] == highPair[0])
            return $"{Unit(lowPair[0])}[{Unit(lowPair[1])}-{Unit(highPair[1])}]";

        var parts = new List<string> { $"{Unit(lowPair[0])}[{Unit(lowPair[1])}-\\uDFFF]" };
        if (highPair[0] - lowPair[0] > 1)
            parts.Add($"[{Unit((char)(lowPair[0] + 1))}-{Unit((char)(highPair[0] - 1))}][\\uDC00-\\uDFFF]");
        parts.Add($"{Unit(highPair[0])}[\\uDC00-{Unit(highPair[1])}]");
        return $"(?:{string.Join('|', parts)})";
    }
}
