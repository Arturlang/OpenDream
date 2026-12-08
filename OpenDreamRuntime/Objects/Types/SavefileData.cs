using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using OpenDreamRuntime.Procs.Native;

namespace OpenDreamRuntime.Objects.Types;

/// <summary>
/// One savefile directory: a stream of values (written with &lt;&lt;, read with &gt;&gt;) and named subdirectories in
/// the order they were made.
/// </summary>
public sealed class SaveNode {
    public readonly List<SaveValue> Values = new();
    private readonly List<string> _order = new();
    private readonly Dictionary<string, SaveNode> _children = new();

    public IReadOnlyList<string> ChildNames => _order;
    public int ChildCount => _order.Count;

    public bool TryGetChild(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SaveNode? child) =>
        _children.TryGetValue(name, out child);

    public SaveNode GetOrAddChild(string name) {
        if (_children.TryGetValue(name, out var child))
            return child;

        child = new SaveNode();
        _children[name] = child;
        _order.Add(name);
        return child;
    }

    public bool RemoveChild(string name) {
        if (!_children.Remove(name))
            return false;
        _order.Remove(name);
        return true;
    }

    /// <summary>Gives the child at index a new name and keeps its place. A child already using the name is replaced.</summary>
    public void RenameChild(int index, string newName) {
        string oldName = _order[index];
        if (oldName == newName)
            return;

        var child = _children[oldName];
        RemoveChild(newName);
        index = _order.IndexOf(oldName);
        _children.Remove(oldName);
        _children[newName] = child;
        _order[index] = newName;
    }

    public void ClearChildren() {
        _children.Clear();
        _order.Clear();
    }

    /// <summary>Removes the ".0", ".1", ... directories that hold the objects of an old value.</summary>
    public void RemoveObjectChildren() {
        foreach (var name in _order.Where(IsObjectDirName).ToList())
            RemoveChild(name);
    }

    public static bool IsObjectDirName(string name) => name.Length > 1 && name[0] == '.' && name.Skip(1).All(char.IsAsciiDigit);
}

/// <summary>A value stored in a savefile.</summary>
public abstract record SaveValue;

public sealed record SaveNull : SaveValue {
    public static readonly SaveNull Instance = new();
}

public sealed record SaveNumber(float Value) : SaveValue;

public sealed record SaveText(string Value) : SaveValue;

public sealed record SaveType(string Path) : SaveValue;

public sealed record SaveList(List<(SaveValue Key, SaveValue? Value)> Items) : SaveValue;

/// <summary>An object, stored in the directory at Path (relative to the directory holding this value, or absolute).</summary>
public sealed record SaveObject(string Path) : SaveValue;

/// <summary>A list that the same value holds before, by the order the lists start in it (0 is the value itself). Text: object("",N).</summary>
public sealed record SaveListRef(int Index) : SaveValue;

public sealed record SaveFile(string Name, string? Ext, byte[] Data) : SaveValue {
    /// <summary>BYOND's file kind byte, when known (see <see cref="SavefileByondBinary.FileKind"/>)</summary>
    public byte? Kind { get; init; }
}

public sealed record SaveMatrix(float[] Values) : SaveValue;

public sealed record SaveVector(float[] Values) : SaveValue;

/// <summary>
/// The text form of savefile data, as ExportText() writes it and ImportText() reads it. OpenDream also keeps
/// savefiles on disk in this form.
/// </summary>
public static class SavefileText {
    #region Writing

    /// <summary>
    /// The text of a directory: its own values on the first line (as ". = ..."), then its subdirectories.
    /// With byondForm (ExportText()), as BYOND writes it: object("",N) gives the byte offset of the list in BYOND's
    /// binary data, and each key of a long list run is on its own line. OpenDream's files keep N as the list's number.
    /// </summary>
    public static string Write(SaveNode node, bool byondForm = false) {
        var builder = new StringBuilder();
        if (node.Values.Count > 0)
            builder.Append(". = ").Append(WriteValues(node.Values, byondForm, -1));
        builder.Append('\n');
        WriteChildren(builder, node, 0, byondForm);
        return builder.ToString();
    }

