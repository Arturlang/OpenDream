using System.Data;
using Microsoft.Data.Sqlite;
using OpenDreamRuntime.Procs;

namespace OpenDreamRuntime.Objects.Types;

public sealed class DreamObjectDatabase(DreamObjectDefinition objectDefinition) : DreamObject(objectDefinition) {
    private SqliteConnection? _connection;

    private string _errorMessage = string.Empty;
    private int _errorCode;

    public override void Initialize(DreamProcArguments args) {
        base.Initialize(args);

        var fileArgument = args.GetArgument(0);
        if (!fileArgument.TryGetValueAsString(out var filename)) {
            if (!fileArgument.TryGetValueAsDreamResource(out var resource) || resource.ResourcePath == null || resource.OnlyInCache)
                return;
            filename = resource.ResourcePath;
        }

        Open(filename);
    }

    protected override void HandleDeletion() {
        Close();
        base.HandleDeletion();
    }

    /// <summary>A connection to the SQLite database in filename, made if it does not exist, or null.</summary>
    public static SqliteConnection? OpenConnection(string filename) {
        var connectionString = new SqliteConnectionStringBuilder {
            DataSource = filename,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        var connection = new SqliteConnection(connectionString);
        try {
            connection.Open();
            return connection;
        } catch (SqliteException exception) {
            Logger.GetSawmill("opendream.db").Error($"Failed to open database {filename} - {exception}");
            connection.Dispose();
            return null;
        }
    }

    /// <summary>
    /// Establish the connection to our SQLite database
    /// </summary>
    /// <param name="filename">The path to the SQLite file</param>
    public bool Open(string filename) {
        Close();
        _connection = OpenConnection(filename);
        WasOpened |= _connection != null;
        return _connection != null;
    }

    /// <summary>False until a file was opened: BYOND 516 gives "Bad database" for Execute() on such a /database</summary>
    public bool WasOpened { get; private set; }

    /// <summary>
    /// Attempts to get the current connection to the SQLite database, if it is open
    /// </summary>
    /// <param name="connection">Variable to be populated with the connection.</param>
    /// <returns>Boolean of the success of the operation.</returns>
    public bool TryGetConnection(out SqliteConnection? connection) {
        if (_connection?.State == ConnectionState.Open) {
            connection = _connection;
            return true;
        }

        connection = null;
        return false;
    }

    public bool IsConnected() {
        return _connection?.State == ConnectionState.Open;
    }

    public void SetError(int code, string message) {
        _errorCode = code;
        _errorMessage = message;
    }

    public int GetErrorCode() {
        return _errorCode;
    }

    public string GetErrorMessage() {
        return _errorMessage;
    }

    /// <summary>
    /// Closes the current SQLite connection, if it is established, and releases the file.
    /// </summary>
    public void Close() {
        _connection?.Dispose();
        _connection = null;
    }
}
