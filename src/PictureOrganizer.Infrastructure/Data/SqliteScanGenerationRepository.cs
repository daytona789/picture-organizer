using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Infrastructure.Data;

public sealed class SqliteScanGenerationRepository(SqliteCatalogDatabase database) : IScanGenerationRepository
{
    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<ScanGeneration> AddAsync(ScanGeneration generation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(generation);

        await using var connection = _database.OpenConnection();
        try
        {
            using (var insert = connection.CreateCommand())
            {
                insert.CommandText = """
                    INSERT INTO scan_generation (
                        library_id, started_at_utc, finished_at_utc, outcome,
                        files_seen, files_added, files_updated, files_unchanged,
                        files_marked_missing, warning_count)
                    VALUES (
                        $libraryId, $startedAtUtc, $finishedAtUtc, $outcome,
                        $filesSeen, $filesAdded, $filesUpdated, $filesUnchanged,
                        $filesMarkedMissing, $warningCount)
                    RETURNING id;
                    """;
                insert.Parameters.AddWithValue("$libraryId", generation.LibraryId);
                insert.Parameters.AddWithValue("$startedAtUtc", SqliteTime.Write(generation.StartedAtUtc));
                insert.Parameters.AddWithValue(
                    "$finishedAtUtc",
                    generation.FinishedAtUtc is { } finished ? SqliteTime.Write(finished) : DBNull.Value);
                insert.Parameters.AddWithValue("$outcome", generation.Outcome.ToString());
                insert.Parameters.AddWithValue("$filesSeen", generation.FilesSeen);
                insert.Parameters.AddWithValue("$filesAdded", generation.FilesAdded);
                insert.Parameters.AddWithValue("$filesUpdated", generation.FilesUpdated);
                insert.Parameters.AddWithValue("$filesUnchanged", generation.FilesUnchanged);
                insert.Parameters.AddWithValue("$filesMarkedMissing", generation.FilesMarkedMissing);
                insert.Parameters.AddWithValue("$warningCount", generation.WarningCount);
                var id = await insert.ExecuteScalarAsync(cancellationToken);
                return generation with { Id = (long)(id ?? 0L) };
            }
        }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 787) // SQLITE_CONSTRAINT_FOREIGNKEY
        {
            throw new InvalidOperationException($"Library {generation.LibraryId} does not exist.", ex);
        }
    }

    public async Task<ScanGeneration?> GetLatestForLibraryAsync(long libraryId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, library_id, started_at_utc, finished_at_utc, outcome,
                   files_seen, files_added, files_updated, files_unchanged,
                   files_marked_missing, warning_count
            FROM scan_generation
            WHERE library_id = $libraryId
            ORDER BY started_at_utc DESC, id DESC
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$libraryId", libraryId);
        using var reader = await command.ExecuteReaderAsync(cancellationToken);

        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return ReadGeneration(reader);
    }

    internal static ScanGeneration ReadGeneration(SqliteDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetInt64(1),
            Infrastructure.Data.SqliteTime.Read(reader.GetString(2)),
            reader.IsDBNull(3) ? null : Infrastructure.Data.SqliteTime.Read(reader.GetString(3)),
            ParseOutcome(reader.GetString(4)),
            reader.GetInt32(5),
            reader.GetInt32(6),
            reader.GetInt32(7),
            reader.GetInt32(8),
            reader.GetInt32(9),
            reader.GetInt32(10));

    private static ScanOutcome ParseOutcome(string value) =>
        Enum.TryParse<ScanOutcome>(value, ignoreCase: false, out var outcome)
            ? outcome
            : throw new InvalidOperationException($"Unknown scan outcome '{value}'.");
}
