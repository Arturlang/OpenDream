using System.Globalization;
using System.Text;
using JetBrains.Annotations;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamRuntime.Procs.DebugAdapter.Protocol;

namespace OpenDreamRuntime.Procs.DebugAdapter;

/// <summary>
/// Reads values for watch, hover, the debug console, breakpoint conditions and log points. No DM code runs:
/// a path (a.b[1]["key"]), a literal, and one comparison (== != &lt; &gt; &lt;= &gt;=) or a leading !.
/// </summary>
internal sealed partial class DreamDebugManager {
    private void HandleRequestEvaluate(DebugAdapterClient client, RequestEvaluate req) {
        DMProcState? frame = null;
        if (req.Arguments.FrameId is { } frameId && _stackFramesById.TryGetValue(frameId, out var weak) &&
            weak.TryGetTarget(out var state))
            frame = state as DMProcState;

        try {
            using var value = Evaluate(req.Arguments.Expression, frame);
            req.Respond(client, DescribeValue(req.Arguments.Expression, value, req.Arguments.Expression));
        } catch (Exception e) {
            req.RespondError(client, e.Message);
        }
    }

    private bool EvaluateCondition(string condition, DMProcState state) {
        using var value = Evaluate(condition, state);
        return value.IsTruthy();
    }

    private string InterpolateLogMessage(string message, DMProcState state) {
        var builder = new StringBuilder();
        int i = 0;
        while (i < message.Length) {
            int open = message.IndexOf('{', i);
            int close = open < 0 ? -1 : message.IndexOf('}', open);
            if (open < 0 || close < 0) {
                builder.Append(message, i, message.Length - i);
                break;
            }

            builder.Append(message, i, open - i);
            try {
                using var value = Evaluate(message.Substring(open + 1, close - open - 1), state);
                builder.Append(value.Stringify());
            } catch (Exception e) {
                builder.Append($"<{e.Message}>");
            }

            i = close + 1;
        }

        return builder.ToString();
    }

    [MustDisposeResource]
    private DreamValue Evaluate(string expression, DMProcState? frame) {
        var parser = new ExpressionReader(expression.Trim());
        var result = EvaluateComparison(ref parser, frame);
        if (!parser.AtEnd) {
            result.Dispose();
            throw new Exception($"Cannot read \"{parser.Rest}\": only paths, literals and one comparison");
        }

        return result;
    }

    [MustDisposeResource]
    private DreamValue EvaluateComparison(ref ExpressionReader parser, DMProcState? frame) {
        bool not = parser.TryRead("!") && !parser.Peek("=");
        using var left = EvaluateOperand(ref parser, frame);
        if (not)
            return new DreamValue(left.IsTruthy() ? 0 : 1);

        string? op = null;
        foreach (var candidate in new[] { "==", "!=", "<=", ">=", "<", ">" }) {
            if (parser.TryRead(candidate)) {
                op = candidate;
                break;
            }
        }

        if (op == null) {
            var copy = left;
            copy.IncRef();
            return copy;
        }

        using var right = EvaluateOperand(ref parser, frame);
        bool result = op switch {
            "==" => left.Equals(right),
            "!=" => !left.Equals(right),
            "<" => DreamOps.IsLessThan(left, right),
            ">" => DreamOps.IsGreaterThan(left, right),
            "<=" => !DreamOps.IsGreaterThan(left, right),
            _ => !DreamOps.IsLessThan(left, right),
        };

        return new DreamValue(result ? 1 : 0);
    }

    [MustDisposeResource]
    private DreamValue EvaluateOperand(ref ExpressionReader parser, DMProcState? frame) {
        if (parser.TryReadString(out var text))
            return new DreamValue(text);
        if (parser.TryReadNumber(out var number))
            return new DreamValue(number);

        string name = parser.ReadIdentifier() ?? throw new Exception($"Expected a name at \"{parser.Rest}\"");
        var value = ResolveName(name, frame, ref parser);

        while (true) {
            if (parser.TryRead(".")) {
                string member = parser.ReadIdentifier() ?? throw new Exception($"Expected a name after '.' at \"{parser.Rest}\"");
                var next = ReadMember(value, member);
                value.Dispose();
                value = next;
            } else if (parser.TryRead("[")) {
                DreamValue key;
                try {
                    key = EvaluateOperand(ref parser, frame);
                } catch {
                    value.Dispose();
                    throw;
                }

                using (key) {
                    if (!parser.TryRead("]")) {
                        value.Dispose();
                        throw new Exception("Expected ']'");
                    }

                    var next = ReadIndex(value, key);
                    value.Dispose();
                    value = next;
                }
            } else {
                return value;
            }
        }
    }

