namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Exact duplicate detection over one library (ADR 0013): group Present processable
/// images whose bytes are identical. Three stages — size grouping in SQL, SHA-256 of
/// candidates (cached with size/mtime staleness stamps), hash grouping. Strictly
/// observational: originals are opened read-only and nothing is ever deleted.
/// </summary>
public interface IDuplicateScanner
{
    /// <summary>
    /// Runs detection for one library. Progress reports cumulative examined/total
    /// candidate files during hashing. Cancellation stops hashing promptly; groups
    /// already computed are not returned when cancelled.
    /// </summary>
    Task<DuplicateScanResult> ScanAsync(
        long libraryId,
        IProgress<DuplicateScanProgress>? progress,
        CancellationToken cancellationToken = default);
}

/// <summary>Cumulative hashing progress for one scan.</summary>
public sealed record DuplicateScanProgress(int FilesExamined, int FilesToExamine);

/// <summary>Result of one duplicate scan run.</summary>
public sealed record DuplicateScanResult(
    IReadOnlyList<DuplicateGroup> Groups,
    int FilesHashed,

    /// <summary>Files whose cached hash was reused because size+mtime still match.</summary>
    int FilesReused,

    /// <summary>Present candidate files that could not be read (e.g. deleted externally).</summary>
    int FilesSkipped);

/// <summary>One set of two or more files with identical content.</summary>
public sealed record DuplicateGroup(
    string Sha256Hex,
    long FileSizeBytes,
    IReadOnlyList<DuplicateItem> Items)
{
    /// <summary>Bytes recoverable if all but one member were removed by the user.</summary>
    public long WastedBytes => FileSizeBytes * (Items.Count - 1);
}

/// <summary>One file inside a duplicate group.</summary>
public sealed record DuplicateItem(
    long MediaItemId,
    string FileName,
    string DisplayPath,
    string DirectoryPath,

    /// <summary>Cache-relative Grid thumbnail path, forward slashes; null if absent/stale.</summary>
    string? GridThumbnailRelativePath,

    DateTimeOffset? DateTakenUtc,
    long FileSizeBytes,
    DateTimeOffset LastWriteTimeUtc);
