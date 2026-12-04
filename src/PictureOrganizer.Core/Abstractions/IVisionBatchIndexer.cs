namespace PictureOrganizer.Core.Abstractions;

/// <summary>Live progress reporting during batch AI vision indexing.</summary>
public sealed record VisionBatchProgress(
    int FilesProcessed,
    int FilesToProcess,
    int SuggestionsCreated);

/// <summary>Outcome of an AI vision batch indexing run.</summary>
public sealed record VisionBatchResult(
    int FilesIndexed,
    int FilesReused,
    int SuggestionsCreated,
    string? ModelUnavailableReason)
{
    public bool ModelAvailable => ModelUnavailableReason is null;
}

/// <summary>
/// Incrementally runs local vision AI tagging across cataloged photos (ADR 0030).
/// Only Present processable images are analyzed. Already-analyzed images with suggestions are reused.
/// Fails soft when LM Studio is stopped, unavailable, or model is unselected.
/// </summary>
public interface IVisionBatchIndexer
{
    /// <summary>
    /// Analyzes un-analyzed photos in the specified library using the local vision AI assistant.
    /// Suggestions are saved as Pending (never auto-approved). Safe to call repeatedly.
    /// </summary>
    Task<VisionBatchResult> ProcessLibraryAsync(
        long libraryId,
        IProgress<VisionBatchProgress>? progress = null,
        CancellationToken cancellationToken = default,
        Func<CancellationToken, Task>? pauseWait = null);

    /// <summary>
    /// Runs batch AI vision tagging across all registered libraries.
    /// </summary>
    Task<VisionBatchResult> ProcessAllAsync(
        IProgress<VisionBatchProgress>? progress = null,
        CancellationToken cancellationToken = default,
        Func<CancellationToken, Task>? pauseWait = null);
}
