using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>Persistence contract for the recoverable work queue.</summary>
public interface IBackgroundJobRepository
{
    Task<BackgroundJob> AddAsync(BackgroundJob job, CancellationToken cancellationToken = default);

    Task<BackgroundJob?> FindByIdAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Newest first.</summary>
    Task<IReadOnlyList<BackgroundJob>> GetRecentAsync(int limit = 100, CancellationToken cancellationToken = default);

    /// <summary>All jobs currently in the given status.</summary>
    Task<IReadOnlyList<BackgroundJob>> GetByStatusAsync(BackgroundJobStatus status, CancellationToken cancellationToken = default);

    Task MarkStartedAsync(long id, DateTimeOffset startedAtUtc, CancellationToken cancellationToken = default);

    /// <summary>Persists live progress for a running job.</summary>
    Task SetProgressAsync(long id, int filesProcessed, int filesTotal, CancellationToken cancellationToken = default);

    /// <summary>Moves a job to a terminal status (Completed / Failed / Cancelled).</summary>
    Task MarkFinishedAsync(
        long id,
        BackgroundJobStatus terminalStatus,
        DateTimeOffset finishedAtUtc,
        long? scanGenerationId = null,
        string? lastError = null,
        CancellationToken cancellationToken = default);

    /// <summary>Re-queues a failed or cancelled job, clearing errors and timestamps while preserving progress checkpoints.</summary>
    Task RequeueAsync(long id, CancellationToken cancellationToken = default);
}
