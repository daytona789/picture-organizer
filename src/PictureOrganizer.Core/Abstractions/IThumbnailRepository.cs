using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>Persistence for generated thumbnail records (one per variant).</summary>
public interface IThumbnailRepository
{
    /// <summary>Inserts or overwrites the row for the given item + variant.</summary>
    Task UpsertAsync(Thumbnail thumbnail, CancellationToken cancellationToken = default);

    Task<Thumbnail?> FindForItemAsync(
        long mediaItemId,
        ThumbnailVariant variant,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns a dictionary of (media_item_id, variant) -> (source_file_size_bytes, source_last_write_time_utc)
    /// for all thumbnails belonging to the specified library in a single query.
    /// </summary>
    Task<IReadOnlyDictionary<(long MediaItemId, ThumbnailVariant Variant), (long SizeBytes, DateTimeOffset LastWriteTimeUtc)>> GetFileStampsForLibraryAsync(
        long libraryId,
        CancellationToken cancellationToken = default);
}
