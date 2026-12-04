using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Detects temporal clusters of photos representing distinct trips, outings, or events.
/// </summary>
public interface IEventClusterer
{
    /// <summary>
    /// Groups media items chronologically based on gaps between consecutive photos.
    /// </summary>
    /// <param name="items">Media items to cluster.</param>
    /// <param name="thumbnailRelativePaths">Optional mapping of media item ID to thumbnail relative path.</param>
    /// <param name="maxGapBetweenPhotos">Maximum time allowed between consecutive photos to remain in the same cluster. Defaults to 24 hours.</param>
    /// <param name="minPhotosPerEvent">Minimum photo count required to form a suggested event. Defaults to 5.</param>
    IReadOnlyList<EventCluster> Cluster(
        IReadOnlyList<MediaItem> items,
        IReadOnlyDictionary<long, string?>? thumbnailRelativePaths = null,
        TimeSpan? maxGapBetweenPhotos = null,
        int minPhotosPerEvent = 5);

    /// <summary>
    /// Groups enriched items using temporal density, EXIF capture dates, GPS proximity, and semantic facts.
    /// </summary>
    IReadOnlyList<EventCluster> ClusterEnriched(
        IReadOnlyList<AlbumClusteringItem> items,
        TimeSpan? maxGapBetweenPhotos = null,
        int minPhotosPerEvent = 5);
}

/// <summary>
/// Enriched media item facts used for multi-dimensional event, trip, and topic clustering.
/// </summary>
public sealed record AlbumClusteringItem(
    MediaItem Item,
    DateTimeOffset? DateTakenUtc = null,
    double? GpsLatitude = null,
    double? GpsLongitude = null,
    IReadOnlyList<string>? VisionTags = null,
    IReadOnlyList<string>? PeopleNames = null,
    string? FolderName = null,
    string? ThumbnailRelativePath = null)
{
    /// <summary>The best timestamp available: EXIF DateTakenUtc first, then file modification time.</summary>
    public DateTimeOffset EffectiveTimestampUtc => DateTakenUtc ?? Item.LastWriteTimeUtc;
}
