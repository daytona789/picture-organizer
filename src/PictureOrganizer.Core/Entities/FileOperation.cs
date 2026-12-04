namespace PictureOrganizer.Core.Entities;

/// <summary>
/// One append-only journal entry for a copy attempt made by the organizer (ADR 0049).
/// Entries describe only what this application wrote to a destination; the source photograph
/// is never modified, moved, or deleted, so no entry can imply an original was altered.
/// </summary>
public sealed record FileOperation(
    long Id,
    DateTimeOffset OccurredAtUtc,
    FileOperationOutcome Outcome,
    string SourcePath,
    string? DestinationPath,
    long FileSizeBytes,
    long? MediaItemId,
    string? Error);

/// <summary>Result of a single journaled copy attempt.</summary>
public enum FileOperationOutcome
{
    /// <summary>Copied to a free destination path.</summary>
    Copied,

    /// <summary>Copied under a suffixed name because a different file already occupied the path.</summary>
    ConflictCopied,

    /// <summary>The copy attempt threw and the run stopped; the original was not touched.</summary>
    Failed,
}

/// <summary>
/// One newest-first page of journal rows plus the total for the same filter (ADR 0055).
/// The count belongs to the filter, not to the page, so paging controls can tell how much
/// remains without a second round trip.
/// </summary>
public sealed record FileOperationPage(
    IReadOnlyList<FileOperation> Items,
    int TotalCount)
{
    public static FileOperationPage Empty { get; } = new([], 0);
}
