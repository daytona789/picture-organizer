using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;
using PictureOrganizer.Core.Media;

namespace PictureOrganizer.Infrastructure.Data;

public sealed class SqliteAlbumRepository(SqliteCatalogDatabase database) : IAlbumRepository
{
    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<IReadOnlyList<AlbumSummary>> GetAllSummariesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.id, a.name, a.is_smart, a.criteria_json, COUNT(ai.id) AS item_count
            FROM album a
            LEFT JOIN album_item ai ON ai.album_id = a.id
            GROUP BY a.id
            ORDER BY a.name COLLATE NOCASE;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var albums = new List<AlbumSummary>();
        var smartAlbumsToCount = new List<(int Index, SmartAlbumCriteria Criteria)>();

        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetInt64(0);
            var name = reader.GetString(1);
            var isSmart = !reader.IsDBNull(2) && reader.GetInt32(2) != 0;
            var criteriaJson = reader.IsDBNull(3) ? null : reader.GetString(3);
            var staticCount = Convert.ToInt32(reader.GetValue(4));

            SmartAlbumCriteria? criteria = null;
            if (isSmart && !string.IsNullOrWhiteSpace(criteriaJson))
            {
                try
                {
                    criteria = JsonSerializer.Deserialize<SmartAlbumCriteria>(criteriaJson);
                }
                catch
                {
                    // Fallback to null on corrupted json.
                }
            }

            var summary = new AlbumSummary(id, name, staticCount, isSmart, criteriaJson);
            if (isSmart && criteria is not null)
            {
                smartAlbumsToCount.Add((albums.Count, criteria));
            }

