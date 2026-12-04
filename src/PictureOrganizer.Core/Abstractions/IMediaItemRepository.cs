using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>Persistence contract for cataloged files.</summary>
public interface IMediaItemRepository
{
    /// <summary>Inserts a media item and returns it with its assigned id.</summary>
    Task<MediaItem> AddAsync(MediaItem item, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts newly discovered media items in one transaction (chunked scan ingestion, ADR 0046).
    /// All-or-nothing per call; throws when any path already exists or its library is unknown.
    /// </summary>
    Task AddRangeAsync(IReadOnlyList<MediaItem> items, CancellationToken cancellationToken = default);

    Task<MediaItem?> FindByIdAsync(long id, CancellationToken cancellationToken = default);

    Task<MediaItem?> FindByNormalizedPathAsync(long libraryId, string normalizedPath, CancellationToken cancellationToken = default);

    Task<int> CountForLibraryAsync(long libraryId, CancellationToken cancellationToken = default);

    /// <summary>Marks an item missing after full successful enumeration proved absence (M2+ usage).</summary>
    Task SetStatusAsync(long id, MediaItemStatus status, CancellationToken cancellationToken = default);

    /// <summary>All rows for a library, including attributes, for scanner change detection.</summary>
    Task<IReadOnlyList<MediaItem>> GetAllForLibraryAsync(long libraryId, CancellationToken cancellationToken = default);

    /// <summary>Records fresh size/mtime after the file was observed on disk, setting its status.</summary>
    Task RecordObservationAsync(
        long id,
        long fileSizeBytes,
        DateTimeOffset lastWriteTimeUtc,
        MediaItemStatus status,
        CancellationToken cancellationToken = default);

    /// <summary>Records a batch of fresh on-disk observations in one transaction (ADR 0046).
    /// Throws when any referenced item no longer exists.</summary>
    Task RecordObservationsAsync(IReadOnlyList<MediaObservation> observations, CancellationToken cancellationToken = default);

    /// <summary>Marks a batch of items with a status in one transaction (ADR 0046), for
    /// missing-file reconciliation after fully successful enumeration. Throws when any
    /// referenced item no longer exists.</summary>
    Task SetStatusesAsync(IReadOnlyList<long> ids, MediaItemStatus status, CancellationToken cancellationToken = default);

    /// <summary>Sets the favorite flag. Throws when the item does not exist.</summary>
    Task SetFavoriteAsync(long id, bool isFavorite, CancellationToken cancellationToken = default);

    /// <summary>Batch sets the favorite flag for multiple media items atomically (ADR 0051).</summary>
    Task<BulkWriteResult> SetFavoritesAsync(IReadOnlyList<long> ids, bool isFavorite, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the 1–5 star rating, or null to clear it.
    /// Throws ArgumentOutOfRangeException outside that range; InvalidOperationException for unknown ids.
    /// </summary>
    Task SetRatingAsync(long id, int? rating, CancellationToken cancellationToken = default);

    /// <summary>Batch sets the 1-5 star rating (or null to clear) for multiple media items atomically (ADR 0051).</summary>
    Task<BulkWriteResult> SetRatingsAsync(IReadOnlyList<long> ids, int? rating, CancellationToken cancellationToken = default);
}
