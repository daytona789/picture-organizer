namespace PictureOrganizer.Core.Abstractions;

/// <summary>Live progress reporting during OCR indexing.</summary>
public sealed record OcrIndexProgress(
    int FilesProcessed,
    int FilesToProcess,
    int TextsExtracted);

/// <summary>Outcome of an OCR indexing run.</summary>
public sealed record OcrIndexResult(
    int FilesIndexed,
    int FilesReused,
    int TextsExtracted,
    string? ModelUnavailableReason)
{
    public bool ModelAvailable => ModelUnavailableReason is null;
}

/// <summary>
/// Incrementally runs optical character recognition across cataloged photos (ADR 0024).
/// Only Present processable media items are indexed. Fail-soft when model pack is missing.
/// </summary>
public interface IOcrIndexer
{
    /// <summary>
    /// Extracts text and updates the OCR full-text search index for the given library.
    /// Safe to call repeatedly: already-indexed photos with matching size/mtime are reused.
    /// </summary>
    Task<OcrIndexResult> IndexLibraryAsync(
        long libraryId,
        IProgress<OcrIndexProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs OCR indexing across all registered libraries.
    /// </summary>
    Task<OcrIndexResult> IndexAllAsync(
        IProgress<OcrIndexProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
