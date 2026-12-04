namespace PictureOrganizer.Core.Entities;

/// <summary>Audit record of one scanner run. Cancelled runs are intentionally not recorded.</summary>
public sealed record ScanGeneration(
    long Id,
    long LibraryId,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    ScanOutcome Outcome,
    int FilesSeen,
    int FilesAdded,
    int FilesUpdated,
    int FilesUnchanged,
    int FilesMarkedMissing,
    int WarningCount);

/// <summary>Terminal state of a scan run.</summary>
public enum ScanOutcome
{
    Completed,

    /// <summary>The root could not be enumerated; the catalog was left untouched.</summary>
    Failed,
}
