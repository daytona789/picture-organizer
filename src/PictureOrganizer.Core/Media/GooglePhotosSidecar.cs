namespace PictureOrganizer.Core.Media;

/// <summary>
/// Sidecar metadata extracted from a Google Photos Takeout supplemental metadata JSON file.
/// </summary>
public sealed record GooglePhotosMediaMetadata(
    string? Title,
    string? Description,
    DateTimeOffset? PhotoTakenTimeUtc,
    double? GpsLatitude,
    double? GpsLongitude,
    double? GpsAltitude,
    bool IsFavorite,
    IReadOnlyList<string> People);

/// <summary>
/// Album metadata extracted from a Google Photos Takeout metadata.json file located inside an album directory.
/// </summary>
public sealed record GooglePhotosAlbumMetadata(
    string Title,
    string? Description,
    DateTimeOffset? DateUtc);