    private static void WriteChildren(StringBuilder builder, SaveNode node, int indent, bool byondForm) {
        foreach (string name in node.ChildNames) {
            node.TryGetChild(name, out var child);
            builder.Append('\t', indent).Append(EscapeName(name));
            if (child!.Values.Count > 0)
                builder.Append(" = ").Append(WriteValues(child.Values, byondForm, indent));
            builder.Append('\n');
            WriteChildren(builder, child, indent + 1, byondForm);
        }
    }

    private static string WriteValues(List<SaveValue> values, bool byondForm, int indent) {
        if (!byondForm)
            return string.Join(",", values.Select(WriteValue));

        var listStarts = new List<List<int>>();
        SavefileByondBinary.EncodeValues(values, listStarts);
        var builder = new StringBuilder();
        for (int i = 0; i < values.Count; i++) {
            if (i > 0)
                builder.Append(',');
            WriteValue(builder, values[i], new TextForm(listStarts[i], indent + 2));
        }

        return builder.ToString();
    }

    /// <summary>BYOND's text form of one value: the byte offsets of its lists, and the tabs before a broken line</summary>
    private sealed record TextForm(List<int> ListStarts, int Indent);

    public static string WriteValue(SaveValue value) {
        var builder = new StringBuilder();
        WriteValue(builder, value, null);
        return builder.ToString();
    }

    private static void WriteValue(StringBuilder builder, SaveValue value, TextForm? form) {
        switch (value) {
            case SaveList list: {
                builder.Append("list(");
                int[]? runCounts = form == null ? null : SavefileByondBinary.KeyRunCounts(list.Items);
                for (int i = 0; i < list.Items.Count; i++) {
                    if (i > 0)
                        builder.Append(',');
                    if (runCounts?[i] > 10)
                        builder.Append('\n').Append('\t', form!.Indent);
                    WriteValue(builder, list.Items[i].Key, form);
                    if (list.Items[i].Value is { } assoc) {
                        builder.Append(" = ");
                        WriteValue(builder, assoc, form);
                    }
                }

                builder.Append(')');
                return;
            }
            case SaveListRef listRef when form != null:
                builder.Append("object(\"\",").Append(listRef.Index >= 0 && listRef.Index < form.ListStarts.Count ? form.ListStarts[listRef.Index] : 0).Append(')');
                return;
            default:
                builder.Append(WriteSimpleValue(value));
                return;
        }
    }

    private static string WriteSimpleValue(SaveValue value) {
        switch (value) {
            case SaveNull:
                return "null";
            case SaveNumber number:
                return DreamProcNativeHelpers.FormatSignificant(number.Value, 32);
            case SaveText text:
                return "\"" + EscapeText(text.Value) + "\"";
            case SaveType type:
                return type.Path;
            case SaveObject obj:
                return "object(\"" + EscapeText(obj.Path) + "\")";
            case SaveListRef listRef:
                return "object(\"\"," + listRef.Index + ")";
            case SaveMatrix matrix:
                return "matrix(" + string.Join(",", matrix.Values.Select(v => DreamProcNativeHelpers.FormatSignificant(v, 32))) + ")";
            case SaveVector vector:
                return "vector(" + string.Join(",", vector.Values.Select(v => DreamProcNativeHelpers.FormatSignificant(v, 32))) + ")";
            case SaveFile file: {
                var header = new StringBuilder();
                header.Append("name=").Append(ByondUrl.Encode(file.Name)).Append(';');
                if (file.Ext != null && !Path.HasExtension(file.Name))
                    header.Append("ext=").Append(file.Ext).Append(';');
                header.Append("length=").Append(file.Data.Length).Append(';');
                header.Append("crc32=0x").Append(Crc32(file.Data).ToString("x8")).Append(';');
                header.Append("encoding=base64");

                string base64 = Convert.ToBase64String(file.Data);
                var body = new StringBuilder();
                for (int i = 0; i < base64.Length; i += 76)
                    body.Append(base64, i, Math.Min(76, base64.Length - i)).Append('\n');
                return "filedata(\"" + header + "\",{\"\n" + body + "\"})";
            }
            default:
                throw new ArgumentException($"Unknown savefile value {value}");
        }
    }

