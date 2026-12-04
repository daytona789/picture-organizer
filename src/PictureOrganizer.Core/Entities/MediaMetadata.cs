namespace PictureOrganizer.Core.Entities;

/// <summary>
/// Extracted descriptive metadata for one media item. Never modifies the original;
/// purely observational. Current only while the recorded source size/mtime match
/// the media_item row (ADR 0009).
/// </summary>
public sealed record MediaMetadata(
    long MediaItemId,
    long SourceFileSizeBytes,
    DateTimeOffset SourceLastWriteTimeUtc,
    string? CameraMake,
    string? CameraModel,
    DateTimeOffset? DateTakenUtc,
    int? WidthPx,
    int? HeightPx,
    int Orientation,
    double? GpsLatitude,
    double? GpsLongitude,
    double? DurationSeconds = null);
