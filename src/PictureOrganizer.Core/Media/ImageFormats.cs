namespace PictureOrganizer.Core.Media;

/// <summary>
/// Metadata facts observed in one media file. Every field is optional: readers return
/// only what the format actually carries. Orientation follows EXIF values 1-8.
/// </summary>
public sealed record ImageFacts(
    string? CameraMake,
    string? CameraModel,
    DateTimeOffset? DateTakenUtc,
    int Orientation,
    double? GpsLatitude,
    double? GpsLongitude,
    double? DurationSeconds = null)
{
    /// <summary>Facts with nothing observed (orientation defaults to upright).</summary>
    public static readonly ImageFacts Empty = new(null, null, null, 1, null, null, null);
}

/// <summary>
/// Outcome of rendering one thumbnail derivative. Dimensions describe the derivative;
/// source dimensions are the display-oriented size of the original image or video frame.
/// </summary>
public sealed record GeneratedThumbnail(
    int WidthPx,
    int HeightPx,
    int SourceWidthPx,
    int SourceHeightPx);

/// <summary>
/// Media file types the processing pipeline decodes (photos and video clips). Everything else
/// stays catalog-only until a milestone explicitly extends this set.
/// </summary>
public static class ImageFormats
{
    public static readonly IReadOnlySet<string> ImageExtensions =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg",
            ".jpeg",
            ".png",
            ".webp",
            ".heic",
            ".heif",
            ".avif",
        };

    public static readonly IReadOnlySet<string> VideoExtensions =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4",
            ".mov",
            ".m4v",
            ".avi",
            ".mkv",
            ".wmv",
            ".webm",
            ".3gp",
        };

    public static readonly IReadOnlySet<string> ProcessableExtensions =
        new HashSet<string>(ImageExtensions.Concat(VideoExtensions), StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlySet<string> IgnoredSidecarExtensions =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".json",
            ".html",
            ".htm",
            ".info",
        };

    public static bool IsProcessable(string extension) =>
        ProcessableExtensions.Contains(extension);

    public static bool IsVideo(string extension) =>
        VideoExtensions.Contains(extension);

    public static bool IsImage(string extension) =>
        ImageExtensions.Contains(extension);

    public static bool IsIgnoredSidecar(string extension) =>
        IgnoredSidecarExtensions.Contains(extension);
}

/// <summary>Alias for ImageFormats that reflects both photo and video support.</summary>
public static class MediaFormats
{
    public static IReadOnlySet<string> ProcessableExtensions => ImageFormats.ProcessableExtensions;
    public static IReadOnlySet<string> ImageExtensions => ImageFormats.ImageExtensions;
    public static IReadOnlySet<string> VideoExtensions => ImageFormats.VideoExtensions;
    public static bool IsProcessable(string extension) => ImageFormats.IsProcessable(extension);
    public static bool IsVideo(string extension) => ImageFormats.IsVideo(extension);
    public static bool IsImage(string extension) => ImageFormats.IsImage(extension);
}

/// <summary>Result of one library-wide metadata + thumbnail processing run.</summary>
public sealed record MediaProcessingResult(
    bool Succeeded,
    int ProcessedCount,
    int UpToDateCount,
    int WarningCount,
    string? FailureReason)
{
    public static MediaProcessingResult Failed(string reason) =>
        new(Succeeded: false, 0, 0, 0, reason);
}
