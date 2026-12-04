namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Visual-similarity detection over one library (ADR 0014): group Present processable
/// images that look alike (resized/re-encoded copies of the same picture). Uses a
/// versioned 64-bit dHash cached with size/mtime staleness stamps; clusters are
/// union-find connected components within a Hamming-distance threshold. Strictly
/// observational — originals are opened read-only, nothing is ever deleted.
/// </summary>
public interface ISimilarityScanner
{
    /// <summary>
    /// Runs similarity detection for one library at the requested threshold. Progress
    /// reports cumulative examined/total candidate files while hashing. Cancellation
    /// stops hashing promptly; no groups are returned when cancelled.
    /// </summary>
    Task<SimilarityScanResult> ScanAsync(
        long libraryId,
        SimilarityThreshold threshold,
        IProgress<SimilarityScanProgress>? progress,
        CancellationToken cancellationToken = default);
}

/// <summary>How strict "looks alike" is, as a maximum Hamming distance out of 64 bits.</summary>
public enum SimilarityThreshold
{
    /// <summary>Near-identical pixels only (distance ≤ 4) — resaves at equal size.</summary>
    Tight = 4,

    /// <summary>Resized/re-encoded copies of one picture (distance ≤ 8).</summary>
    Balanced = 8,

    /// <summary>Crops and heavier edits still cluster (distance ≤ 12); more false positives.</summary>
    Loose = 12,
}

/// <summary>Cumulative hashing progress for one scan.</summary>
public sealed record SimilarityScanProgress(int FilesExamined, int FilesToExamine);

/// <summary>Result of one similarity scan run.</summary>
public sealed record SimilarityScanResult(
    IReadOnlyList<SimilarityGroup> Groups,
    int FilesHashed,

    /// <summary>Files whose cached hash was reused because version+size+mtime still match.</summary>
    int FilesReused,

    /// <summary>Present candidate files that could not be decoded or read.</summary>
    int FilesSkipped);

/// <summary>
/// One cluster of visually similar pictures. Unlike duplicate groups there is no exact
/// identity; members are ordered best-first by pixel count (the largest version is
/// usually the keeper).
/// </summary>
public sealed record SimilarityGroup(IReadOnlyList<SimilarityItem> Items)
{
    /// <summary>Sum of member file sizes.</summary>
    public long TotalBytes => Items.Sum(item => item.FileSizeBytes);

    /// <summary>Bytes that could go if the user kept only the largest member.</summary>
    public long RedundantBytes => TotalBytes - (Items.Count == 0 ? 0 : Items.Max(item => item.FileSizeBytes));
}

/// <summary>One picture inside a similarity group.</summary>
public sealed record SimilarityItem(
    long MediaItemId,
    string FileName,
    string DisplayPath,
    string DirectoryPath,

    /// <summary>Cache-relative Grid thumbnail path, forward slashes; null if absent/stale.</summary>
    string? GridThumbnailRelativePath,

    DateTimeOffset? DateTakenUtc,
    long FileSizeBytes,
    DateTimeOffset LastWriteTimeUtc,

    /// <summary>Display-oriented source width in pixels; null when metadata is absent.</summary>
    int? WidthPx,

    /// <summary>Display-oriented source height in pixels; null when metadata is absent.</summary>
    int? HeightPx)
{
    /// <summary>Total pixels, or null when unknown; orders members best-first.</summary>
    public long? PixelCount => WidthPx is null || HeightPx is null ? null : (long)WidthPx * HeightPx;
}
