using System.Text;
using System.Text.RegularExpressions;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Procs.Native;

namespace OpenDreamRuntime.Objects.Types;

public sealed class DreamObjectRegex(DreamObjectDefinition objectDefinition) : DreamObject(objectDefinition) {
    private const int CacheLimit = 2048;
    private static readonly Dictionary<(string, bool, bool), (Regex, int)> Cache = new();

    public Regex Regex = null!;
    public bool IsGlobal;
    public int GroupCount;

    public override void Initialize(DreamProcArguments args) {
        base.Initialize(args);

        var pattern = args.GetArgument(0);
        if (pattern.TryGetValueAsDreamObject<DreamObjectRegex>(out var copyFrom)) {
            Regex = copyFrom.Regex;
            IsGlobal = copyFrom.IsGlobal;
            GroupCount = copyFrom.GroupCount;
            using var name = copyFrom.GetVariable("name");
            using var copiedFlags = copyFrom.GetVariable("flags");
            SetVariable("name", name);
            SetVariable("flags", copiedFlags);
            return;
        }

        if (!pattern.TryGetValueAsString(out var patternString))
            throw new DMException("Invalid regex");

        var flags = args.GetArgument(1);
        if (flags.TryGetValueAsFloat(out var mode) && (int)mode > 0)
            throw new DMException("Unknown regex operation");

        flags.TryGetValueAsString(out var flagsString);
        Compile(patternString, flagsString);
        SetVariable("name", pattern);
        SetVariable("flags", string.IsNullOrEmpty(flagsString) ? DreamValue.Null : flags);
    }

    /// <summary>Sets the pattern this regex matches. Throws a DMException with BYOND's message for a bad pattern.</summary>
    public void Compile(string pattern, string? flags) {
        IsGlobal = HasFlag(flags, 'g');
        (Regex, GroupCount) = GetRegex(pattern, HasFlag(flags, 'i'), HasFlag(flags, 'm'));
    }

    /// <summary>Checks a pattern ahead of creating a regex, so regex() reports a bad pattern to its caller.</summary>
    public static void Validate(string pattern, string? flags) {
        GetRegex(pattern, HasFlag(flags, 'i'), HasFlag(flags, 'm'));
    }

    private static bool HasFlag(string? flags, char flag) =>
        flags != null && flags.Contains(flag, StringComparison.OrdinalIgnoreCase);

    /// <summary>A group's text. A group that did not take part, or matched nothing, is null.</summary>
    private static DreamValue GroupValue(Group group) =>
        group.Success && group.Length > 0 ? new DreamValue(group.Value) : DreamValue.Null;

    private static (Regex, int) GetRegex(string pattern, bool ignoreCase, bool multiline) {
        var key = (pattern, ignoreCase, multiline);
        if (Cache.TryGetValue(key, out var cached))
            return cached;

        string translated = ByondRegexTranslator.Translate(pattern, ignoreCase, multiline, out int groupCount);
        var options = RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
        Regex regex;
        try {
            regex = new Regex(translated, options);
        } catch (ArgumentException e) {
            throw new DMException($"Regex fail: {e.Message}");
        }

        if (Cache.Count >= CacheLimit)
            Cache.Clear();
        return Cache[key] = (regex, groupCount);
    }

    /// <summary>
    /// The first match that starts in [start, end), in BYOND positions of units. A match may run past end.
    /// An empty match may also be at end.
    /// </summary>
    private Match? MatchAt(string haystack, TextUnits units, int start, int end) {
        if (start < 1 || start > units.Length + 1 || end < start)
            return null;

        var match = Regex.Match(haystack, units.ToCharIndex(start - 1));
        if (!match.Success)
            return null;

        int position = units.ToUnit(match.Index) + 1;
        if (position > end || (position == end && match.Length > 0))
            return null;
        return match;
    }

    /// <summary>
    /// /regex.Find() with start and end already made positive. A match sets index, match and group. A global regex
    /// also sets text, and next: after the match, or null when there is none. Returns the position of the match, or 0.
    /// </summary>
    public int Find(string haystack, int start, int end, bool codePoints) {
        var units = new TextUnits(haystack, codePoints);
        if (IsGlobal)
            SetVariable("text", new DreamValue(haystack));

        var match = MatchAt(haystack, units, start, end);
        if (match == null) {
            if (IsGlobal)
                SetVariable("next", DreamValue.Null);
            return 0;
        }

        int index = units.ToUnit(match.Index) + 1;
        SetVariable("index", new DreamValue(index));
        SetVariable("match", new DreamValue(match.Value));
        if (GroupCount > 0) {
            var groups = ObjectTree.CreateList(GroupCount);
            for (int i = 1; i <= GroupCount; i++)
                groups.AddValue(GroupValue(match.Groups[i]));
            SetVariable("group", new DreamValue(groups));
            groups.DecRef();
        } else {
            SetVariable("group", DreamValue.Null);
        }

        if (IsGlobal) {
            int next = units.ToUnit(match.Index + match.Length) + 1;
            SetVariable("next", new DreamValue(match.Length == 0 ? next + 1 : next));
        }

        return index;
    }

