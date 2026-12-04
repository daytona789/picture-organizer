namespace PictureOrganizer.Core.Entities;

/// <summary>A recognized or user-named person entity.</summary>
public sealed record Person(
    long Id,
    string Name,
    DateTimeOffset CreatedAtUtc);

/// <summary>Summary projection for listing people on the People page.</summary>
public sealed record PersonSummary(
    long Id,
    string Name,
    int FaceCount,
    int PhotoCount,
    long? CoverMediaItemId,
    string? CoverThumbnailRelativePath);

/// <summary>A persisted face detection associated with a media item.</summary>
public sealed record PersistedFace(
    long Id,
    long MediaItemId,
    int X,
    int Y,
    int Width,
    int Height,
    float DetectionScore,
    long SourceFileSizeBytes,
    DateTimeOffset SourceLastWriteTimeUtc,
    DateTimeOffset DetectedAtUtc,
    long? PersonId,
    string? PersonName);