    [MustDisposeResource]
    private DreamValue ResolveName(string name, DMProcState? frame, ref ExpressionReader parser) {
        switch (name) {
            case "null":
                return DreamValue.Null;
            case "world":
                return Owned(_dreamManager.WorldInstance);
            case "global":
                if (!parser.TryRead("."))
                    throw new Exception("Expected global.<name>");
                string globalName = parser.ReadIdentifier() ?? throw new Exception("Expected a name after global.");
                return ReadGlobal(globalName) ?? throw new Exception($"No global var \"{globalName}\"");
        }

        if (frame != null) {
            if (name == "src")
                return Owned(frame.Instance);
            if (name == "usr")
                return Owned(frame.Usr);

            foreach (var (local, value) in frame.DebugLocals()) {
                if (local == name) {
                    value.IncRef();
                    return value;
                }
            }

            foreach (var (argument, value) in frame.DebugArguments()) {
                if (argument == name) {
                    value.IncRef();
                    return value;
                }
            }

            if (frame.Instance is { Deleted: false } src && src.TryGetVariable(name, out var srcValue))
                return srcValue;
        }

        return ReadGlobal(name) ?? throw new Exception($"No var \"{name}\" here");
    }

    /// <summary>A value the caller disposes</summary>
    private static DreamValue Owned(DreamObject? obj) {
        var value = new DreamValue(obj);
        value.IncRef();
        return value;
    }

    private DreamValue? ReadGlobal(string name) {
        int index = _dreamManager.GlobalNames.IndexOf(name);
        if (index < 0)
            return null;

        var value = _dreamManager.Globals[index];
        value.IncRef();
        return value;
    }

    [MustDisposeResource]
    private static DreamValue ReadMember(DreamValue owner, string member) {
        if (!owner.TryGetValueAsDreamObject(out var obj) || obj == null)
            throw new Exception($"Cannot read .{member} of {owner}");
        if (obj.Deleted)
            throw new Exception($"Cannot read .{member} of a deleted object");
        if (!obj.TryGetVariable(member, out var value))
            throw new Exception($"{owner} has no var \"{member}\"");
        return value;
    }

    [MustDisposeResource]
    private static DreamValue ReadIndex(DreamValue owner, DreamValue key) {
        if (!owner.TryGetValueAsDreamList(out var list))
            throw new Exception($"{owner} is not a list");
        return list.GetValue(key);
    }

    private ref struct ExpressionReader(string text) {
        private int _pos;

        public bool AtEnd {
            get {
                SkipSpace();
                return _pos >= text.Length;
            }
        }

        public string Rest => text[Math.Min(_pos, text.Length)..];

        private void SkipSpace() {
            while (_pos < text.Length && char.IsWhiteSpace(text[_pos]))
                _pos++;
        }

        public bool Peek(string token) {
            SkipSpace();
            return string.CompareOrdinal(text, _pos, token, 0, token.Length) == 0;
        }

        public bool TryRead(string token) {
            if (!Peek(token))
                return false;
            _pos += token.Length;
            return true;
        }

        public string? ReadIdentifier() {
            SkipSpace();
            int start = _pos;
            while (_pos < text.Length && (char.IsLetterOrDigit(text[_pos]) || text[_pos] == '_'))
                _pos++;
            return _pos > start && !char.IsDigit(text[start]) ? text[start.._pos] : null;
        }

        public bool TryReadNumber(out float number) {
            SkipSpace();
            int start = _pos;
            if (_pos < text.Length && text[_pos] == '-')
                _pos++;
            while (_pos < text.Length && (char.IsDigit(text[_pos]) || text[_pos] == '.'))
                _pos++;
            if (_pos > start && float.TryParse(text[start.._pos], NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                return true;

            _pos = start;
            number = 0;
            return false;
        }

        public bool TryReadString(out string value) {
            SkipSpace();
            value = string.Empty;
            if (_pos >= text.Length || (text[_pos] != '"' && text[_pos] != '\''))
                return false;

            char quote = text[_pos];
            int end = text.IndexOf(quote, _pos + 1);
            if (end < 0)
                return false;

            value = text[(_pos + 1)..end];
            _pos = end + 1;
            return true;
        }
    }
}
