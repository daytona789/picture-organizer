namespace PictureOrganizer.Core.Entities;

/// <summary>A unit of recoverable work persisted before it runs.</summary>
public sealed record BackgroundJob(
    long Id,
    long? LibraryId,
    BackgroundJobKind Kind,
    BackgroundJobStatus Status,
    DateTimeOffset QueuedAtUtc,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    int FilesProcessed,
    int FilesTotal,
    long? ScanGenerationId,
    string? LastError);

/// <summary>What kind of work the job performs.</summary>
public enum BackgroundJobKind
{
    /// <summary>Full deterministic scan of one library.</summary>
    Scan,

    /// <summary>Metadata extraction + thumbnail generation for one library's images.</summary>
    Thumbnails,

    /// <summary>Optical character recognition and full-text search indexing for one library's images.</summary>
    Ocr,

    /// <summary>Batch background AI vision analysis and tag/caption suggestion for one library's images.</summary>
    Vision,
}

/// <summary>Lifecycle state. Running jobs that outlive their process become Failed at recovery.</summary>
public enum BackgroundJobStatus
{
    Queued,
    Running,
    Completed,
    Failed,
    Cancelled,
}
