namespace PictureOrganizer.Core.Entities;

/// <summary>
/// A persisted OCR extraction result for a media item.
/// </summary>
public sealed record OcrRecord(
    long MediaItemId,
    string FullText,
    int LineCount,
    int WordCount,
    long SourceFileSizeBytes,
    DateTimeOffset SourceLastWriteTimeUtc,
    DateTimeOffset ExtractedAtUtc);
