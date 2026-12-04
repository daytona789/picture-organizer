using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;

namespace PictureOrganizer.Infrastructure.Data;

public sealed class SqliteMediaItemRepository(SqliteCatalogDatabase database) : IMediaItemRepository
{
    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<MediaItem> AddAsync(MediaItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        await using var connection = _database.OpenConnection();
        try
        {
            using (var insert = connection.CreateCommand())
            {
                insert.CommandText = """
                    INSERT INTO media_item (
                        library_id, normalized_path, display_path, directory_path,
                        file_name, extension, file_size_bytes,
                        last_write_time_utc, date_added_utc, status)
                    VALUES (
                        $libraryId, $normalizedPath, $displayPath, $directoryPath,
                        $fileName, $extension, $fileSizeBytes,
                        $lastWriteTimeUtc, $dateAddedUtc, $status)
                    RETURNING id;
                    """; insert.Parameters.AddWithValue("$libraryId", item.LibraryId);
                insert.Parameters.AddWithValue("$normalizedPath", CatalogPaths.Normalize(item.NormalizedPath));
                insert.Parameters.AddWithValue("$displayPath", item.DisplayPath);
                insert.Parameters.AddWithValue("$directoryPath", item.DirectoryPath);
                insert.Parameters.AddWithValue("$fileName", item.FileName);
                insert.Parameters.AddWithValue("$extension", item.Extension);
                insert.Parameters.AddWithValue("$fileSizeBytes", item.FileSizeBytes);
                insert.Parameters.AddWithValue("$lastWriteTimeUtc", SqliteTime.Write(item.LastWriteTimeUtc));
                insert.Parameters.AddWithValue("$dateAddedUtc", SqliteTime.Write(item.DateAddedUtc));
                insert.Parameters.AddWithValue("$status", item.Status.ToString());
                var id = await insert.ExecuteScalarAsync(cancellationToken);
                return item with { Id = (long)(id ?? 0L) };
            }
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19 && IsForeignKeyFailure(ex))
        {
            throw new InvalidOperationException($"Library {item.LibraryId} does not exist.", ex);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new DuplicateEntityException(
                $"A media item with path '{item.NormalizedPath}' already exists in library {item.LibraryId}.");
        }
    }

