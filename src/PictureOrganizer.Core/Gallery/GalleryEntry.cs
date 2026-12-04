namespace PictureOrganizer.Core.Gallery;

/// <summary>
/// One gallery projection row: a Present image item enriched with its extracted facts
/// and Grid-thumbnail cache path (null when thumbnails were never built or are stale).
/// Purely observational — originals stay untouched.
/// </summary>
public sealed record GalleryEntry(
    long MediaItemId,
    long LibraryId,
    string FileName,
    string DisplayPath,
    string DirectoryPath,
    string Extension,
    DateTimeOffset? DateTakenUtc,

    /// <summary>Null when no current metadata row exists for this item.</summary>
    int? WidthPx,

    /// <summary>Null when no current metadata row exists for this item.</summary>
    int? HeightPx,

    /// <summary>Raw EXIF orientation, 1–8; defaults to 1 without metadata.</summary>
    int Orientation,

    string? CameraMake,
    string? CameraModel,

    /// <summary>Cache-relative path of the Grid variant, forward slashes; null if absent/stale.</summary>
    string? GridThumbnailRelativePath)
{
    /// <summary>Cache-relative path of the Preview variant, or null if absent/stale.</summary>
    public string? PreviewThumbnailRelativePath { get; init; }

    /// <summary>Decimal GPS latitude, or null.</summary>
    public double? GpsLatitude { get; init; }

    /// <summary>Decimal GPS longitude, or null.</summary>
    public double? GpsLongitude { get; init; }

    /// <summary>User favorite flag.</summary>
    public bool IsFavorite { get; init; }

    /// <summary>1–5 star rating, or null when unrated.</summary>
    public int? Rating { get; init; }

    /// <summary>Duration in seconds for video items, or null for photos / unextracted.</summary>
    public double? DurationSeconds { get; init; }

    /// <summary>True if this media item is a video clip based on its file extension.</summary>
    public bool IsVideo => PictureOrganizer.Core.Media.MediaFormats.IsVideo(Extension);

    /// <summary>Human-readable duration (e.g. 01:23 or 1:02:15), or null.</summary>
    public string? DurationFormatted
    {
        get
        {
            if (!DurationSeconds.HasValue)
            {
                return null;
            }

            var ts = TimeSpan.FromSeconds(Math.Max(0, DurationSeconds.Value));
            return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
        }
    }
}

/// <summary>Result of one paged gallery query. Deterministic ordering makes pages stable.</summary>
public sealed record GalleryPageResult(
    IReadOnlyList<GalleryEntry> Entries,
    int TotalCount,
    bool HasMore);

/// <summary>Request for one page of the gallery projection.</summary>
public sealed record GalleryPageRequest(int Offset, int Limit);
