namespace PictureOrganizer.Core.Entities;

/// <summary>
/// Result of re-checking one recorded copy against the file system (ADR 0053).
/// This is observation only: nothing is copied, moved, or deleted, and a size match is never
/// reported as proof that the bytes are identical (ADR 0047).
/// </summary>
public enum JournalVerificationStatus
{
    /// <summary>The destination exists and its length equals the size recorded at copy time.</summary>
    SizeMatches,

    /// <summary>The destination exists but its length differs from the recorded size.</summary>
    SizeDiffers,

    /// <summary>Nothing exists at the recorded destination path.</summary>
    Missing,

    /// <summary>The path could not be inspected (locked, denied, or malformed); absence is not claimed.</summary>
    Unreadable,

    /// <summary>The row recorded no destination because the copy never completed.</summary>
    NotCopied,
}

/// <summary>One row of a verification sweep: what the journal claimed, and what is there now.</summary>
public sealed record JournalVerificationRow(
    long OperationId,
    JournalVerificationStatus Status,
    string? DestinationPath,
    long? CurrentSizeBytes);

/// <summary>
/// Aggregate outcome of a bounded verification sweep over the newest journal rows.
/// Counts always reconcile with <see cref="Checked"/>.
/// </summary>
public sealed record JournalVerificationResult(
    int Checked,
    int SizeMatches,
    int SizeDiffers,
    int Missing,
    int Unreadable,
    int NotCopied,
    IReadOnlyList<JournalVerificationRow> Rows)
{
    public static JournalVerificationResult Empty { get; } =
        new(0, 0, 0, 0, 0, 0, []);
}