    public async Task AddRangeAsync(IReadOnlyList<MediaItem> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return;
        }

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO media_item (
                    library_id, normalized_path, display_path, directory_path,
                    file_name, extension, file_size_bytes,
                    last_write_time_utc, date_added_utc, status)
                VALUES (
                    $libraryId, $normalizedPath, $displayPath, $directoryPath,
                    $fileName, $extension, $fileSizeBytes,
                    $lastWriteTimeUtc, $dateAddedUtc, $status);
                """;
            var libraryIdParam = insert.Parameters.Add("$libraryId", SqliteType.Integer);
            var normalizedPathParam = insert.Parameters.Add("$normalizedPath", SqliteType.Text);
            var displayPathParam = insert.Parameters.Add("$displayPath", SqliteType.Text);
            var directoryPathParam = insert.Parameters.Add("$directoryPath", SqliteType.Text);
            var fileNameParam = insert.Parameters.Add("$fileName", SqliteType.Text);
            var extensionParam = insert.Parameters.Add("$extension", SqliteType.Text);
            var fileSizeParam = insert.Parameters.Add("$fileSizeBytes", SqliteType.Integer);
            var lastWriteParam = insert.Parameters.Add("$lastWriteTimeUtc", SqliteType.Text);
            var dateAddedParam = insert.Parameters.Add("$dateAddedUtc", SqliteType.Text);
            var statusParam = insert.Parameters.Add("$status", SqliteType.Text);

            foreach (var item in items)
            {
                libraryIdParam.Value = item.LibraryId;
                normalizedPathParam.Value = CatalogPaths.Normalize(item.NormalizedPath);
                displayPathParam.Value = item.DisplayPath;
                directoryPathParam.Value = item.DirectoryPath;
                fileNameParam.Value = item.FileName;
                extensionParam.Value = item.Extension;
                fileSizeParam.Value = item.FileSizeBytes;
                lastWriteParam.Value = SqliteTime.Write(item.LastWriteTimeUtc);
                dateAddedParam.Value = SqliteTime.Write(item.DateAddedUtc);
                statusParam.Value = item.Status.ToString();
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task<MediaItem?> FindByIdAsync(long id, CancellationToken cancellationToken = default) =>
        await QuerySingleOrDefaultAsync(
            "SELECT id, library_id, normalized_path, display_path, directory_path, file_name, extension, file_size_bytes, last_write_time_utc, date_added_utc, status, favorite, rating FROM media_item WHERE id = $id;",
            cancellationToken,
            ("$id", id));

    public async Task<MediaItem?> FindByNormalizedPathAsync(
        long libraryId,
        string normalizedPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedPath);

        return await QuerySingleOrDefaultAsync(
            "SELECT id, library_id, normalized_path, display_path, directory_path, file_name, extension, file_size_bytes, last_write_time_utc, date_added_utc, status, favorite, rating FROM media_item WHERE library_id = $libraryId AND normalized_path = $path COLLATE NOCASE;",
            cancellationToken,
            ("$libraryId", libraryId),
            ("$path", CatalogPaths.Normalize(normalizedPath)));
    }

    public async Task<int> CountForLibraryAsync(long libraryId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM media_item WHERE library_id = $libraryId AND status = $present;";
        command.Parameters.AddWithValue("$libraryId", libraryId);
        command.Parameters.AddWithValue("$present", MediaItemStatus.Present.ToString());
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return (int)(long)(result ?? 0L);
    }

    public async Task SetStatusAsync(long id, MediaItemStatus status, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE media_item SET status = $status WHERE id = $id;";
        command.Parameters.AddWithValue("$status", status.ToString());
        command.Parameters.AddWithValue("$id", id);
        var rows = await command.ExecuteNonQueryAsync(cancellationToken);

        if (rows == 0)
        {
            throw new InvalidOperationException($"Media item {id} does not exist.");
        }
    }

    public async Task SetFavoriteAsync(long id, bool isFavorite, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE media_item SET favorite = $favorite WHERE id = $id;";
        command.Parameters.AddWithValue("$favorite", isFavorite ? 1L : 0L);
        command.Parameters.AddWithValue("$id", id);
        var rows = await command.ExecuteNonQueryAsync(cancellationToken);

        if (rows == 0)
        {
            throw new InvalidOperationException($"Media item {id} does not exist.");
        }
    }

    public async Task<BulkWriteResult> SetFavoritesAsync(
        IReadOnlyList<long> ids,
        bool isFavorite,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return BulkWriteResult.Empty;
        }

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE media_item SET favorite = $favorite WHERE id = $id;";
        command.Parameters.AddWithValue("$favorite", isFavorite ? 1L : 0L);
        var idParam = command.Parameters.Add("$id", SqliteType.Integer);

        var changed = new List<long>(ids.Count);
        var skipped = new List<long>();
        foreach (var id in ids)
        {
            idParam.Value = id;
            var rows = await command.ExecuteNonQueryAsync(cancellationToken);
            (rows > 0 ? changed : skipped).Add(id);
        }

        await transaction.CommitAsync(cancellationToken);
        return new BulkWriteResult(changed, skipped);
    }

    public Task SetRatingAsync(long id, int? rating, CancellationToken cancellationToken = default)
    {
        if (rating is < 1 or > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(rating), rating, "Rating must be between 1 and 5, or null.");
        }

        return SetRatingCoreAsync(id, rating, cancellationToken);
    }

    private async Task SetRatingCoreAsync(long id, int? rating, CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE media_item SET rating = $rating WHERE id = $id;";
        if (rating is null)
        {
            command.Parameters.AddWithValue("$rating", DBNull.Value);
        }
        else
        {
            command.Parameters.AddWithValue("$rating", (long)rating.Value);
        }

        command.Parameters.AddWithValue("$id", id);
        var rows = await command.ExecuteNonQueryAsync(cancellationToken);

        if (rows == 0)
        {
            throw new InvalidOperationException($"Media item {id} does not exist.");
        }
    }

    public Task<BulkWriteResult> SetRatingsAsync(
        IReadOnlyList<long> ids,
        int? rating,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (rating is < 1 or > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(rating), rating, "Rating must be between 1 and 5, or null.");
        }

        if (ids.Count == 0)
        {
            return Task.FromResult(BulkWriteResult.Empty);
        }

        return SetRatingsCoreAsync(ids, rating, cancellationToken);
    }

    private async Task<BulkWriteResult> SetRatingsCoreAsync(
        IReadOnlyList<long> ids,
        int? rating,
        CancellationToken cancellationToken)
    {
        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE media_item SET rating = $rating WHERE id = $id;";
        if (rating is null)
        {
            command.Parameters.AddWithValue("$rating", DBNull.Value);
        }
        else
        {
            command.Parameters.AddWithValue("$rating", (long)rating.Value);
        }

        var idParam = command.Parameters.Add("$id", SqliteType.Integer);

        var changed = new List<long>(ids.Count);
        var skipped = new List<long>();
        foreach (var id in ids)
        {
            idParam.Value = id;
            var rows = await command.ExecuteNonQueryAsync(cancellationToken);
            (rows > 0 ? changed : skipped).Add(id);
        }

        await transaction.CommitAsync(cancellationToken);
        return new BulkWriteResult(changed, skipped);
    }

    private static bool IsForeignKeyFailure(SqliteException ex) =>
        ex.SqliteExtendedErrorCode == 787; // SQLITE_CONSTRAINT_FOREIGNKEY

    public async Task<IReadOnlyList<MediaItem>> GetAllForLibraryAsync(
        long libraryId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText =
            """SELECT id, library_id, normalized_path, display_path, directory_path, file_name, extension, file_size_bytes, last_write_time_utc, date_added_utc, status, favorite, rating FROM media_item WHERE library_id = $libraryId ORDER BY normalized_path COLLATE NOCASE;""";
        command.Parameters.AddWithValue("$libraryId", libraryId);
        using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var items = new List<MediaItem>();
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadMediaItem(reader));
        }

        return items;
    }

    public async Task RecordObservationAsync(
        long id,
        long fileSizeBytes,
        DateTimeOffset lastWriteTimeUtc,
        MediaItemStatus status,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE media_item
            SET file_size_bytes = $size, last_write_time_utc = $mtime, status = $status
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$size", fileSizeBytes);
        command.Parameters.AddWithValue("$mtime", SqliteTime.Write(lastWriteTimeUtc));
        command.Parameters.AddWithValue("$status", status.ToString());
        command.Parameters.AddWithValue("$id", id);
        var rows = await command.ExecuteNonQueryAsync(cancellationToken);

        if (rows == 0)
        {
            throw new InvalidOperationException($"Media item {id} does not exist.");
        }
    }

    /// <summary>Batch observations share one transaction and one prepared statement.
    /// Unknown ids are rejected after the loop by comparing total rows updated.</summary>
    public async Task RecordObservationsAsync(
        IReadOnlyList<MediaObservation> observations,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(observations);
        if (observations.Count == 0)
        {
            return;
        }

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE media_item
                SET file_size_bytes = $size, last_write_time_utc = $mtime, status = $status
                WHERE id = $id;
                """;
            var sizeParam = command.Parameters.Add("$size", SqliteType.Integer);
            var mtimeParam = command.Parameters.Add("$mtime", SqliteType.Text);
            var statusParam = command.Parameters.Add("$status", SqliteType.Text);
            var idParam = command.Parameters.Add("$id", SqliteType.Integer);