    /// <summary>
    /// /regex.Replace() with start and end already made positive: the first match, or every match for a global
    /// regex. A non-global regex sets text, and index and next in bytes. Bad positions change nothing.
    /// A proc replacement is called with the match and groups.
    /// </summary>
    public string Replace(string haystack, DreamValue replacement, int start, int end, bool codePoints) {
        var units = new TextUnits(haystack, codePoints);
        if (start > units.Length + 1 || end < start)
            return haystack;

        replacement.TryGetValueAsProc(out var proc);
        string text = proc != null || replacement.IsNull ? string.Empty : replacement.Stringify();

        var result = new StringBuilder(haystack.Length);
        int position = 0, index = 0, next = 0;
        int searchFrom = start;
        Match? match;
        while ((match = MatchAt(haystack, units, searchFrom, end)) != null) {
            result.Append(haystack, position, match.Index - position);
            string replaced = proc != null ? CallReplacementProc(proc, match) : ExpandReplacement(text, haystack, match);
            result.Append(replaced);
            position = match.Index + match.Length;
            if (!IsGlobal) {
                index = ByteText.ByteOffset(haystack, match.Index) + 1;
                next = index + ByteText.Length(replaced);
                break;
            }

            if (match.Length == 0) {
                if (position >= haystack.Length)
                    break;
                int step = char.IsSurrogatePair(haystack, position) ? 2 : 1;
                result.Append(haystack, position, step);
                position += step;
            }

            searchFrom = units.ToUnit(position) + 1;
        }

        result.Append(haystack, position, haystack.Length - position);
        string replacedText = result.ToString();
        if (!IsGlobal) {
            SetVariable("text", new DreamValue(replacedText));
            SetVariable("index", index > 0 ? new DreamValue(index) : DreamValue.Null);
            SetVariable("next", index > 0 ? new DreamValue(next) : DreamValue.Null);
        }

        return replacedText;
    }

    /// <summary>
    /// Replacement text with $1-$9, $0 or $&amp; (the match), $` (before it), $' (after it) and $$ filled in.
    /// $ before another character is dropped.
    /// </summary>
    private string ExpandReplacement(string replacement, string haystack, Match match) {
        if (!replacement.Contains('$'))
            return replacement;

        var builder = new StringBuilder(replacement.Length);
        for (int i = 0; i < replacement.Length; i++) {
            char c = replacement[i];
            if (c != '$' || i + 1 >= replacement.Length) {
                builder.Append(c);
                continue;
            }

            char code = replacement[i + 1];
            switch (code) {
                case >= '1' and <= '9':
                    int group = code - '0';
                    if (group <= GroupCount && match.Groups[group].Success)
                        builder.Append(match.Groups[group].Value);
                    break;
                case '0' or '&':
                    builder.Append(match.Value);
                    break;
                case '`':
                    builder.Append(haystack, 0, match.Index);
                    break;
                case '\'':
                    builder.Append(haystack, match.Index + match.Length, haystack.Length - match.Index - match.Length);
                    break;
                case '$':
                    builder.Append('$');
                    break;
                default:
                    builder.Append(code);
                    break;
            }

            i++;
        }

        return builder.ToString();
    }

    /// <summary>Calls a replacement proc with the match, then each group up to the last group that matched.</summary>
    private string CallReplacementProc(DreamProc proc, Match match) {
        int lastGroup = 0;
        for (int i = 1; i <= GroupCount; i++) {
            if (match.Groups[i].Success)
                lastGroup = i;
        }

        var args = new DreamValue[lastGroup + 1];
        args[0] = new DreamValue(match.Value);
        for (int i = 1; i <= lastGroup; i++)
            args[i] = match.Groups[i].Success ? new DreamValue(match.Groups[i].Value) : DreamValue.Null;

        // TODO: BYOND runs the proc in the current thread and kills it if it sleeps
        using var result = proc.Spawn(this, new DreamProcArguments(args));
        return result.IsNull ? string.Empty : result.Stringify();
    }

    /// <summary>REGEX_QUOTE: text with each regex special character escaped.</summary>
    public static string Quote(string text) {
        var builder = new StringBuilder(text.Length);
        foreach (char c in text) {
            switch (c) {
                case '\t': builder.Append("\\t"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\\' or '^' or '$' or '.' or '|' or '?' or '*' or '+' or '(' or ')' or '[' or ']' or '{' or '}':
                    builder.Append('\\').Append(c);
                    break;
                default: builder.Append(c); break;
            }
        }

        return builder.ToString();
    }
}
