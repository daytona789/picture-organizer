using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Repository managing persisted OCR results in the catalog database.
/// Original files are read-only and never modified.
/// </summary>
public interface IOcrRepository
{
    /// <summary>Finds the stored OCR record for a media item, or null if not yet extracted.</summary>
    Task<OcrRecord?> FindByMediaItemIdAsync(long mediaItemId, CancellationToken cancellationToken = default);

    /// <summary>Stores or replaces the OCR extraction result for a media item.</summary>
    Task StoreAsync(
        long mediaItemId,
        string fullText,
        int lineCount,
        int wordCount,
        long sourceFileSizeBytes,
        DateTimeOffset sourceLastWriteTimeUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes the OCR record for a media item.</summary>
    Task DeleteAsync(long mediaItemId, CancellationToken cancellationToken = default);

    /// <summary>Returns media item IDs in the given library that do not have fresh OCR records matching the live file size and mtime.</summary>
    Task<IReadOnlyList<long>> GetStaleOrMissingMediaItemIdsAsync(long libraryId, CancellationToken cancellationToken = default);
}
