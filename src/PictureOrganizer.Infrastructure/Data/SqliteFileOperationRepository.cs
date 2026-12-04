using System.Globalization;
using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Infrastructure.Data;

/// <summary>
/// Append-only journal of organizer copy attempts (ADR 0049). Only INSERT and SELECT exist:
/// rows are never updated or deleted, so the journal remains an honest audit trail.
/// </summary>
public sealed class SqliteFileOperationRepository(SqliteCatalogDatabase database) : IFileOperationRepository
{
    private const string SelectColumns =
        "id, occurred_at_utc, outcome, source_path, destination_path, file_size_bytes, media_item_id, error";

    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<FileOperation> AddAsync(FileOperation operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        await using var connection = _database.OpenConnection();
        using var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO file_operation (
                occurred_at_utc, outcome, source_path, destination_path,
                file_size_bytes, media_item_id, error)
            VALUES (
                $occurredAtUtc, $outcome, $sourcePath, $destinationPath,
                $fileSizeBytes, $mediaItemId, $error)
            RETURNING id;
            """;
        insert.Parameters.AddWithValue("$occurredAtUtc", SqliteTime.Write(operation.OccurredAtUtc));
        insert.Parameters.AddWithValue("$outcome", operation.Outcome.ToString());
        insert.Parameters.AddWithValue("$sourcePath", operation.SourcePath);
        insert.Parameters.AddWithValue("$destinationPath", (object?)operation.DestinationPath ?? DBNull.Value);
        insert.Parameters.AddWithValue("$fileSizeBytes", operation.FileSizeBytes);
        insert.Parameters.AddWithValue("$mediaItemId", (object?)operation.MediaItemId ?? DBNull.Value);
        insert.Parameters.AddWithValue("$error", (object?)operation.Error ?? DBNull.Value);

        var id = await insert.ExecuteScalarAsync(cancellationToken);
        return operation with { Id = (long)(id ?? 0L) };
    }

    public async Task<IReadOnlyList<FileOperation>> GetRecentAsync(
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            return [];
        }

        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT {SelectColumns} FROM file_operation ORDER BY occurred_at_utc DESC, id DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$limit", limit);

        using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var operations = new List<FileOperation>();
        while (await reader.ReadAsync(cancellationToken))
        {
            operations.Add(ReadOperation(reader));
        }

        return operations;
    }

    public async Task<FileOperationPage> GetPageAsync(
        int offset,
        int limit,
        FileOperationOutcome? outcome = null,
        CancellationToken cancellationToken = default)
    {
        // The filter is a closed enum, so the WHERE clause is chosen from a constant, never built
        // from user text.
        var where = outcome is null ? string.Empty : " WHERE outcome = $outcome";

        await using var connection = _database.OpenConnection();

        using var countCommand = connection.CreateCommand();
        countCommand.CommandText = $"SELECT COUNT(*) FROM file_operation{where};";
        if (outcome is { } countOutcome)
        {
            countCommand.Parameters.AddWithValue("$outcome", countOutcome.ToString());
        }

        var rawTotal = await countCommand.ExecuteScalarAsync(cancellationToken);
        var total = rawTotal is null or DBNull ? 0 : Convert.ToInt32(rawTotal, CultureInfo.InvariantCulture);

        if (limit <= 0)
        {
            return new FileOperationPage([], total);
        }

        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT {SelectColumns} FROM file_operation{where} " +
            "ORDER BY occurred_at_utc DESC, id DESC LIMIT $limit OFFSET $offset;";
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", Math.Max(0, offset));
        if (outcome is { } pageOutcome)
        {
            command.Parameters.AddWithValue("$outcome", pageOutcome.ToString());
        }

        using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var operations = new List<FileOperation>();
        while (await reader.ReadAsync(cancellationToken))
        {
            operations.Add(ReadOperation(reader));
        }

        return new FileOperationPage(operations, total);
    }

    private static FileOperation ReadOperation(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        SqliteTime.Read(reader.GetString(1)),
        ParseOutcome(reader.GetString(2)),
        reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.GetInt64(5),
        reader.IsDBNull(6) ? null : reader.GetInt64(6),
        reader.IsDBNull(7) ? null : reader.GetString(7));

    private static FileOperationOutcome ParseOutcome(string value) =>
        Enum.TryParse<FileOperationOutcome>(value, ignoreCase: false, out var outcome)
            ? outcome
            : throw new InvalidOperationException($"Unknown file operation outcome '{value}'.");
}
