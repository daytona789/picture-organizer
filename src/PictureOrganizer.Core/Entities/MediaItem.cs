namespace PictureOrganizer.Core.Entities;

/// <summary>Catalog state of a single file. "Missing" is observational, never a deletion.</summary>
public enum MediaItemStatus
{
    Present,
    Missing,
}

/// <summary>
/// One cataloged photograph on disk. Identity is (library, normalized path).
/// Size/mtime are change-detection hints from the last scan, not proof of content.
/// </summary>
public sealed record MediaItem(
    long Id,
    long LibraryId,
    string NormalizedPath,
    string DisplayPath,
    string DirectoryPath,
    string FileName,
    string Extension,
    long FileSizeBytes,
    DateTimeOffset LastWriteTimeUtc,
    DateTimeOffset DateAddedUtc,
    MediaItemStatus Status,
    bool IsFavorite = false,
    int? Rating = null);
