using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using OpenDreamRuntime.Procs;
using OpenDreamRuntime.Procs.Native;

namespace OpenDreamRuntime.Objects.Types;

/// <summary>
/// /database/query. As in BYOND, each ? in the SQL text takes the next argument as text: a number as a literal, text
/// quoted. Files are bound as blobs, and other values leave the ? unbound (NULL). Add() adds to the text, or starts
/// a new text once the query has run. NextRow() starts over after the last row.
/// </summary>
public sealed partial class DreamObjectDatabaseQuery(DreamObjectDefinition objectDefinition) : DreamObject(objectDefinition) {
    private readonly StringBuilder _text = new();
    private readonly List<byte[]> _blobs = new();
    private bool _executed;

    private SqliteConnection? _connection;
    private SqliteCommand? _command;

    /// <summary>The connection this query last ran on, still open</summary>
    public SqliteConnection? LastConnection => _connection?.State == System.Data.ConnectionState.Open ? _connection : null;
    private SqliteDataReader? _reader;
    private bool _onRow, _finished;

    private string _errorMessage = string.Empty;
    private int _errorCode;

    public override void Initialize(DreamProcArguments args) {
        base.Initialize(args);

        if (args.Count > 0)
            Add(args.GetArgument(0), args.Values[1..]);
    }

    protected override void HandleDeletion() {
        Clear();
        base.HandleDeletion();
    }

    /// <summary>Adds SQL text with its ? filled in from values.</summary>
    public void Add(DreamValue textValue, ReadOnlySpan<DreamValue> values) {
        if (_executed) {
            _text.Clear();
            _blobs.Clear();
            _executed = false;
        }

        string text = textValue.TryGetValueAsString(out var str) ? str : textValue.Stringify();
        int valueIndex = 0;
        foreach (char c in text) {
            if (c != '?' || valueIndex >= values.Length) {
                _text.Append(c);
                continue;
            }

            var value = values[valueIndex++];
            if (value.TryGetValueAsFloat(out var number)) {
                _text.Append(float.IsFinite(number) && number == MathF.Floor(number) && Math.Abs(number) < 1e15f
                    ? ((long)number).ToString(CultureInfo.InvariantCulture)
                    : DreamProcNativeHelpers.FormatSignificant(number, 6));
            } else if (value.TryGetValueAsString(out var valueText)) {
                _text.Append('\'').Append(valueText.Replace("'", "''")).Append('\'');
            } else if (value.TryGetValueAsDreamResource(out var resource) && resource.ResourceData != null) {
                _blobs.Add(resource.ResourceData);
                _text.Append("@blob").Append(_blobs.Count - 1);
            } else if (DreamResourceManager.TryLoadIcon(value, out var icon) && icon.ResourceData != null) {
                _blobs.Add(icon.ResourceData);
                _text.Append("@blob").Append(_blobs.Count - 1);
            } else {
                _text.Append('?');
            }
        }
    }

    /// <summary>Forgets the SQL text and any results.</summary>
    public void Clear() {
        _text.Clear();
        _blobs.Clear();
        _executed = false;
        CloseReader();
        _command?.Dispose();
        _command = null;
    }

    public void CloseReader() {
        _reader?.Dispose();
        _reader = null;
        _onRow = false;
        _finished = false;
    }

    /// <summary>Runs the SQL text on connection. Returns whether it ran without an error.</summary>
    public bool Execute(SqliteConnection connection, DreamObjectDatabase? database) {
        _executed = true;
        _connection = connection;
        CloseReader();
        _command?.Dispose();
        _command = null;
        if (_text.Length == 0)
            return false;

        _command = new SqliteCommand(_text.ToString(), connection);
        for (int i = 0; i < _blobs.Count; i++)
            _command.Parameters.AddWithValue("@blob" + i, _blobs[i]);
        BindUnboundParameters(_command);

        if (!Run())
            return false;

        SetError(0, string.Empty);
        database?.SetError(0, string.Empty);
        return true;

        bool Run() {
            try {
                _reader = _command.ExecuteReader();
                return true;
            } catch (SqliteException exception) {
                string message = SqliteMessage(exception);
                SetError(exception.SqliteErrorCode, message);
                database?.SetError(exception.SqliteErrorCode, message);
                _command.Dispose();
                _command = null;
                return false;
            }
        }
    }

    /// <summary>Runs the query again from its first row. Returns whether there was a query to run.</summary>
    public bool Reset() {
        if (_command == null)
            return false;

        CloseReader();
        try {
            _reader = _command.ExecuteReader();
        } catch (SqliteException exception) {
            SetError(exception.SqliteErrorCode, SqliteMessage(exception));
        }

        return true;
    }