    private static string EscapeText(string text) {
        var builder = new StringBuilder(text.Length + 2);
        foreach (char c in text) {
            switch (c) {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '[': builder.Append("\\["); break;
                case ']': builder.Append("\\]"); break;
                default: builder.Append(c); break;
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Directory names escape ASCII punctuation other than . _ - with a backslash. Other text is written as
    /// UTF-8 bytes, each one escaped as a character, as BYOND does ("é" is "\Ã\©").
    /// </summary>
    private static string EscapeName(string name) {
        var builder = new StringBuilder(name.Length);
        foreach (byte b in Encoding.UTF8.GetBytes(name)) {
            char c = ByteChar(b);
            if (b >= 0x80 || !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-'))
                builder.Append('\\');
            builder.Append(c);
        }

        return builder.ToString();
    }

    // Windows-1252 for 0x80 to 0x9F. The five bytes it has no character for stay as they are.
    private const string Cp1252High = "\u20AC\u0081\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\u008D\u017D\u008F" +
                                      "\u0090\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\u009D\u017E\u0178";

    private static char ByteChar(byte b) => b is >= 0x80 and <= 0x9F ? Cp1252High[b - 0x80] : (char)b;

    /// <summary>The byte an escaped character stands for, or -1 for a character that is not one byte</summary>
    private static int CharByte(char c) {
        if (c is >= '\u00A0' and <= '\u00FF')
            return c;
        int i = Cp1252High.IndexOf(c);
        return i >= 0 ? 0x80 + i : -1;
    }

    /// <summary>The CRC that BYOND puts in filedata(): polynomial 0xAF, most significant bit first, no final XOR.</summary>
    public static uint Crc32(byte[] data) {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data) {
            crc ^= (uint)b << 24;
            for (int j = 0; j < 8; j++)
                crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0xAF : crc << 1;
        }

        return crc;
    }

    #endregion

    #region Reading

    /// <summary>
    /// Adds the directories and values in text to node. Tabs give the depth of a line. A line is "name = values",
    /// "name", or "= values" for node itself; ; separates statements and // starts a comment. A value that cannot be
    /// read leaves its directory without a value. With import (ImportText()), such a value stops the import there,
    /// as in BYOND, and "-nan(ind)" cannot be read.
    /// </summary>
    public static void Read(string text, SaveNode node, bool import = false) {
        var parents = new List<SaveNode> { node };
        var lines = text.Replace("\r", "").Split('\n');
        for (int i = 0; i < lines.Length; i++) {
            string line = lines[i];
            // A value can go on over more lines, as filedata() and long lists do
            while (!IsComplete(line) && i + 1 < lines.Length)
                line += "\n" + lines[++i];

            int depth = 0;
            while (depth < line.Length && line[depth] == '\t')
                depth++;
            depth = Math.Min(depth, parents.Count - 1);

            foreach (string statement in SplitStatements(StripComment(line[depth..]))) {
                var target = ReadStatement(statement.Trim(), parents[depth], import, out bool isChild, out bool failed);
                if (failed && import)
                    return;
                if (isChild && target != null) {
                    parents.RemoveRange(depth + 1, parents.Count - depth - 1);
                    parents.Add(target);
                }
            }
        }
    }

    private static SaveNode? ReadStatement(string statement, SaveNode parent, bool import, out bool isChild, out bool failed) {
        isChild = false;
        failed = false;
        if (statement.Length == 0)
            return null;

        int equals = FindOutside(statement, '=');
        string name = (equals < 0 ? statement : statement[..equals]).Trim();
        string? valueText = equals < 0 ? null : statement[(equals + 1)..].Trim();

        SaveNode target;
        if (name is "" or ".") {
            target = parent;
        } else {
            if (name.StartsWith('"')) // A quoted name is not read
                return null;
            // A name with / makes a directory for each part
            target = parent;
            foreach (var part in UnescapeName(name))
                target = target.GetOrAddChild(part);
            isChild = true;
        }

        if (string.IsNullOrEmpty(valueText))
            return target;

        var values = new List<SaveValue>();
        var reader = new ValueReader(valueText) { AllowNanText = !import };
        while (true) {
            var value = reader.ReadValue();
            if (value == null) {
                values.Clear();
                break;
            }

            values.Add(value);
            if (!reader.TryRead(','))
                break;
        }

        if (values.Count > 0 && reader.AtEnd) {
            if (import)
                SavefileByondBinary.ResolveListOffsets(values);
            target.Values.Clear();
            target.Values.AddRange(values);
        } else {
            failed = true;
        }

        return target;
    }

    /// <summary>
    /// The parts of a written name, split at each / that has no backslash. An escaped character from U+0080 to
    /// U+00FF is one UTF-8 byte (see <see cref="EscapeName"/>). Empty parts are left out.
    /// </summary>
    private static List<string> UnescapeName(string name) {
        var parts = new List<string>();
        var builder = new StringBuilder(name.Length);
        var bytes = new List<byte>();

        void FlushBytes() {
            if (bytes.Count == 0)
                return;
            builder.Append(Encoding.UTF8.GetString(bytes.ToArray()));
            bytes.Clear();
        }

        for (int i = 0; i < name.Length; i++) {
            char c = name[i];
            if (c == '\\' && i + 1 < name.Length) {
                c = name[++i];
                if (CharByte(c) is var b and >= 0) {
                    bytes.Add((byte)b);
                    continue;
                }
            } else if (c == '/') {
                FlushBytes();
                if (builder.Length > 0)
                    parts.Add(builder.ToString());
                builder.Clear();
                continue;
            }

            FlushBytes();
            builder.Append(c);
        }

        FlushBytes();
        if (builder.Length > 0)
            parts.Add(builder.ToString());
        return parts;
    }

    /// <summary>Whether quotes, parentheses and braces are all closed.</summary>
    private static bool IsComplete(string line) {
        int depth = 0;
        bool inText = false;
        for (int i = 0; i < line.Length; i++) {
            char c = line[i];
            if (inText) {
                if (c == '\\')
                    i++;
                else if (c == '"')
                    inText = false;
            } else if (c == '"') {
                inText = true;
            } else if (c is '(' or '{') {
                depth++;
            } else if (c is ')' or '}') {
                depth--;
            } else if (c == '/' && i + 1 < line.Length && line[i + 1] == '/') {
                break;
            }
        }

        return depth <= 0 && !inText;
    }

    private static string StripComment(string line) {
        int comment = FindOutside(line, '/', '/');
        return comment < 0 ? line : line[..comment];
    }

    private static IEnumerable<string> SplitStatements(string line) {
        int start = 0;
        while (true) {
            int semicolon = FindOutside(line[start..], ';');
            if (semicolon < 0) {
                yield return line[start..];
                yield break;
            }

            yield return line.Substring(start, semicolon);
            start += semicolon + 1;
        }
    }

    /// <summary>The first c (followed by next, if given) outside quotes and brackets, or -1.</summary>
    private static int FindOutside(string text, char c, char? next = null) {
        int depth = 0;
        bool inText = false;
        for (int i = 0; i < text.Length; i++) {
            char current = text[i];
            if (inText) {
                if (current == '\\')
                    i++;
                else if (current == '"')
                    inText = false;
            } else if (current == '"') {
                inText = true;
            } else if (current is '(' or '{') {
                depth++;
            } else if (current is ')' or '}') {
                depth--;
            } else if (depth == 0 && current == c && (next == null || i + 1 < text.Length && text[i + 1] == next)) {
                return i;
            }
        }

        return -1;
    }

    private sealed class ValueReader(string text) {
        private int _pos;

        /// <summary>Whether "-nan(ind)" reads as NaN. OpenDream's own files allow it; ImportText() does not.</summary>
        public bool AllowNanText { get; init; } = true;

        public bool AtEnd {
            get {
                SkipSpace();
                return _pos >= text.Length;
            }
        }

        private void SkipSpace() {
            while (_pos < text.Length && char.IsWhiteSpace(text[_pos]))
                _pos++;
        }

        public bool TryRead(char c) {
            SkipSpace();
            if (_pos < text.Length && text[_pos] == c) {
                _pos++;
                return true;
            }

            return false;
        }

        private bool TryReadWord(string word) {
            SkipSpace();
            if (string.CompareOrdinal(text, _pos, word, 0, word.Length) != 0)
                return false;
            _pos += word.Length;
            return true;
        }

        public SaveValue? ReadValue() {
            SkipSpace();
            if (_pos >= text.Length)
                return null;

            char c = text[_pos];
            if (c == '"')
                return ReadText() is { } str ? new SaveText(str) : null;
            if (c == '/') {
                int start = _pos;
                while (_pos < text.Length && (char.IsAsciiLetterOrDigit(text[_pos]) || text[_pos] is '/' or '_'))
                    _pos++;
                return new SaveType(text[start.._pos]);
            }

            if (TryReadWord("null"))
                return SaveNull.Instance;
            if (TryReadWord("list("))
                return ReadList();
            if (TryReadWord("object(")) {
                var path = ReadText();
                if (path == null)
                    return null;
                if (TryRead(',')) // object("",N): a list of the same value
                    return path.Length == 0 && ReadNumber() is { } index && TryRead(')') ? new SaveListRef((int)index) : null;
                return TryRead(')') ? new SaveObject(path) : null;
            }

            if (TryReadWord("matrix("))
                return ReadNumbers() is { Length: 6 } numbers ? new SaveMatrix(numbers) : null;
            if (TryReadWord("vector("))
                return ReadNumbers() is { Length: 2 or 3 } numbers ? new SaveVector(numbers) : null;
            if (TryReadWord("filedata("))
                return ReadFile();

            return ReadNumber() is { } number ? new SaveNumber(number) : null;
        }

        private float? ReadNumber() {
            SkipSpace();
            foreach (var (word, value) in new[] { ("-nan(ind)", float.NaN), ("nan", float.NaN), ("-inf", float.NegativeInfinity), ("inf", float.PositiveInfinity) }) {
                if (word == "-nan(ind)" && !AllowNanText)
                    continue;
                if (TryReadWord(word))
                    return value;
            }

            int start = _pos;
            while (_pos < text.Length && (char.IsAsciiDigit(text[_pos]) || text[_pos] is '-' or '+' or '.' or 'e' or 'E'))
                _pos++;
            if (_pos == start || !double.TryParse(text.AsSpan(start, _pos - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var result)) {
                _pos = start;
                return null;
            }

            return (float)result;
        }

        private float[]? ReadNumbers() {
            var numbers = new List<float>();
            if (TryRead(')'))
                return numbers.ToArray();
            do {
                if (ReadNumber() is not { } number)
                    return null;
                numbers.Add(number);
            } while (TryRead(','));

            return TryRead(')') ? numbers.ToArray() : null;
        }

        private string? ReadText() {
            if (!TryRead('"'))
                return null;

            var builder = new StringBuilder();
            while (_pos < text.Length) {
                char c = text[_pos++];
                if (c == '"')
                    return builder.ToString();
                if (c == '\\' && _pos < text.Length) {
                    char escaped = text[_pos++];
                    builder.Append(escaped switch { 'n' => '\n', 't' => '\t', _ => escaped });
                    continue;
                }

                builder.Append(c);
            }

            return null;
        }

        private SaveList? ReadList() {
            var items = new List<(SaveValue, SaveValue?)>();
            if (TryRead(')'))
                return new SaveList(items);

            do {
                var key = ReadValue();
                if (key == null)
                    return null;

                SaveValue? value = null;
                if (TryRead('=') && (value = ReadValue()) == null)
                    return null;
                items.Add((key, value));
            } while (TryRead(','));

            return TryRead(')') ? new SaveList(items) : null;
        }

        private SaveFile? ReadFile() {
            var header = ReadText();
            if (header == null || !TryRead(',') || !TryRead('{'))
                return null;

            var body = ReadText();
            if (body == null || !TryRead('}') || !TryRead(')'))
                return null;

            string name = string.Empty;
            string? ext = null;
            foreach (var part in header.Split(';')) {
                int equals = part.IndexOf('=');
                if (equals < 0)
                    continue;
                string key = part[..equals], value = part[(equals + 1)..];
                if (key == "name")
                    name = ByondUrl.Decode(value);
                else if (key == "ext")
                    ext = value;
            }

            try {
                return new SaveFile(name, ext, Convert.FromBase64String(new string(body.Where(c => !char.IsWhiteSpace(c)).ToArray())));
            } catch (FormatException) {
                return null;
            }
        }
    }

    #endregion
}
