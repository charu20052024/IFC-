using System.IO;
using Microsoft.Data.Sqlite;

namespace SmartWeighing.Desktop.Data;

/// <summary>
/// Shared SQLite database owner for the desktop process.
/// Maintains a single keep-alive connection, WAL/FK/busy-timeout pragmas,
/// and a single process-wide write/read synchronization gate.
/// </summary>
public sealed class SqliteDatabase : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly object _gate = new();

    public SqliteDatabase()
        : this(new DatabaseOptions())
    {
    }

    public SqliteDatabase(string databasePath)
        : this(new DatabaseOptions(databasePath))
    {
    }

    public SqliteDatabase(DatabaseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var dir = Path.GetDirectoryName(options.DatabasePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        Options = options;
        DatabasePath = options.DatabasePath;

        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = options.DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
        }.ToString();

        _connection = new SqliteConnection(cs);
        _connection.Open();

        using var pragma = _connection.CreateCommand();
        var journalPragma = options.EnableWal ? "PRAGMA journal_mode=WAL; " : string.Empty;
        pragma.CommandText =
            $"{journalPragma}PRAGMA foreign_keys=ON; PRAGMA busy_timeout={options.BusyTimeoutMs};";
        pragma.ExecuteNonQuery();

        EnsureMigrationsTable();
    }

    public DatabaseOptions Options { get; }

    public string DatabasePath { get; }

    public SqliteConnection Connection => _connection;

    public object Gate => _gate;

    public static string GetDefaultDatabasePath() =>
        DatabaseOptions.GetDefaultDatabasePath();

    public T Read<T>(Func<SqliteConnection, T> action)
    {
        lock (_gate)
        {
            return action(_connection);
        }
    }

    public void Write(Action<SqliteConnection, SqliteTransaction> action)
    {
        Write((conn, tx) =>
        {
            action(conn, tx);
            return 0;
        });
    }

    public T Write<T>(Func<SqliteConnection, SqliteTransaction, T> action)
    {
        lock (_gate)
        {
            using var tx = _connection.BeginTransaction(deferred: false);
            try
            {
                var result = action(_connection, tx);
                tx.Commit();
                return result;
            }
            catch
            {
                try { tx.Rollback(); } catch { /* already rolled back */ }
                throw;
            }
        }
    }

    /// <summary>
    /// Creates a consistent standalone snapshot of the live SQLite database
    /// (including WAL frames) using the SQLite Online Backup API.
    /// </summary>
    public void BackupTo(string destinationPath)
    {
        DatabaseOptions.ValidateLocalDatabasePath(destinationPath);
        var fullDest = Path.GetFullPath(destinationPath.Trim());
        if (string.Equals(fullDest, DatabasePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Backup destination cannot be the live database file.");

        var destDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        lock (_gate)
        {
            var destCs = new SqliteConnectionStringBuilder
            {
                DataSource = fullDest,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
            }.ToString();

            using var destConn = new SqliteConnection(destCs);
            destConn.Open();
            _connection.BackupDatabase(destConn);
        }
    }

    public void RecordMigration(string version, SqliteTransaction? tx = null)
    {
        using var cmd = _connection.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText =
            "INSERT OR IGNORE INTO schema_migrations (version, applied_at) VALUES ($v, $at);";
        cmd.Parameters.AddWithValue("$v", version);
        cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    private void EnsureMigrationsTable()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText =
                """
                CREATE TABLE IF NOT EXISTS schema_migrations (
                  version    TEXT PRIMARY KEY,
                  applied_at TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public void Dispose() => _connection.Dispose();
}