            var updatedRows = 0L;
            foreach (var observation in observations)
            {
                sizeParam.Value = observation.FileSizeBytes;
                mtimeParam.Value = SqliteTime.Write(observation.LastWriteTimeUtc);
                statusParam.Value = observation.Status.ToString();
                idParam.Value = observation.MediaItemId;
                updatedRows += await command.ExecuteNonQueryAsync(cancellationToken);
            }

            if (updatedRows != observations.Count)
            {
                throw new InvalidOperationException("At least one media item to observe does not exist.");
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>Missing-file reconciliation, chunked so a huge library never builds one
    /// oversized write transaction (ADR 0046).</summary>
    public async Task SetStatusesAsync(
        IReadOnlyList<long> ids,
        MediaItemStatus status,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return;
        }

        const int chunkSize = 4096;
        for (var offset = 0; offset < ids.Count; offset += chunkSize)
        {
            var count = Math.Min(chunkSize, ids.Count - offset);
            await using var connection = _database.OpenConnection();
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
            try
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "UPDATE media_item SET status = $status WHERE id = $id;";
                command.Parameters.AddWithValue("$status", status.ToString());
                var idParam = command.Parameters.Add("$id", SqliteType.Integer);

                var updatedRows = 0L;
                for (var index = 0; index < count; index++)
                {
                    idParam.Value = ids[offset + index];
                    updatedRows += await command.ExecuteNonQueryAsync(cancellationToken);
                }

                if (updatedRows != count)
                {
                    throw new InvalidOperationException("At least one media item to update does not exist.");
                }

                await transaction.CommitAsync(cancellationToken);
            }
            catch (Exception)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }
    }

    private async Task<MediaItem?> QuerySingleOrDefaultAsync(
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

        using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return ReadMediaItem(reader);
    }

    internal static MediaItem ReadMediaItem(SqliteDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetInt64(7),
            SqliteTime.Read(reader.GetString(8)),
            SqliteTime.Read(reader.GetString(9)),
            ParseStatus(reader.GetString(10)),
            IsFavorite: reader.GetInt64(11) != 0,
            Rating: reader.IsDBNull(12) ? null : reader.GetInt32(12));

    private static MediaItemStatus ParseStatus(string value) =>
        Enum.TryParse<MediaItemStatus>(value, ignoreCase: false, out var status)
            ? status
            : throw new InvalidOperationException($"Unknown media item status '{value}'.");
}
