using System.Globalization;
using System.Linq;
using System.Text;
using OpenDreamRuntime.Objects;
using OpenDreamRuntime.Objects.Types;
using OpenDreamShared.Dream;

namespace OpenDreamRuntime.Procs.Native;

/// <summary>
/// json_encode() and json_decode() as in BYOND, which do not follow the JSON standard in all ways.
/// </summary>
internal static class ByondJson {
    public const int PrettyPrint = 1;
    public const int EncodeStrict = 2;
    public const int DecodeStrict = 1;
    public const int AllowComments = 2;

    private const int MaxDepth = 20;

    /// <summary>
    /// Pretty output indents with tabs and separates items with ", \n". Text keys are quoted and number keys are not.
    /// Strict output allows only text keys. Non-ASCII characters are always escaped. Negative flags are 0.
    /// </summary>
    public static string Encode(DreamValue value, int flags, DMProcState? state) {
        if (flags < 0)
            flags = 0;

        // One builder and set are kept. An operator"" can call json_encode() again while one runs: that one makes new.
        if (_encoding) {
            var builder = new StringBuilder();
            new Encoder(builder, (flags & PrettyPrint) != 0, (flags & EncodeStrict) != 0, state, new HashSet<IDreamList>()).Write(value, 0);
            return builder.ToString();
        }

        _encoding = true;
        var kept = _keptBuilder ??= new StringBuilder();
        var open = _keptOpen ??= new HashSet<IDreamList>();
        try {
            kept.Clear();
            open.Clear();
            new Encoder(kept, (flags & PrettyPrint) != 0, (flags & EncodeStrict) != 0, state, open).Write(value, 0);
            return kept.ToString();
        } finally {
            _encoding = false;
            if (kept.Capacity > 1 << 16)
                _keptBuilder = null;
            open.Clear();
        }
    }

    [ThreadStatic] private static bool _encoding;
    [ThreadStatic] private static StringBuilder? _keptBuilder;
    [ThreadStatic] private static HashSet<IDreamList>? _keptOpen;

    /// <summary>With no flags, comments are allowed. Negative flags are 0.</summary>
    public static DreamValue Decode(string? json, int? flags, DreamObjectTree objectTree) {
        flags = flags switch {
            null => AllowComments,
            < 0 => 0,
            _ => flags
        };

        return new Decoder(json ?? "", (flags & DecodeStrict) != 0, (flags & AllowComments) != 0, objectTree).DecodeAll();
    }

