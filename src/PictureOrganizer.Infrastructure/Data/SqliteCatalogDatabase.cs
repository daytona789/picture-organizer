using Microsoft.Data.Sqlite;

namespace PictureOrganizer.Infrastructure.Data;

/// <summary>
/// Owns the catalog database file. Every connection gets the documented PRAGMA profile;
/// Initialize() applies pending migrations. WAL mode leaves -wal/-shm sidecars next to the file.
/// </summary>
public sealed class SqliteCatalogDatabase
{
    private readonly string _databasePath;

    public SqliteCatalogDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = databasePath;
    }

    public string DatabasePath => _databasePath;

    /// <summary>Ensures the containing directory exists and applies pending migrations.
    /// Returns the versions applied by this call (empty when already up to date).</summary>
    public IReadOnlyList<long> Initialize(MigrationRunner? migrationRunner = null)
    {
        var directory = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        return (migrationRunner ?? new MigrationRunner(this)).ApplyPendingMigrations();
    }

    /// <summary>Returns a new, configured open connection. Caller owns disposal.</summary>
    /// <remarks>
    /// Connections are pooled (the Microsoft.Data.Sqlite default; the explicit
    /// `Pooling = false` opt-out was removed). The pool keeps the native handle warm, so
    /// per-call cost drops from open/close plus 4 PRAGMA roundtrips and SQL re-parsing to a
    /// few microsecond state checks (ADR 0046). The PRAGMA application stays unconditional so
    /// every logical open, pooled or fresh, gets the exactly documented profile.
    /// </remarks>
    public SqliteConnection OpenConnection()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();

        var connection = new SqliteConnection(connectionString);
        connection.Open();

        ApplyPragmas(connection);
        return connection;
    }

    private static void ApplyPragmas(SqliteConnection connection)
    {
        // Documented and deliberate; see docs/data-model.md. No performance pragmas without tests.
        Execute(connection, "PRAGMA foreign_keys = ON;");
        Execute(connection, "PRAGMA journal_mode = WAL;");
        Execute(connection, "PRAGMA synchronous = NORMAL;");
        Execute(connection, "PRAGMA busy_timeout = 5000;");
    }

    private static void Execute(SqliteConnection connection, string pragmaText)
    {
        using var command = connection.CreateCommand();
        command.CommandText = pragmaText;
        command.ExecuteNonQuery();
    }
}
