using System.Text.Json;
using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Gallery;
using PictureOrganizer.Core.Media;

namespace PictureOrganizer.Infrastructure.Data;

/// <summary>
/// Paged gallery projections over the catalog. Ordering is deterministic:
/// dated items newest-first, undated items last, media id descending as final tiebreak
/// (equivalent pre-0020 shape; ordering rides the
/// (library_id, status, capture_date_utc DESC, id DESC) index instead of a temp sort).
/// </summary>
public sealed class SqliteGalleryQuery(SqliteCatalogDatabase database) : IGalleryQuery
{
    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<GalleryPageResult> QueryPageAsync(
        long libraryId,
        GalleryPageRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(request.Offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.Limit);

        await using var connection = _database.OpenConnection();

        var total = await CountAsync(connection, libraryId, cancellationToken);
        if (total == 0)
        {
            return new GalleryPageResult([], 0, false);
        }

        var entries = new List<GalleryEntry>(Math.Min(request.Limit, total));
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT m.id, m.library_id, m.file_name, m.display_path, m.directory_path, m.extension,
                       mm.date_taken_utc, mm.width_px, mm.height_px,
                       COALESCE(mm.orientation, 1), mm.camera_make, mm.camera_model,
                       mm.gps_latitude, mm.gps_longitude,
                       mm.duration_seconds,
                       grid.relative_path,
                       m.favorite, m.rating
                FROM media_item m
                LEFT JOIN media_metadata mm ON mm.media_item_id = m.id
                LEFT JOIN thumbnail grid ON grid.media_item_id = m.id AND grid.variant = 'Grid'
                WHERE m.status = 'Present'
                  AND m.library_id = $libraryId
                  AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions))
                ORDER BY m.capture_date_utc DESC, m.id DESC
                LIMIT $limit OFFSET $offset;
                """;
            command.Parameters.AddWithValue("$libraryId", libraryId);
            command.Parameters.AddWithValue("$extensions", BuildExtensionJson());
            command.Parameters.AddWithValue("$limit", request.Limit);
            command.Parameters.AddWithValue("$offset", request.Offset);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                entries.Add(ReadEntry(reader));
            }
        }

        var hasMore = request.Offset + entries.Count < total;
        return new GalleryPageResult(entries, total, hasMore);
    }

    public async Task<GalleryEntry?> FindDetailAsync(long mediaItemId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.id, m.library_id, m.file_name, m.display_path, m.directory_path, m.extension,
                   mm.date_taken_utc, mm.width_px, mm.height_px,
                   COALESCE(mm.orientation, 1), mm.camera_make, mm.camera_model,
                   mm.gps_latitude, mm.gps_longitude,
                   mm.duration_seconds,
                   grid.relative_path,
                   preview.relative_path,
                   m.favorite, m.rating
            FROM media_item m
            LEFT JOIN media_metadata mm ON mm.media_item_id = m.id
            LEFT JOIN thumbnail grid ON grid.media_item_id = m.id AND grid.variant = 'Grid'
            LEFT JOIN thumbnail preview ON preview.media_item_id = m.id AND preview.variant = 'Preview'
            WHERE m.id = $id;
            """;
        command.Parameters.AddWithValue("$id", mediaItemId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken) || reader.IsDBNull(0))
        {
            return null;
        }

        return ReadEntry(reader);
    }

    public async Task<GalleryPageResult> QueryAlbumPageAsync(
        long albumId,
        GalleryPageRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(request.Offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.Limit);

        await using var connection = _database.OpenConnection();

        var (isSmart, criteria) = await ReadAlbumInfoAsync(connection, albumId, cancellationToken);
        var total = await CountAlbumAsync(connection, albumId, isSmart ? (criteria ?? new SmartAlbumCriteria()) : null, cancellationToken);
        if (total == 0)
        {
            return new GalleryPageResult([], 0, false);
        }

        var entries = new List<GalleryEntry>(Math.Min(request.Limit, total));
        using (var command = connection.CreateCommand())
        {
            if (isSmart)
            {
                var smart = criteria ?? new SmartAlbumCriteria();
                var sql = """
                    SELECT m.id, m.library_id, m.file_name, m.display_path, m.directory_path, m.extension,
                           mm.date_taken_utc, mm.width_px, mm.height_px,
                           COALESCE(mm.orientation, 1), mm.camera_make, mm.camera_model,
                           mm.gps_latitude, mm.gps_longitude,
                           grid.relative_path,
                           m.favorite, m.rating
                    FROM media_item m
                    LEFT JOIN media_metadata mm ON mm.media_item_id = m.id
                    LEFT JOIN thumbnail grid ON grid.media_item_id = m.id AND grid.variant = 'Grid'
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

                var matchExpression = SqliteSearchQuery.BuildMatchExpression(smart.TextQuery);
                if (matchExpression.Length > 0)
                {
                    sql += "\n  AND (m.id IN (SELECT rowid FROM media_fts WHERE media_fts MATCH $match) OR m.id IN (SELECT rowid FROM ocr_fts WHERE ocr_fts MATCH $match))";
                }

                sql += "\nORDER BY m.capture_date_utc DESC, m.id DESC\nLIMIT $limit OFFSET $offset;";
                command.CommandText = sql;
                command.Parameters.AddWithValue("$extensions", BuildExtensionJson());
                command.Parameters.AddWithValue("$libraryId", (object?)smart.LibraryId ?? DBNull.Value);
                command.Parameters.AddWithValue("$favoritesOnly", smart.FavoritesOnly ? 1 : 0);
                command.Parameters.AddWithValue("$minRating", (object?)smart.MinRating ?? DBNull.Value);
                command.Parameters.AddWithValue("$fromDate", smart.FromDateUtc.HasValue ? SqliteTime.Write(smart.FromDateUtc.Value) : DBNull.Value);
                command.Parameters.AddWithValue("$toDate", smart.ToDateUtc.HasValue ? SqliteTime.Write(smart.ToDateUtc.Value) : DBNull.Value);
                command.Parameters.AddWithValue("$tagId", (object?)smart.TagId ?? DBNull.Value);
                command.Parameters.AddWithValue("$personId", (object?)smart.PersonId ?? DBNull.Value);
                if (matchExpression.Length > 0)
                {
                    command.Parameters.AddWithValue("$match", matchExpression);
                }
            }
            else
            {
                command.CommandText = """
                    SELECT m.id, m.library_id, m.file_name, m.display_path, m.directory_path, m.extension,
                           mm.date_taken_utc, mm.width_px, mm.height_px,
                           COALESCE(mm.orientation, 1), mm.camera_make, mm.camera_model,
                           mm.gps_latitude, mm.gps_longitude,
                           mm.duration_seconds,
                           grid.relative_path,
                           m.favorite, m.rating
                    FROM album_item ai
                    JOIN media_item m ON m.id = ai.media_item_id
                    LEFT JOIN media_metadata mm ON mm.media_item_id = m.id
                    LEFT JOIN thumbnail grid ON grid.media_item_id = m.id AND grid.variant = 'Grid'
                    WHERE ai.album_id = $albumId
                      AND m.status = 'Present'
                      AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions))
                    ORDER BY ai.added_at_utc DESC, m.id DESC
                    LIMIT $limit OFFSET $offset;
                    """;
                command.Parameters.AddWithValue("$albumId", albumId);
                command.Parameters.AddWithValue("$extensions", BuildExtensionJson());
            }

            command.Parameters.AddWithValue("$limit", request.Limit);
            command.Parameters.AddWithValue("$offset", request.Offset);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                entries.Add(ReadEntry(reader));
            }
        }

        var hasMore = request.Offset + entries.Count < total;
        return new GalleryPageResult(entries, total, hasMore);
    }

    public async Task<GalleryPageResult> QueryPersonPageAsync(
        long personId,
        GalleryPageRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(request.Offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.Limit);

        await using var connection = _database.OpenConnection();

        var total = await CountPersonAsync(connection, personId, cancellationToken);
        if (total == 0)
        {
            return new GalleryPageResult([], 0, false);
        }

        var entries = new List<GalleryEntry>(Math.Min(request.Limit, total));
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT DISTINCT m.id, m.library_id, m.file_name, m.display_path, m.directory_path, m.extension,
                       mm.date_taken_utc, mm.width_px, mm.height_px,
                       COALESCE(mm.orientation, 1), mm.camera_make, mm.camera_model,
                       mm.gps_latitude, mm.gps_longitude,
                       mm.duration_seconds,
                       grid.relative_path,
                       m.favorite, m.rating
                FROM person_face pf
                JOIN detected_face df ON df.id = pf.face_id
                JOIN media_item m ON m.id = df.media_item_id
                LEFT JOIN media_metadata mm ON mm.media_item_id = m.id
                LEFT JOIN thumbnail grid ON grid.media_item_id = m.id AND grid.variant = 'Grid'
                WHERE pf.person_id = $personId
                  AND m.status = 'Present'
                  AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions))
                ORDER BY m.capture_date_utc DESC, m.id DESC
                LIMIT $limit OFFSET $offset;
                """;
            command.Parameters.AddWithValue("$personId", personId);
            command.Parameters.AddWithValue("$extensions", BuildExtensionJson());
            command.Parameters.AddWithValue("$limit", request.Limit);
            command.Parameters.AddWithValue("$offset", request.Offset);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                entries.Add(ReadEntry(reader));
            }
        }

        var hasMore = request.Offset + entries.Count < total;
        return new GalleryPageResult(entries, total, hasMore);
    }

    private static async Task<int> CountPersonAsync(SqliteConnection connection, long personId, CancellationToken cancellationToken)
    {
        using var count = connection.CreateCommand();
        count.CommandText = """
            SELECT COUNT(DISTINCT m.id)
            FROM person_face pf
            JOIN detected_face df ON df.id = pf.face_id
            JOIN media_item m ON m.id = df.media_item_id
            WHERE pf.person_id = $personId
              AND m.status = 'Present'
              AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions));
            """;
        count.Parameters.AddWithValue("$personId", personId);
        count.Parameters.AddWithValue("$extensions", BuildExtensionJson());
        var result = await count.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(result);
    }

    private static async Task<(bool IsSmart, SmartAlbumCriteria? Criteria)> ReadAlbumInfoAsync(
        SqliteConnection connection,
        long albumId,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT is_smart, criteria_json FROM album WHERE id = $id;";
        command.Parameters.AddWithValue("$id", albumId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
        {
            var isSmart = !reader.IsDBNull(0) && reader.GetInt32(0) != 0;
            var json = reader.IsDBNull(1) ? null : reader.GetString(1);
            if (isSmart && !string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    return (true, JsonSerializer.Deserialize<SmartAlbumCriteria>(json));
                }
                catch
                {
                    return (true, null);
                }
            }

            return (isSmart, null);
        }

        return (false, null);
    }

    private static async Task<int> CountAlbumAsync(SqliteConnection connection, long albumId, SmartAlbumCriteria? smartCriteria, CancellationToken cancellationToken)
    {
        if (smartCriteria is not null)
        {
            return await SqliteAlbumRepository.CountSmartAlbumCriteriaAsync(connection, smartCriteria, cancellationToken);
        }

        using var count = connection.CreateCommand();
        count.CommandText = """
            SELECT COUNT(*)
            FROM album_item ai
            JOIN media_item m ON m.id = ai.media_item_id
            WHERE ai.album_id = $albumId
              AND m.status = 'Present'
              AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions));
            """;
        count.Parameters.AddWithValue("$albumId", albumId);
        count.Parameters.AddWithValue("$extensions", BuildExtensionJson());
        var result = await count.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(result);
    }

    private static async Task<int> CountAsync(SqliteConnection connection, long libraryId, CancellationToken cancellationToken)
    {
        using var count = connection.CreateCommand();
        count.CommandText = """
            SELECT COUNT(*)
            FROM media_item m
            WHERE m.status = 'Present'
              AND m.library_id = $libraryId
              AND UPPER(m.extension) IN (SELECT value FROM json_each($extensions));
            """;
        count.Parameters.AddWithValue("$libraryId", libraryId);
        count.Parameters.AddWithValue("$extensions", BuildExtensionJson());
        var result = await count.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(result);
    }

    /// <summary>Serializes the processable set for SQLite's json_each; keeps one source of truth.</summary>
    private static string BuildExtensionJson() =>
        "[" + string.Join(",", ImageFormats.ProcessableExtensions.Select(e => "\"" + e.ToUpperInvariant() + "\"")) + "]";

    /// <summary>Shared projection reader for gallery-shaped queries (also used by search).
    /// Page projections have 17 columns; detail adds Preview at 15, shifting favorite/rating.</summary>
    internal static GalleryEntry ReadEntry(SqliteDataReader reader) => new(
        MediaItemId: reader.GetInt64(0),
        LibraryId: reader.GetInt64(1),
        FileName: reader.GetString(2),
        DisplayPath: reader.GetString(3),
        DirectoryPath: reader.GetString(4),
        Extension: reader.GetString(5),
        DateTakenUtc: reader.IsDBNull(6) ? null : SqliteTime.Read(reader.GetString(6)),
        WidthPx: reader.IsDBNull(7) ? null : reader.GetInt32(7),
        HeightPx: reader.IsDBNull(8) ? null : reader.GetInt32(8),
        Orientation: Math.Clamp(reader.GetInt32(9), 1, 8),
        CameraMake: reader.IsDBNull(10) ? null : reader.GetString(10),
        CameraModel: reader.IsDBNull(11) ? null : reader.GetString(11),
        GridThumbnailRelativePath: reader.IsDBNull(15) ? null : NormalizeRelativePath(reader.GetString(15)))
    {
        GpsLatitude = reader.IsDBNull(12) ? null : reader.GetDouble(12),
        GpsLongitude = reader.IsDBNull(13) ? null : reader.GetDouble(13),
        DurationSeconds = reader.IsDBNull(14) ? null : reader.GetDouble(14),

        // Favorite/rating are always the final two columns in every projection.
        IsFavorite = !reader.IsDBNull(reader.FieldCount - 2) && reader.GetInt64(reader.FieldCount - 2) != 0,
        Rating = reader.IsDBNull(reader.FieldCount - 1) ? null : reader.GetInt32(reader.FieldCount - 1),
        PreviewThumbnailRelativePath = reader.FieldCount > 17 && !reader.IsDBNull(16)
            ? NormalizeRelativePath(reader.GetString(16))
            : null,
    };

    /// <summary>Cache-relative paths are stored with forward slashes already; normalize defensively.</summary>
    private static string NormalizeRelativePath(string value) =>
        value.Replace('\\', '/').TrimStart('/');
}