            albums.Add(summary);
        }

        foreach (var (index, criteria) in smartAlbumsToCount)
        {
            var dynamicCount = await CountSmartAlbumCriteriaAsync(connection, criteria, cancellationToken);
            albums[index] = albums[index] with { ItemCount = dynamicCount };
        }

        return albums;
    }

    public async Task<Album?> FindByIdAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, created_at_utc, is_smart, criteria_json FROM album WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new Album(
            reader.GetInt64(0),
            reader.GetString(1),
            SqliteTime.Read(reader.GetString(2)),
            !reader.IsDBNull(3) && reader.GetInt32(3) != 0,
            reader.IsDBNull(4) ? null : reader.GetString(4));
    }

    public async Task<Album?> FindByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, created_at_utc, is_smart, criteria_json FROM album WHERE name = $name COLLATE NOCASE LIMIT 1;";
        command.Parameters.AddWithValue("$name", name.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new Album(
            reader.GetInt64(0),
            reader.GetString(1),
            SqliteTime.Read(reader.GetString(2)),
            !reader.IsDBNull(3) && reader.GetInt32(3) != 0,
            reader.IsDBNull(4) ? null : reader.GetString(4));
    }

    public async Task<Album> CreateAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await using var connection = _database.OpenConnection();
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO album (name, created_at_utc, is_smart, criteria_json) VALUES ($name, $createdAtUtc, 0, NULL) RETURNING id;";
            insert.Parameters.AddWithValue("$name", name.Trim());
            insert.Parameters.AddWithValue("$createdAtUtc", SqliteTime.Write(DateTimeOffset.UtcNow));
            var id = await InsertWithIdAsync(insert, cancellationToken, ex =>
                new DuplicateEntityException($"An album named '{name}' already exists."));
            return new Album(id, name.Trim(), DateTimeOffset.UtcNow);
        }
    }

    /// <summary>Runs an INSERT … RETURNING id, one roundtrip for the insert and its id (ADR 0046).
    /// UNIQUE violations (code 19, non-foreign-key) map to the caller-contributed exception.</summary>
    private static async Task<long> InsertWithIdAsync(
        SqliteCommand insert,
        CancellationToken cancellationToken,
        Func<SqliteException, Exception> mapFailure)
    {
        try
        {
            var result = await insert.ExecuteScalarAsync(cancellationToken);
            return (long)(result ?? 0L);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19 && ex.SqliteExtendedErrorCode != 787)
        {
            throw mapFailure(ex);
        }
    }

    public async Task<Album> CreateSmartAlbumAsync(string name, SmartAlbumCriteria criteria, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(criteria);

        var criteriaJson = JsonSerializer.Serialize(criteria);
        var now = DateTimeOffset.UtcNow;

        await using var connection = _database.OpenConnection();
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = """
                INSERT INTO album (name, created_at_utc, is_smart, criteria_json)
                VALUES ($name, $createdAtUtc, 1, $criteriaJson)
                RETURNING id;
                """;
            insert.Parameters.AddWithValue("$name", name.Trim());
            insert.Parameters.AddWithValue("$createdAtUtc", SqliteTime.Write(now));
            insert.Parameters.AddWithValue("$criteriaJson", criteriaJson);
            var id = await InsertWithIdAsync(insert, cancellationToken, ex =>
                new DuplicateEntityException($"An album named '{name}' already exists."));
            return new Album(id, name.Trim(), now, true, criteriaJson);
        }
    }

    public async Task DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM album WHERE id = $id;"; // album_item rows cascade.
        command.Parameters.AddWithValue("$id", id);
        var rows = await command.ExecuteNonQueryAsync(cancellationToken);

        if (rows == 0)
        {
            throw new InvalidOperationException($"Album {id} does not exist.");
        }
    }

    public async Task AddItemAsync(long albumId, long mediaItemId, CancellationToken cancellationToken = default)
    {
        // One connection for the guard query and the insert (no FindByIdAsync detour, ADR 0046).
        await using var connection = _database.OpenConnection();
        using (var guard = connection.CreateCommand())
        {
            guard.CommandText = "SELECT is_smart FROM album WHERE id = $albumId;";
            guard.Parameters.AddWithValue("$albumId", albumId);
            var smartResult = await guard.ExecuteScalarAsync(cancellationToken);
            if (smartResult is null)
            {
                throw new InvalidOperationException($"Album {albumId} does not exist.");
            }

            if (Convert.ToInt32(smartResult) != 0)
            {
                throw new InvalidOperationException("Cannot manually add or remove photos from a smart album.");
            }
        }

        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO album_item (album_id, media_item_id, added_at_utc)
            VALUES ($albumId, $itemId, $addedAtUtc);
            """;
        command.Parameters.AddWithValue("$albumId", albumId);
        command.Parameters.AddWithValue("$itemId", mediaItemId);
        command.Parameters.AddWithValue("$addedAtUtc", SqliteTime.Write(DateTimeOffset.UtcNow));
        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19 && ex.SqliteExtendedErrorCode != 787)
        {
            throw new DuplicateEntityException($"Media item {mediaItemId} is already in album {albumId}.");
        }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 787)
        {
            throw new InvalidOperationException("Unknown album or media item.", ex);
        }
    }

    public async Task<BulkWriteResult> AddItemsAsync(
        long albumId,
        IReadOnlyList<long> mediaItemIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaItemIds);
        if (mediaItemIds.Count == 0)
        {
            return BulkWriteResult.Empty;
        }

        var album = await FindByIdAsync(albumId, cancellationToken)
            ?? throw new InvalidOperationException($"Album {albumId} does not exist.");

        if (album.IsSmart)
        {
            throw new InvalidOperationException("Cannot manually add or remove photos from a smart album.");
        }

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO album_item (album_id, media_item_id, added_at_utc)
            VALUES ($albumId, $itemId, $addedAtUtc);
            """;
        command.Parameters.AddWithValue("$albumId", albumId);
        command.Parameters.AddWithValue("$addedAtUtc", SqliteTime.Write(DateTimeOffset.UtcNow));
        var itemParam = command.Parameters.Add("$itemId", SqliteType.Integer);

        var changed = new List<long>(mediaItemIds.Count);
        var skipped = new List<long>();
        foreach (var id in mediaItemIds)
        {
            itemParam.Value = id;
            var rows = await command.ExecuteNonQueryAsync(cancellationToken);
            (rows > 0 ? changed : skipped).Add(id);
        }

        await transaction.CommitAsync(cancellationToken);
        return new BulkWriteResult(changed, skipped);
    }

    public async Task RemoveItemAsync(long albumId, long mediaItemId, CancellationToken cancellationToken = default)
    {
        var album = await FindByIdAsync(albumId, cancellationToken)
            ?? throw new InvalidOperationException($"Album {albumId} does not exist.");

        if (album.IsSmart)
        {
            throw new InvalidOperationException("Cannot manually add or remove photos from a smart album.");
        }

        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM album_item WHERE album_id = $albumId AND media_item_id = $itemId;";
        command.Parameters.AddWithValue("$albumId", albumId);
        command.Parameters.AddWithValue("$itemId", mediaItemId);
        var rows = await command.ExecuteNonQueryAsync(cancellationToken);

        if (rows == 0)
        {
            throw new InvalidOperationException($"Media item {mediaItemId} is not in album {albumId}.");
        }
    }

    public async Task<Album> CreateWithItemsAsync(string name, IReadOnlyList<long> mediaItemIds, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(mediaItemIds);

        await using var connection = _database.OpenConnection();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        long albumId;

        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO album (name, created_at_utc, is_smart, criteria_json) VALUES ($name, $createdAtUtc, 0, NULL) RETURNING id;";
            insert.Parameters.AddWithValue("$name", name.Trim());
            insert.Parameters.AddWithValue("$createdAtUtc", SqliteTime.Write(now));
            albumId = await InsertWithIdAsync(insert, cancellationToken, ex =>
                new DuplicateEntityException($"An album named '{name}' already exists."));
        }

        if (mediaItemIds.Count > 0)
        {
            using var itemCmd = connection.CreateCommand();
            itemCmd.Transaction = transaction;
            itemCmd.CommandText = """
                INSERT OR IGNORE INTO album_item (album_id, media_item_id, added_at_utc)
                VALUES ($albumId, $itemId, $addedAtUtc);
                """;
            itemCmd.Parameters.AddWithValue("$albumId", albumId);
            var itemParam = itemCmd.Parameters.Add("$itemId", SqliteType.Integer);
            itemCmd.Parameters.AddWithValue("$addedAtUtc", SqliteTime.Write(now));

            foreach (var itemId in mediaItemIds)
            {
                itemParam.Value = itemId;
                await itemCmd.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return new Album(albumId, name.Trim(), now);
    }

    public async Task<FolderAlbumImportResult> ImportFolderAlbumsAsync(long? libraryId = null, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();

        var resolvedFolderTitles = new Dictionary<(string DirectoryPath, string RootPath), string?>();
        var itemsByAlbum = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);

        using (var queryCmd = connection.CreateCommand())
        {
            queryCmd.CommandText = """
                SELECT m.id, m.directory_path, l.root_path
                FROM media_item m
                JOIN library l ON l.id = m.library_id
                WHERE m.status = 'Present'
                  AND ($libraryId IS NULL OR m.library_id = $libraryId);
                """;
            queryCmd.Parameters.AddWithValue("$libraryId", (object?)libraryId ?? DBNull.Value);

            await using var reader = await queryCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var itemId = reader.GetInt64(0);
                var directoryPath = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                var rootPath = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);

                var key = (directoryPath, rootPath);
                if (!resolvedFolderTitles.TryGetValue(key, out var albumTitle))
                {
                    albumTitle = ResolveFolderOrMetadataAlbumTitle(directoryPath, rootPath);
                    resolvedFolderTitles[key] = albumTitle;
                }

                if (!string.IsNullOrWhiteSpace(albumTitle))
                {
                    if (!itemsByAlbum.TryGetValue(albumTitle, out var list))
                    {
                        list = [];
                        itemsByAlbum[albumTitle] = list;
                    }

                    list.Add(itemId);
                }
            }
        }

        if (itemsByAlbum.Count == 0)
        {
            return new FolderAlbumImportResult(0, 0, 0);
        }

        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);

        var existingAlbums = new Dictionary<string, (long Id, bool IsSmart)>(StringComparer.OrdinalIgnoreCase);
        using (var existingCmd = connection.CreateCommand())
        {
            existingCmd.Transaction = transaction;
            existingCmd.CommandText = "SELECT id, name, is_smart FROM album;";
            await using var reader = await existingCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var id = reader.GetInt64(0);
                var name = reader.GetString(1);
                var isSmart = !reader.IsDBNull(2) && reader.GetInt32(2) != 0;
                existingAlbums[name] = (id, isSmart);
            }
        }

        int albumsCreated = 0;
        int albumsUpdated = 0;
        int photosLinked = 0;
        var nowText = SqliteTime.Write(DateTimeOffset.UtcNow);

        using var insertAlbumCmd = connection.CreateCommand();
        insertAlbumCmd.Transaction = transaction;
        insertAlbumCmd.CommandText = "INSERT INTO album (name, created_at_utc, is_smart, criteria_json) VALUES ($name, $createdAtUtc, 0, NULL) RETURNING id;";
        var albumNameParam = insertAlbumCmd.Parameters.Add("$name", SqliteType.Text);
        insertAlbumCmd.Parameters.AddWithValue("$createdAtUtc", nowText);

        using var insertItemCmd = connection.CreateCommand();
        insertItemCmd.Transaction = transaction;
        insertItemCmd.CommandText = """
            INSERT OR IGNORE INTO album_item (album_id, media_item_id, added_at_utc)
            VALUES ($albumId, $itemId, $addedAtUtc);
            """;
        var itemAlbumIdParam = insertItemCmd.Parameters.Add("$albumId", SqliteType.Integer);
        var itemMediaIdParam = insertItemCmd.Parameters.Add("$itemId", SqliteType.Integer);
        insertItemCmd.Parameters.AddWithValue("$addedAtUtc", nowText);

        foreach (var (albumTitle, itemIds) in itemsByAlbum)
        {
            cancellationToken.ThrowIfCancellationRequested();

            long albumId;
            bool wasCreated = false;

            if (existingAlbums.TryGetValue(albumTitle, out var existing))
            {
                if (existing.IsSmart)
                {
                    // Never manually insert membership rows into a dynamic smart album.
                    continue;
                }

                albumId = existing.Id;
            }
            else
            {
                albumNameParam.Value = albumTitle;
                albumId = (long)(await insertAlbumCmd.ExecuteScalarAsync(cancellationToken) ?? 0L);
                existingAlbums[albumTitle] = (albumId, false);
                wasCreated = true;
                albumsCreated++;
            }

            itemAlbumIdParam.Value = albumId;
            int groupLinked = 0;
            foreach (var itemId in itemIds)
            {
                itemMediaIdParam.Value = itemId;
                groupLinked += await insertItemCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            photosLinked += groupLinked;
            if (!wasCreated && groupLinked > 0)
            {
                albumsUpdated++;
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return new FolderAlbumImportResult(albumsCreated, albumsUpdated, photosLinked);
    }

    internal static string? ResolveFolderOrMetadataAlbumTitle(string? directoryPath, string? libraryRootPath)
    {
        var folderTitle = FolderAlbumResolver.ResolveAlbumTitle(directoryPath, libraryRootPath);
        if (string.IsNullOrWhiteSpace(folderTitle))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(directoryPath))
        {
            var metadataPath = Path.Combine(directoryPath, "metadata.json");
            if (File.Exists(metadataPath))
            {
                try
                {
                    using var stream = File.OpenRead(metadataPath);
                    using var doc = JsonDocument.Parse(stream);
                    if (doc.RootElement.TryGetProperty("title", out var titleProp))
                    {
                        var parsedTitle = titleProp.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(parsedTitle) && !FolderAlbumResolver.IsExcludedFolderName(parsedTitle))
                        {
                            return parsedTitle;
                        }
                    }
                }
                catch
                {
                    // Fall back to folder name when metadata.json is unreadable or malformed.
                }
            }
        }

        return folderTitle;
    }

    internal static async Task<int> CountSmartAlbumCriteriaAsync(
        SqliteConnection connection,
        SmartAlbumCriteria criteria,
        CancellationToken cancellationToken)
    {
        using var count = connection.CreateCommand();
        var sql = """
            SELECT COUNT(*)
            FROM media_item m
            LEFT JOIN media_metadata mm ON mm.media_item_id = m.id
            WHERE m.status = 'Present'
              AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions))
              AND ($libraryId IS NULL OR m.library_id = $libraryId)
              AND ($favoritesOnly = 0 OR m.favorite = 1)
              AND ($minRating IS NULL OR m.rating >= $minRating)
              AND ($fromDate IS NULL OR mm.date_taken_utc >= $fromDate)
              AND ($toDate IS NULL OR mm.date_taken_utc <= $toDate)
              AND ($tagId IS NULL OR EXISTS (
                    SELECT 1 FROM media_tag mt WHERE mt.media_item_id = m.id AND mt.tag_id = $tagId))
              AND ($personId IS NULL OR EXISTS (
                    SELECT 1 FROM person_face pf
                    JOIN detected_face df ON df.id = pf.face_id
                    WHERE df.media_item_id = m.id AND pf.person_id = $personId))
            """.TrimEnd();

        var matchExpression = SqliteSearchQuery.BuildMatchExpression(criteria.TextQuery);
        if (matchExpression.Length > 0)
        {
            sql += "\n  AND (m.id IN (SELECT rowid FROM media_fts WHERE media_fts MATCH $match) OR m.id IN (SELECT rowid FROM ocr_fts WHERE ocr_fts MATCH $match))";
        }

        sql += ";";
        count.CommandText = sql;
        count.Parameters.AddWithValue("$extensions", BuildExtensionJson());
        count.Parameters.AddWithValue("$libraryId", (object?)criteria.LibraryId ?? DBNull.Value);
        count.Parameters.AddWithValue("$favoritesOnly", criteria.FavoritesOnly ? 1 : 0);
        count.Parameters.AddWithValue("$minRating", (object?)criteria.MinRating ?? DBNull.Value);
        count.Parameters.AddWithValue("$fromDate", criteria.FromDateUtc.HasValue ? SqliteTime.Write(criteria.FromDateUtc.Value) : DBNull.Value);
        count.Parameters.AddWithValue("$toDate", criteria.ToDateUtc.HasValue ? SqliteTime.Write(criteria.ToDateUtc.Value) : DBNull.Value);
        count.Parameters.AddWithValue("$tagId", (object?)criteria.TagId ?? DBNull.Value);
        count.Parameters.AddWithValue("$personId", (object?)criteria.PersonId ?? DBNull.Value);
        if (matchExpression.Length > 0)
        {
            count.Parameters.AddWithValue("$match", matchExpression);
        }

        var result = await count.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(result);
    }

    private static string BuildExtensionJson() =>
        "[" + string.Join(",", ImageFormats.ProcessableExtensions.Select(e => "\"" + e.ToUpperInvariant() + "\"")) + "]";
}
