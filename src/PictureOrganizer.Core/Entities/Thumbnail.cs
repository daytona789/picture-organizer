namespace PictureOrganizer.Core.Entities;

/// <summary>Display sizes for generated thumbnails. Values are the long-edge pixel budget.</summary>
public enum ThumbnailVariant
{
    /// <summary>Gallery grid cells (256 px long edge).</summary>
    Grid = 256,

    /// <summary>Details view / large preview (768 px long edge).</summary>
    Preview = 768,
}

/// <summary>
/// One regenerable cache artifact derived from an original. Lives under the thumbnail
/// cache directory; deleting it loses nothing but a re-render. Current only while the
/// recorded source size/mtime match the media_item row (ADR 0009).
/// </summary>
public sealed record Thumbnail(
    long MediaItemId,
    ThumbnailVariant Variant,
    string RelativePath,
    string Format,
    int WidthPx,
    int HeightPx,
    long SourceFileSizeBytes,
    DateTimeOffset SourceLastWriteTimeUtc,
    DateTimeOffset GeneratedAtUtc);
