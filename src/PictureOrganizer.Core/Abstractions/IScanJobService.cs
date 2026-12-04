using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Scanning;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Persistent, single-process scan queue. Jobs survive restarts: queued jobs resume,
/// jobs left running by a dead process are marked failed at startup (ADR 0008).
/// </summary>
public interface IScanJobService : IAsyncDisposable
{
    /// <summary>Enqueues one full scan of the library and returns it in Queued state.</summary>
    Task<BackgroundJob> EnqueueScanAsync(long libraryId);

    /// <summary>Enqueues metadata extraction + thumbnail generation for the library.</summary>
    Task<BackgroundJob> EnqueueThumbnailGenerationAsync(long libraryId);

    /// <summary>Enqueues OCR text extraction and indexing for the library.</summary>
    Task<BackgroundJob> EnqueueOcrAsync(long libraryId);

    /// <summary>Enqueues batch AI vision tagging for un-analyzed photos in the library.</summary>
    Task<BackgroundJob> EnqueueVisionTaggingAsync(long libraryId);

    /// <summary>Cancels a queued job outright or requests cancellation of a running job.</summary>
    Task CancelAsync(long jobId);

    /// <summary>Temporarily pauses execution of the currently running job to relieve processor load.</summary>
    Task PauseAsync(long jobId);

    /// <summary>Resumes execution of a paused job.</summary>
    Task ResumeAsync(long jobId);

    /// <summary>Returns true if the specified job is currently paused in memory.</summary>
    bool IsJobPaused(long jobId);

    /// <summary>Re-queues and begins execution of a previously failed or cancelled job.</summary>
    Task<BackgroundJob> RetryAsync(long jobId, CancellationToken cancellationToken = default);

    /// <summary>Re-queues all jobs that were interrupted by application shutdown.</summary>
    Task<IReadOnlyList<BackgroundJob>> ResumeInterruptedJobsAsync(CancellationToken cancellationToken = default);

    /// <summary>Begins processing. Safe to call once per process; recovers stale state first.</summary>
    Task StartAsync();

    /// <summary>Stops accepting work and cancels any running job. Queued jobs stay queued.</summary>
    Task StopAsync();

    /// <summary>Fired on every persisted status change of any job.</summary>
    event EventHandler<BackgroundJob>? JobUpdated;

    /// <summary>Fired periodically while a scan runs (throttled, not per file).</summary>
    event EventHandler<ScanProgress>? ScanProgressChanged;

    /// <summary>Fired when a job's paused state changes (paused or resumed).</summary>
    event EventHandler<long>? JobPausedStateChanged;
}
