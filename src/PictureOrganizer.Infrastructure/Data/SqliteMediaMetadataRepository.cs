using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Media;
using PictureOrganizer.Infrastructure.Data;

namespace PictureOrganizer.Infrastructure.Data;

public sealed class SqliteMediaMetadataRepository(SqliteCatalogDatabase database) : IMediaMetadataRepository
{
    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task UpsertAsync(MediaMetadata metadata, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO media_metadata (
                media_item_id, source_file_size_bytes, source_last_write_time_utc,
                camera_make, camera_model, date_taken_utc,
                width_px, height_px, orientation, gps_latitude, gps_longitude,
                duration_seconds)
            VALUES (
                $mediaItemId, $sourceSize, $sourceMtime,
                $cameraMake, $cameraModel, $dateTakenUtc,
                $widthPx, $heightPx, $orientation, $gpsLatitude, $gpsLongitude,
                $durationSeconds)
            ON CONFLICT (media_item_id) DO UPDATE SET
                source_file_size_bytes     = excluded.source_file_size_bytes,
                source_last_write_time_utc = excluded.source_last_write_time_utc,
                camera_make                = excluded.camera_make,
                camera_model               = excluded.camera_model,
                date_taken_utc             = excluded.date_taken_utc,
                width_px                   = excluded.width_px,
                height_px                  = excluded.height_px,
                orientation                = excluded.orientation,
                gps_latitude               = excluded.gps_latitude,
                gps_longitude              = excluded.gps_longitude,
                duration_seconds           = excluded.duration_seconds;
            """;
        command.Parameters.AddWithValue("$mediaItemId", metadata.MediaItemId);
        command.Parameters.AddWithValue("$sourceSize", metadata.SourceFileSizeBytes);
        command.Parameters.AddWithValue("$sourceMtime", SqliteTime.Write(metadata.SourceLastWriteTimeUtc));
        command.Parameters.AddWithValue("$cameraMake", (object?)metadata.CameraMake ?? DBNull.Value);
        command.Parameters.AddWithValue("$cameraModel", (object?)metadata.CameraModel ?? DBNull.Value);
        command.Parameters.AddWithValue("$dateTakenUtc", metadata.DateTakenUtc is { } taken ? SqliteTime.Write(taken) : DBNull.Value);
        command.Parameters.AddWithValue("$widthPx", (object?)metadata.WidthPx ?? DBNull.Value);
        command.Parameters.AddWithValue("$heightPx", (object?)metadata.HeightPx ?? DBNull.Value);
        command.Parameters.AddWithValue("$orientation", metadata.Orientation);
        command.Parameters.AddWithValue("$gpsLatitude", (object?)metadata.GpsLatitude ?? DBNull.Value);
        command.Parameters.AddWithValue("$gpsLongitude", (object?)metadata.GpsLongitude ?? DBNull.Value);
        command.Parameters.AddWithValue("$durationSeconds", (object?)metadata.DurationSeconds ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<MediaMetadata?> FindForItemAsync(long mediaItemId, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT media_item_id, source_file_size_bytes, source_last_write_time_utc,
                   camera_make, camera_model, date_taken_utc,
                   width_px, height_px, orientation, gps_latitude, gps_longitude,
                   duration_seconds
            FROM media_metadata WHERE media_item_id = $id;
            """;
        command.Parameters.AddWithValue("$id", mediaItemId);
        using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return ReadMetadata(reader);
    }

    public async Task<int> RecoverDatesFromFilenamesAsync(long? libraryId = null, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();

        var candidates = new List<(long MediaItemId, string FileName, DateTimeOffset CurrentTaken, DateTimeOffset SourceMtime)>();
        using (var selectCmd = connection.CreateCommand())
        {
            selectCmd.CommandText = """
                SELECT m.id, m.file_name, mm.date_taken_utc, mm.source_last_write_time_utc
                FROM media_item m
                JOIN media_metadata mm ON mm.media_item_id = m.id
                WHERE m.status = 'Present'
                  AND ($libraryId IS NULL OR m.library_id = $libraryId);
                """;
            selectCmd.Parameters.AddWithValue("$libraryId", (object?)libraryId ?? DBNull.Value);

            await using var reader = await selectCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var id = reader.GetInt64(0);
                var fileName = reader.GetString(1);
                var dateTakenStr = reader.IsDBNull(2) ? null : reader.GetString(2);
                var sourceMtimeStr = reader.GetString(3);

                var dateTaken = dateTakenStr is null ? DateTimeOffset.MinValue : SqliteTime.Read(dateTakenStr);
                var sourceMtime = SqliteTime.Read(sourceMtimeStr);
                candidates.Add((id, fileName, dateTaken, sourceMtime));
            }
        }

        var updates = new List<(long MediaItemId, DateTimeOffset NewDateTaken)>();
        foreach (var (id, fileName, currentTaken, sourceMtime) in candidates)
        {
            var parsed = FilenameDateParser.TryParse(fileName);
            if (parsed is null)
            {
                continue;
            }

            var isFallback = currentTaken == DateTimeOffset.MinValue || Math.Abs((currentTaken - sourceMtime).TotalSeconds) <= 2;
            var isObviousMismatch = currentTaken.Year > parsed.Value.Year && currentTaken >= sourceMtime;

            if (isFallback || isObviousMismatch)
            {
                if (currentTaken != parsed.Value)
                {
                    updates.Add((id, parsed.Value));
                }
            }
        }

        if (updates.Count == 0)
        {
            return 0;
        }

        using var transaction = connection.BeginTransaction();
        using var updateCmd = connection.CreateCommand();
        updateCmd.Transaction = transaction;
        updateCmd.CommandText = "UPDATE media_metadata SET date_taken_utc = $dateTaken WHERE media_item_id = $id;";
        var dateParam = updateCmd.Parameters.Add("$dateTaken", SqliteType.Text);
        var idParam = updateCmd.Parameters.Add("$id", SqliteType.Integer);

        foreach (var (id, newDate) in updates)
        {
            dateParam.Value = SqliteTime.Write(newDate);
            idParam.Value = id;
            await updateCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return updates.Count;
    }

    public async Task<IReadOnlyDictionary<long, (long SizeBytes, DateTimeOffset LastWriteTimeUtc)>> GetFileStampsForLibraryAsync(
        long libraryId,
        CancellationToken cancellationToken = default)
    {
        var dict = new Dictionary<long, (long SizeBytes, DateTimeOffset LastWriteTimeUtc)>();
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.media_item_id, m.source_file_size_bytes, m.source_last_write_time_utc
            FROM media_metadata m
            INNER JOIN media_item i ON m.media_item_id = i.id
            WHERE i.library_id = $libraryId;
            """;
        command.Parameters.AddWithValue("$libraryId", libraryId);
        using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var itemId = reader.GetInt64(0);
            var size = reader.GetInt64(1);
            var mtime = SqliteTime.Read(reader.GetString(2));
            dict[itemId] = (size, mtime);
        }

        return dict;
    }

    internal static MediaMetadata ReadMetadata(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetInt64(1),
        SqliteTime.Read(reader.GetString(2)),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.IsDBNull(5) ? null : SqliteTime.Read(reader.GetString(5)),
        reader.IsDBNull(6) ? null : reader.GetInt32(6),
        reader.IsDBNull(7) ? null : reader.GetInt32(7),
        reader.GetInt32(8),
        reader.IsDBNull(9) ? null : reader.GetDouble(9),
        reader.IsDBNull(10) ? null : reader.GetDouble(10),
        reader.FieldCount > 11 && !reader.IsDBNull(11) ? reader.GetDouble(11) : null);
}