    /// <param name="open">The lists that are written now. A list inside itself is null.</param>
    private readonly struct Encoder(StringBuilder builder, bool pretty, bool strict, DMProcState? state, HashSet<IDreamList> open) {
        public void Write(DreamValue value, int depth) {
            if (depth >= MaxDepth) {
                builder.Append("null");
                return;
            }

            if (value.TryGetValueAsFloat(out var number)) {
                WriteNumber(number);
            } else if (value.TryGetValueAsString(out var text)) {
                WriteString(text);
            } else if (value.TryGetValueAsType(out var type)) {
                WriteString(type.Path);
            } else if (value.TryGetValueAsProc(out var proc)) {
                WriteString(proc.ToString());
            } else if (value.TryGetValueAsIDreamList(out var list)) {
                WriteList(list, depth);
            } else if (value.TryGetValueAsDreamResource(out var resource)) {
                WriteString(resource.ResourcePath ?? "");
            } else if (value.TryGetValueAsDreamObject(out var dreamObject)) {
                switch (dreamObject) {
                    case null:
                        builder.Append("null");
                        break;
                    case DreamObjectMatrix matrix:
                        // A matrix is an array of its six values, on one line also when pretty
                        builder.Append('[');
                        bool first = true;
                        foreach (var f in DreamObjectMatrix.EnumerateMatrix(matrix)) {
                            if (!first)
                                builder.Append(pretty ? ", " : ",");
                            first = false;
                            WriteNumber(f);
                        }

                        builder.Append(']');
                        break;
                    case DreamObjectVector vector:
                        WriteString(vector.ToString());
                        break;
                    default:
                        WriteString(ObjectText(dreamObject, value, false));
                        break;
                }
            } else {
                builder.Append("null");
            }
        }

        private void WriteList(IDreamList list, int depth) {
            if (!open.Add(list)) {
                builder.Append("null");
                return;
            }

            try {
                WriteItems(list, depth);
            } finally {
                open.Remove(list);
            }
        }

        private void WriteItems(IDreamList list, int depth) {
            bool associative = list.IsAssociative;
            var values = list.EnumerateValues().ToList();
            if (values.Count == 0) {
                builder.Append(associative ? "{}" : "[]");
                return;
            }

            builder.Append(associative ? '{' : '[');
            bool first = true;
            foreach (var item in values) {
                DreamValue association = DreamValue.Null;
                if (associative && list.ContainsKey(item)) {
                    association = list.GetValue(item);
                    // BYOND does not write vars["vars"]
                    if (association.TryGetValueAsDreamList(out var subList) && subList is DreamListVars)
                        continue;
                }

                if (!first)
                    builder.Append(',');
                if (pretty) {
                    builder.Append(first ? "\n" : " \n");
                    builder.Append('\t', depth + 1);
                }

                first = false;

                if (associative) {
                    // At the depth limit the keys are null too
                    if (depth + 1 >= MaxDepth)
                        builder.Append("null");
                    else
                        WriteKey(item);
                    builder.Append(pretty ? ": " : ":");
                    Write(association, depth + 1);
                    association.Dispose();
                } else {
                    Write(item, depth + 1);
                }
            }

            if (pretty) {
                builder.Append('\n');
                builder.Append('\t', depth);
            }

            builder.Append(associative ? '}' : ']');
        }

        /// <summary>Text keys are quoted and number keys are not. Strict output allows only text keys.</summary>
        private void WriteKey(DreamValue key) {
            if (key.TryGetValueAsString(out var text)) {
                WriteString(text);
                return;
            }

            if (strict)
                throw new DMException("JSON encoding error");

            if (key.TryGetValueAsFloat(out var number)) {
                // inf and nan keys are bare text
                if (float.IsFinite(number))
                    WriteFiniteNumber(number);
                else
                    builder.Append(new DreamValue(number).Stringify());
            } else if (key.TryGetValueAsDreamObject(out var dreamObject) && dreamObject != null) {
                WriteString(dreamObject is DreamObjectVector vector ? vector.ToString() : ObjectText(dreamObject, key, true));
            } else {
                WriteString(key.Stringify());
            }
        }

        /// <summary>The text of an object: operator"" if it has one, else "[object]". An atom key is its bare name.</summary>
        private string ObjectText(DreamObject dreamObject, DreamValue value, bool isKey) {
            if (state != null && dreamObject.TryOperatorStringify(state, out var result)) {
                using (result)
                    return result.TryGetValueAsString(out var text) ? text : result.Stringify();
            }

            if (isKey && dreamObject is DreamObjectAtom && dreamObject.TryGetVariable("name", out var name) && name.TryGetValueAsString(out var nameText))
                return StringFormatDecoder.RemoveFormatting(nameText);

            return value.Stringify();
        }

        /// <summary>Whole numbers up to 2^24 are written in full; others have 6 significant digits.</summary>
        private void WriteFiniteNumber(float number) {
            if (number == 0)
                builder.Append('0');
            else if (MathF.Abs(number) <= 16777216 && number == MathF.Truncate(number))
                builder.Append(((int)number).ToString(CultureInfo.InvariantCulture));
            else
                builder.Append(DreamProcNativeHelpers.FormatSignificant(number, 6));
        }

        private void WriteNumber(float number) {
            if (float.IsFinite(number)) {
                WriteFiniteNumber(number);
                return;
            }

            // Infinity and NaN are objects. BYOND puts a space before the value when pretty.
            string name = float.IsNaN(number)
                ? (BitConverter.SingleToInt32Bits(number) < 0 ? "-NaN" : "NaN")
                : (number > 0 ? "Infinity" : "-Infinity");
            builder.Append("{\"__number__\":\"");
            if (pretty)
                builder.Append(' ');
            builder.Append(name).Append("\"}");
        }

        private void WriteString(string text) {
            text = StringFormatDecoder.RemoveFormatting(text);
            builder.Append('"');
            foreach (var c in text) {
                switch (c) {
                    case '"': builder.Append("\\\""); break;
                    case '\\': builder.Append("\\\\"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    case '\b': builder.Append("\\b"); break;
                    case '\f': builder.Append("\\f"); break;
                    // BYOND writes other control characters as a low surrogate of the byte, and DEL as it is
                    case < ' ':
                        builder.Append("\\udc").Append(((int)c).ToString("x2"));
                        break;
                    case > '\x7f':
                        builder.Append("\\u").Append(((int)c).ToString("x4"));
                        break;
                    default:
                        builder.Append(c);
                        break;
                }
            }

            builder.Append('"');
        }
    }

    /// <summary>
    /// Outside strict mode, keys may be bare words and text may use single quotes, and NaN and Infinity are values.
    /// Text after the value gives null. Errors name the rest of the input and the 1-based character.
    /// </summary>
    private sealed class Decoder(string json, bool strict, bool comments, DreamObjectTree objectTree) {
        private const int MaxNesting = 20;

        // float.NaN has the sign bit set, which BYOND writes as -NaN
        private static readonly float PositiveNaN = BitConverter.Int32BitsToSingle(0x7FC00000);

        private int _pos;
        private int _nesting;

        public DreamValue DecodeAll() {
            var value = ReadValue();
            SkipWhitespace();
            if (_pos < json.Length && json[_pos] == '/') {
                value.Dispose();
                throw Error("Unexpected character");
            }

            if (_pos < json.Length) {
                value.Dispose();
                return DreamValue.Null;
            }

            return value;
        }

        private DMException Error(string message, int? at = null) {
            // BYOND shows at most 30 characters of the rest
            int pos = Math.Min(at ?? _pos, json.Length);
            string rest = json[pos..];
            if (rest.Length > 30)
                rest = rest[..30];
            return new DMException($"json_decode error: {message} at {rest} (character {pos + 1})");
        }

        /// <summary>
        /// Skips characters up to space, and comments when they are allowed. A comment that is not allowed is an error.
        /// </summary>
        private void SkipWhitespace() {
            while (_pos < json.Length) {
                char c = json[_pos];
                if (c <= ' ') {
                    _pos++;
                    continue;
                }

                if (c != '/' || _pos + 1 >= json.Length || json[_pos + 1] is not ('/' or '*'))
                    return;
                if (!comments)
                    throw Error("Unexpected character");

                if (json[_pos + 1] == '/') {
                    int end = json.IndexOf('\n', _pos + 2);
                    _pos = end < 0 ? json.Length : end + 1;
                } else {
                    int end = json.IndexOf("*/", _pos + 2, StringComparison.Ordinal);
                    _pos = end < 0 ? json.Length : end + 2;
                }
            }
        }

        private DreamValue ReadValue() {
            SkipWhitespace();
            if (_pos >= json.Length)
                throw Error("Unexpected character");

            char c = json[_pos];
            switch (c) {
                case '{':
                    return ReadObject();
                case '[':
                    return ReadArray();
                case '"':
                    return new DreamValue(ReadString('"'));
                case '\'':
                    if (strict)
                        throw Error("Unexpected character");
                    return new DreamValue(ReadString('\''));
                case '-':
                case >= '0' and <= '9':
                    return new DreamValue(ReadNumber());
            }

            if (!IsWordChar(c))
                throw Error("Expected value");

            int start = _pos;
            string word = ReadWord();
            switch (word) {
                case "true": return new DreamValue(1);
                case "false": return new DreamValue(0);
                case "null": return DreamValue.Null;
                case "NaN" when !strict: return new DreamValue(PositiveNaN);
                case "Infinity" when !strict: return new DreamValue(float.PositiveInfinity);
                case "undefined" when !strict: return DreamValue.Null;
                default: throw Error("Unknown value", start);
            }
        }

        private float ReadNumber() {
            int start = _pos;
            if (json[_pos] == '-') {
                _pos++;
                if (_pos >= json.Length || !char.IsAsciiDigit(json[_pos])) {
                    if (!strict && _pos < json.Length && IsWordChar(json[_pos])) {
                        string word = ReadWord();
                        if (word == "Infinity")
                            return float.NegativeInfinity;
                        if (word == "NaN")
                            return float.NaN;
                    }

                    throw Error("Bad number", start);
                }
            }

            if (json[_pos] == '0' && _pos + 1 < json.Length && char.IsAsciiDigit(json[_pos + 1]))
                throw Error("Bad number", start);

            SkipDigits();
            if (_pos < json.Length && json[_pos] == '.') {
                _pos++;
                SkipDigits();
            }

            if (_pos < json.Length && json[_pos] is 'e' or 'E') {
                int exponent = _pos + 1;
                if (exponent < json.Length && json[exponent] is '+' or '-')
                    exponent++;
                if (exponent < json.Length && char.IsAsciiDigit(json[exponent])) {
                    _pos = exponent;
                    SkipDigits();
                }
            }

            return float.Parse(json.AsSpan(start, _pos - start).TrimEnd('.'), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private void SkipDigits() {
            while (_pos < json.Length && char.IsAsciiDigit(json[_pos]))
                _pos++;
        }

        private static bool IsWordChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

        private string ReadWord() {
            int start = _pos;
            while (_pos < json.Length && IsWordChar(json[_pos]))
                _pos++;
            return json[start.._pos];
        }

        private string ReadString(char quote) {
            _pos++;
            var builder = new StringBuilder();
            while (_pos < json.Length) {
                char c = json[_pos++];
                if (c == quote)
                    return builder.ToString();
                if (c != '\\' || _pos >= json.Length) {
                    builder.Append(c);
                    continue;
                }

                char escape = json[_pos++];
                switch (escape) {
                    case 'b': builder.Append('\b'); break;
                    case 'f': builder.Append('\f'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    // A bad \u, \x or \U keeps its backslash. NUL characters are left out.
                    case 'u' or 'x':
                        if (!TryReadHex(escape == 'u' ? 4 : 2, out var code))
                            builder.Append('\\').Append(escape);
                        else if (code != '\0')
                            builder.Append(code);
                        break;
                    case 'U':
                        builder.Append("\\U");
                        break;
                    default:
                        builder.Append(escape);
                        break;
                }
            }

            // An unterminated string ends at the end of the input
            return builder.ToString();
        }

        private bool TryReadHex(int digits, out char value) {
            value = '\0';
            if (_pos + digits > json.Length)
                return false;
            foreach (var digit in json.AsSpan(_pos, digits)) {
                if (!char.IsAsciiHexDigit(digit))
                    return false;
            }

            value = (char)ushort.Parse(json.AsSpan(_pos, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            _pos += digits;
            return true;
        }

        /// <summary>Enters an array or object. More than 20 levels is an error.</summary>
        private void Enter() {
            _pos++;
            if (++_nesting > MaxNesting)
                throw Error("Maximum recursion reached");
        }

        private DreamValue ReadArray() {
            Enter();
            var list = objectTree.CreateList();
            SkipWhitespace();
            if (_pos < json.Length && json[_pos] == ']') {
                _pos++;
                _nesting--;
                return new DreamValue(list);
            }

            while (true) {
                SkipWhitespace();
                if (_pos >= json.Length)
                    throw Error("Unterminated array");
                using (var item = ReadValue())
                    list.AddValue(item);

                SkipWhitespace();
                if (_pos < json.Length && json[_pos] == ',') {
                    _pos++;
                    continue;
                }

                if (_pos < json.Length && json[_pos] == ']') {
                    _pos++;
                    _nesting--;
                    return new DreamValue(list);
                }

                throw Error("Expected comma or ]");
            }
        }

        private DreamValue ReadObject() {
            Enter();
            var list = objectTree.CreateList();
            SkipWhitespace();
            if (_pos < json.Length && json[_pos] == '}') {
                _pos++;
                _nesting--;
                return new DreamValue(list);
            }

            while (true) {
                SkipWhitespace();
                if (_pos >= json.Length)
                    throw Error("Unterminated object literal");

                string key;
                char c = json[_pos];
                if (c == '}')
                    throw Error("Expected key");
                if (c == '"' || (c == '\'' && !strict))
                    key = ReadString(c);
                else if (strict)
                    throw Error("Unexpected character");
                else
                    key = ReadWord();

                // Strict mode does not skip whitespace before the colon
                if (!strict)
                    SkipWhitespace();
                if (_pos >= json.Length || json[_pos] != ':')
                    throw Error("Expected :");

                _pos++;
                using (var item = ReadValue())
                    list.SetValue(new DreamValue(key), item);

                SkipWhitespace();
                if (_pos < json.Length && json[_pos] == ',') {
                    _pos++;
                    continue;
                }

                if (_pos < json.Length && json[_pos] == '}') {
                    _pos++;
                    _nesting--;
                    break;
                }

                throw Error("Expected comma or }");
            }

            // {"__number__":"..."} is a number when the text is one BYOND writes or a plain number
            if (list.GetLength() == 1 && list.ContainsKey(new DreamValue("__number__"))) {
                using var text = list.GetValue(new DreamValue("__number__"));
                if (text.TryGetValueAsString(out var numberText) && TryParseSpecialNumber(numberText, out var special)) {
                    list.Delete();
                    return new DreamValue(special);
                }
            }

            return new DreamValue(list);
        }

        private bool TryParseSpecialNumber(string text, out float value) {
            // Strict mode takes only plain numbers
            switch (text) {
                case "Infinity" or "Inf" when !strict: value = float.PositiveInfinity; return true;
                case "-Infinity" or "-Inf" when !strict: value = float.NegativeInfinity; return true;
                case "NaN" or "-NaN" when !strict: value = text == "NaN" ? PositiveNaN : float.NaN; return true;
            }

            value = 0;
            if (text.Length == 0 || !(text[0] == '-' || char.IsAsciiDigit(text[0])))
                return false;

            var decoder = new Decoder(text, true, false, objectTree);
            try {
                if (text[0] == '-' &&(text.Length < 2 || !char.IsAsciiDigit(text[1])))
                    return false;
                value = decoder.ReadNumber();
                return decoder._pos == text.Length;
            } catch (DMException) {
                return false;
            }
        }
    }
}