    /// <summary>The ? and named parameters SQLite would leave as NULL must be bound for Microsoft.Data.Sqlite.</summary>
    private static void BindUnboundParameters(SqliteCommand command) {
        string text = command.CommandText;
        var builder = new StringBuilder(text.Length);
        int positional = 0;
        bool inSingle = false, inDouble = false;
        for (int i = 0; i < text.Length; i++) {
            char c = text[i];
            if (c == '\'' && !inDouble)
                inSingle = !inSingle;
            else if (c == '"' && !inSingle)
                inDouble = !inDouble;

            if (!inSingle && !inDouble && c == '?' && (i + 1 >= text.Length || !char.IsAsciiDigit(text[i + 1]))) {
                string name = "?" + ++positional;
                builder.Append(name);
                command.Parameters.AddWithValue(name, DBNull.Value);
                continue;
            }

            builder.Append(c);
        }

        command.CommandText = builder.ToString();
        foreach (Match match in NamedParameterRegex().Matches(command.CommandText)) {
            if (!command.Parameters.Contains(match.Value))
                command.Parameters.AddWithValue(match.Value, DBNull.Value);
        }
    }

    [GeneratedRegex(@"(?<![\w'])[:@$][A-Za-z_]\w*")]
    private static partial Regex NamedParameterRegex();

    /// <summary>The message SQLite gave, without Microsoft.Data.Sqlite's wrapping.</summary>
    private static string SqliteMessage(SqliteException exception) {
        string message = exception.Message;
        int start = message.IndexOf('\'');
        int end = message.LastIndexOf("'.", StringComparison.Ordinal);
        return start >= 0 && end > start ? message.Substring(start + 1, end - start - 1) : message;
    }

    private void SetError(int code, string message) {
        _errorCode = code;
        _errorMessage = message;
    }

    /// <summary>The error BYOND gives for running a query on a closed database.</summary>
    public void SetClosedDatabaseError() {
        CloseReader();
        SetError(21, "out of memory");
    }

    public int GetErrorCode() => _errorCode;

    public string GetErrorMessage() => _errorMessage;

    /// <summary>Moves to the next row. After the last row it gives false, and the call after that starts over.</summary>
    public bool NextRow() {
        if (_reader == null)
            return false;

        if (_finished) {
            Reset();
            if (_reader == null)
                return false;
        }

        try {
            _onRow = _reader.Read();
        } catch (InvalidOperationException) { // The database was closed
            CloseReader();
            return false;
        }

        _finished = !_onRow;
        return _onRow;
    }

    /// <summary>The column names, or null before the query has run.</summary>
    public List<string>? GetColumnNames() {
        if (_reader == null)
            return null;

        var names = new List<string>(_reader.FieldCount);
        for (var i = 0; i < _reader.FieldCount; i++)
            names.Add(_reader.GetName(i));
        return names;
    }

    /// <summary>The value of the current row in a column (1-based), as DM sees it.</summary>
    public DreamValue GetColumnValue(int column) {
        if (_reader == null || !_onRow || column < 1 || column > _reader.FieldCount)
            return DreamValue.Null;
        return GetDreamValue(column - 1);
    }

    public DreamValue GetColumnValue(string column) {
        if (_reader == null || !_onRow)
            return DreamValue.Null;

        for (int i = 0; i < _reader.FieldCount; i++) {
            if (_reader.GetName(i) == column)
                return GetDreamValue(i);
        }

        return DreamValue.Null;
    }

    /// <summary>
    /// The current row as column names with their values. NULL leaves a name without a value. Before the first row
    /// it is the names only, and it is null when the query has not run.
    /// </summary>
    public DreamList? GetRowData(DreamObjectTree objectTree) {
        if (_reader == null || _reader.IsClosed)
            return null;

        var list = objectTree.CreateList();
        for (int i = 0; i < _reader.FieldCount; i++) {
            var name = new DreamValue(_reader.GetName(i));
            if (!_onRow || _reader.IsDBNull(i)) {
                list.AddValue(name);
                continue;
            }

            using var value = GetDreamValue(i);
            list.SetValue(name, value);
        }

        return list;
    }

    private DreamValue GetDreamValue(int ordinal) {
        object value = _reader!.GetValue(ordinal);
        return value switch {
            DBNull => DreamValue.Null,
            long longValue => new DreamValue(longValue),
            double doubleValue => new DreamValue(doubleValue),
            string stringValue => new DreamValue(stringValue),
            byte[] bytes => new DreamValue(DreamResourceManager.CreateResource(bytes)),
            _ => new DreamValue(value.ToString() ?? string.Empty)
        };
    }

    public int RowsAffected() {
        return _reader == null ? 0 : Math.Max(_reader.RecordsAffected, 0);
    }
}
