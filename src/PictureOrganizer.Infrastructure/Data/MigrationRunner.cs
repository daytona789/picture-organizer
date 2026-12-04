using System.Reflection;
using Microsoft.Data.Sqlite;

namespace PictureOrganizer.Infrastructure.Data;

/// <summary>
/// Applies ordered embedded SQL migrations inside individual transactions.
/// Applied versions are recorded in schema_migration; re-running is a no-op.
/// </summary>
public sealed class MigrationRunner
{
    private readonly SqliteCatalogDatabase _database;
    private readonly Assembly _resourceAssembly;

    public MigrationRunner(SqliteCatalogDatabase database, Assembly? resourceAssembly = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _resourceAssembly = resourceAssembly ?? typeof(MigrationRunner).Assembly;
    }

    public IReadOnlyList<long> ApplyPendingMigrations()
    {
        var appliedNow = new List<long>();
        using var connection = _database.OpenConnection();

        EnsureSchemaMigrationTable(connection);
        var alreadyApplied = ReadAppliedVersions(connection);

        foreach (var migration in LoadEmbeddedMigrations().OrderBy(m => m.Version))
        {
            if (alreadyApplied.Contains(migration.Version))
            {
                continue;
            }

            using var transaction = connection.BeginTransaction();
            try
            {
                ExecuteScript(connection, transaction, migration.Sql);
                RecordAppliedVersion(connection, transaction, migration);
                transaction.Commit();
                appliedNow.Add(migration.Version);
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        return appliedNow;
    }

    private void EnsureSchemaMigrationTable(SqliteConnection connection) =>
        ExecuteScript(connection, null, """
            CREATE TABLE IF NOT EXISTS schema_migration (
                version        INTEGER PRIMARY KEY,
                name           TEXT NOT NULL,
                applied_at_utc TEXT NOT NULL
            );
            """);

    private static HashSet<long> ReadAppliedVersions(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT version FROM schema_migration;";
        using var reader = command.ExecuteReader();

        var versions = new HashSet<long>();
        while (reader.Read())
        {
            versions.Add(reader.GetInt64(0));
        }

        return versions;
    }

    internal IReadOnlyList<EmbeddedMigration> LoadEmbeddedMigrations()
    {
        var migrations = new List<EmbeddedMigration>();

        foreach (var resourceName in _resourceAssembly.GetManifestResourceNames())
        {
            const string prefix = "PictureOrganizer.Infrastructure.Migrations.";
            if (!resourceName.StartsWith(prefix, StringComparison.Ordinal)
                || !resourceName.EndsWith(".sql", StringComparison.Ordinal))
            {
                continue;
            }

            var fileName = resourceName[prefix.Length..];
            var separatorIndex = fileName.IndexOf('_', StringComparison.Ordinal);
            if (separatorIndex <= 0 || !long.TryParse(fileName[..separatorIndex], out var version))
            {
                throw new InvalidOperationException(
                    $"Migration file '{fileName}' must start with a numeric prefix like '0001_'.");
            }

            using var stream = _resourceAssembly.GetManifestResourceStream(resourceName)!;
            using var reader = new StreamReader(stream);
            migrations.Add(new EmbeddedMigration(version, fileName, reader.ReadToEnd()));
        }

        return migrations;
    }

    private static void RecordAppliedVersion(SqliteConnection connection, SqliteTransaction transaction, EmbeddedMigration migration)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO schema_migration (version, name, applied_at_utc)
            VALUES ($version, $name, $appliedAtUtc);
            """;
        command.Parameters.AddWithValue("$version", migration.Version);
        command.Parameters.AddWithValue("$name", migration.Name);
        command.Parameters.AddWithValue("$appliedAtUtc", DateTime.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    private static void ExecuteScript(SqliteConnection connection, SqliteTransaction? transaction, string script)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = script;
        command.ExecuteNonQuery();
    }
}

internal sealed record EmbeddedMigration(long Version, string Name, string Sql);
