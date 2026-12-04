using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Infrastructure.Data;

public sealed class SqliteThumbnailRepository(SqliteCatalogDatabase database) : IThumbnailRepository
{
    private readonly SqliteCatalogDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task UpsertAsync(Thumbnail thumbnail, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(thumbnail);

        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO thumbnail (
                media_item_id, variant, relative_path, format,
                width_px, height_px, source_file_size_bytes, source_last_write_time_utc,
                generated_at_utc)
            VALUES (
                $mediaItemId, $variant, $relativePath, $format,
                $widthPx, $heightPx, $sourceSize, $sourceMtime, $generatedAtUtc)
            ON CONFLICT (media_item_id, variant) DO UPDATE SET
                relative_path              = excluded.relative_path,
                format                     = excluded.format,
                width_px                   = excluded.width_px,
                height_px                  = excluded.height_px,
                source_file_size_bytes     = excluded.source_file_size_bytes,
                source_last_write_time_utc = excluded.source_last_write_time_utc,
                generated_at_utc           = excluded.generated_at_utc;
            """;
        command.Parameters.AddWithValue("$mediaItemId", thumbnail.MediaItemId);
        command.Parameters.AddWithValue("$variant", thumbnail.Variant.ToString());
        command.Parameters.AddWithValue("$relativePath", thumbnail.RelativePath);
        command.Parameters.AddWithValue("$format", thumbnail.Format);
        command.Parameters.AddWithValue("$widthPx", thumbnail.WidthPx);
        command.Parameters.AddWithValue("$heightPx", thumbnail.HeightPx);
        command.Parameters.AddWithValue("$sourceSize", thumbnail.SourceFileSizeBytes);
        command.Parameters.AddWithValue("$sourceMtime", SqliteTime.Write(thumbnail.SourceLastWriteTimeUtc));
        command.Parameters.AddWithValue("$generatedAtUtc", SqliteTime.Write(thumbnail.GeneratedAtUtc));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<Thumbnail?> FindForItemAsync(
        long mediaItemId,
        ThumbnailVariant variant,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT media_item_id, variant, relative_path, format,
                   width_px, height_px, source_file_size_bytes, source_last_write_time_utc,
                   generated_at_utc
            FROM thumbnail WHERE media_item_id = $id AND variant = $variant;
            """;
        command.Parameters.AddWithValue("$id", mediaItemId);
        command.Parameters.AddWithValue("$variant", variant.ToString());
        using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return ReadThumbnail(reader);
    }

    public async Task<IReadOnlyDictionary<(long MediaItemId, ThumbnailVariant Variant), (long SizeBytes, DateTimeOffset LastWriteTimeUtc)>> GetFileStampsForLibraryAsync(
        long libraryId,
        CancellationToken cancellationToken = default)
    {
        var dict = new Dictionary<(long MediaItemId, ThumbnailVariant Variant), (long SizeBytes, DateTimeOffset LastWriteTimeUtc)>();
        await using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.media_item_id, t.variant, t.source_file_size_bytes, t.source_last_write_time_utc
            FROM thumbnail t
            INNER JOIN media_item i ON t.media_item_id = i.id
            WHERE i.library_id = $libraryId;
            """;
        command.Parameters.AddWithValue("$libraryId", libraryId);
        using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var itemId = reader.GetInt64(0);
            var variantStr = reader.GetString(1);
            if (Enum.TryParse<ThumbnailVariant>(variantStr, ignoreCase: false, out var variant))
            {
                var size = reader.GetInt64(2);
                var mtime = SqliteTime.Read(reader.GetString(3));
                dict[(itemId, variant)] = (size, mtime);
            }
        }

        return dict;
    }

    internal static Thumbnail ReadThumbnail(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        ParseVariant(reader.GetString(1)),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetInt32(4),
        reader.GetInt32(5),
        reader.GetInt64(6),
        SqliteTime.Read(reader.GetString(7)),
        SqliteTime.Read(reader.GetString(8)));

    private static ThumbnailVariant ParseVariant(string value) =>
        Enum.TryParse<ThumbnailVariant>(value, ignoreCase: false, out var variant)
            ? variant
            : throw new InvalidOperationException($"Unknown thumbnail variant '{value}'.");
}
