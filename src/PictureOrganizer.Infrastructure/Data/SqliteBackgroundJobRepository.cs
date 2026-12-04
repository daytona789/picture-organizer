using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Infrastructure.Data;

public sealed class SqliteBackgroundJobRepository(SqliteCatalogDatabase database) : IBackgroundJobRepository
{
    private const string SelectColumns =
        "id, library_id, kind, status, queued_at_utc, started_at_utc, finished_at_utc, " +
        "files_processed, files_total, scan_generation_id, last_error";

    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<BackgroundJob> AddAsync(BackgroundJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        await using var connection = _database.OpenConnection();
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = """
                INSERT INTO background_job (
                    library_id, kind, status, queued_at_utc,
                    started_at_utc, finished_at_utc, files_processed, files_total,
                    scan_generation_id, last_error)
                VALUES (
                    $libraryId, $kind, $status, $queuedAtUtc,
                    $startedAtUtc, $finishedAtUtc, $filesProcessed, $filesTotal,
                    $scanGenerationId, $lastError)
                RETURNING id;
                """;
            AddCommonParameters(insert, job);
            var id = await insert.ExecuteScalarAsync(cancellationToken);
            return job with { Id = (long)(id ?? 0L) };
        }
    }

    public async Task<BackgroundJob?> FindByIdAsync(long id, CancellationToken cancellationToken = default) =>
        await QuerySingleAsync(
            $"SELECT {SelectColumns} FROM background_job WHERE id = $id;",
            command => command.Parameters.AddWithValue("$id", id),
            cancellationToken);

    public async Task<IReadOnlyList<BackgroundJob>> GetRecentAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT {SelectColumns} FROM background_job ORDER BY queued_at_utc DESC, id DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$limit", limit);

        return await ReadAllAsync(command, cancellationToken);
    }

    public async Task<IReadOnlyList<BackgroundJob>> GetByStatusAsync(
        BackgroundJobStatus status,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT {SelectColumns} FROM background_job WHERE status = $status ORDER BY queued_at_utc, id;";
        command.Parameters.AddWithValue("$status", status.ToString());

        return await ReadAllAsync(command, cancellationToken);
    }

    public async Task MarkStartedAsync(long id, DateTimeOffset startedAtUtc, CancellationToken cancellationToken = default)
    {
        await ExecuteAsync(
            """
            UPDATE background_job
            SET status = 'Running', started_at_utc = $startedAtUtc
            WHERE id = $id;
            """,
            cancellationToken,
            ("$startedAtUtc", SqliteTime.Write(startedAtUtc)),
            ("$id", id));
    }

    public async Task SetProgressAsync(long id, int filesProcessed, int filesTotal, CancellationToken cancellationToken = default)
    {
        await ExecuteAsync(
            """
            UPDATE background_job
            SET files_processed = $processed, files_total = $total
            WHERE id = $id AND status IN ('Pending', 'Running');
            """,
            cancellationToken,
            ("$processed", filesProcessed),
            ("$total", filesTotal),
            ("$id", id));
    }

    public async Task MarkFinishedAsync(
        long id,
        BackgroundJobStatus terminalStatus,
        DateTimeOffset finishedAtUtc,
        long? scanGenerationId = null,
        string? lastError = null,
        CancellationToken cancellationToken = default)
    {
        if (terminalStatus is not (BackgroundJobStatus.Completed or BackgroundJobStatus.Failed or BackgroundJobStatus.Cancelled))
        {
            throw new ArgumentOutOfRangeException(nameof(terminalStatus), terminalStatus, "Must be a terminal status.");
        }

        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE background_job
            SET status = $status,
                finished_at_utc = $finishedAtUtc,
                scan_generation_id = COALESCE($scanGenerationId, scan_generation_id),
                last_error = COALESCE($lastError, last_error)
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$status", terminalStatus.ToString());
        command.Parameters.AddWithValue("$finishedAtUtc", SqliteTime.Write(finishedAtUtc));
        command.Parameters.AddWithValue(
            "$scanGenerationId",
            scanGenerationId.HasValue ? scanGenerationId.Value : DBNull.Value);
        command.Parameters.AddWithValue("$lastError", (object?)lastError ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task RequeueAsync(long id, CancellationToken cancellationToken = default)
    {
        await ExecuteAsync(
            """
            UPDATE background_job
            SET status = 'Queued',
                started_at_utc = NULL,
                finished_at_utc = NULL,
                last_error = NULL
            WHERE id = $id;
            """,
            cancellationToken,
            ("$id", id));
    }

    private static void AddCommonParameters(SqliteCommand command, BackgroundJob job)
    {
        command.Parameters.AddWithValue("$libraryId", (object?)job.LibraryId ?? DBNull.Value);
        command.Parameters.AddWithValue("$kind", job.Kind.ToString());
        command.Parameters.AddWithValue("$status", job.Status.ToString());
        command.Parameters.AddWithValue("$queuedAtUtc", SqliteTime.Write(job.QueuedAtUtc));
        command.Parameters.AddWithValue(
            "$startedAtUtc",
            job.StartedAtUtc is { } started ? SqliteTime.Write(started) : DBNull.Value);
        command.Parameters.AddWithValue(
            "$finishedAtUtc",
            job.FinishedAtUtc is { } finished ? SqliteTime.Write(finished) : DBNull.Value);
        command.Parameters.AddWithValue("$filesProcessed", job.FilesProcessed);
        command.Parameters.AddWithValue("$filesTotal", job.FilesTotal);
        command.Parameters.AddWithValue(
            "$scanGenerationId",
            job.ScanGenerationId.HasValue ? job.ScanGenerationId.Value : DBNull.Value);
        command.Parameters.AddWithValue("$lastError", (object?)job.LastError ?? DBNull.Value);
    }

    private async Task<BackgroundJob?> QuerySingleAsync(
        string sql,
        Action<SqliteCommand> configure,
        CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        configure(command);
        using var reader = await command.ExecuteReaderAsync(cancellationToken);

        return await reader.ReadAsync(cancellationToken) ? ReadJob(reader) : null;
    }

    private static async Task<IReadOnlyList<BackgroundJob>> ReadAllAsync(SqliteCommand command, CancellationToken cancellationToken)
    {
        using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var jobs = new List<BackgroundJob>();
        while (await reader.ReadAsync(cancellationToken))
        {
            jobs.Add(ReadJob(reader));
        }

        return jobs;
    }

    private async Task ExecuteAsync(
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal static BackgroundJob ReadJob(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.IsDBNull(1) ? null : reader.GetInt64(1),
        ParseKind(reader.GetString(2)),
        ParseStatus(reader.GetString(3)),
        SqliteTime.Read(reader.GetString(4)),
        reader.IsDBNull(5) ? null : SqliteTime.Read(reader.GetString(5)),
        reader.IsDBNull(6) ? null : SqliteTime.Read(reader.GetString(6)),
        reader.GetInt32(7),
        reader.GetInt32(8),
        reader.IsDBNull(9) ? null : reader.GetInt64(9),
        reader.IsDBNull(10) ? null : reader.GetString(10));

    private static BackgroundJobKind ParseKind(string value) =>
        Enum.TryParse<BackgroundJobKind>(value, ignoreCase: false, out var kind)
            ? kind
            : throw new InvalidOperationException($"Unknown job kind '{value}'.");

    private static BackgroundJobStatus ParseStatus(string value) =>
        Enum.TryParse<BackgroundJobStatus>(value, ignoreCase: false, out var status)
            ? status
            : throw new InvalidOperationException($"Unknown job status '{value}'.");
}
