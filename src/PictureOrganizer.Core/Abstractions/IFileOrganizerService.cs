namespace PictureOrganizer.Core.Abstractions;

/// <summary>Directory layout pattern for organizing exported photos.</summary>
public enum OrganizeFolderStructure
{
    /// <summary>e.g. 2024/2024-08/photo.jpg</summary>
    YearSlashYearMonth,

    /// <summary>e.g. 2024/08/photo.jpg</summary>
    YearSlashMonth,

    /// <summary>e.g. 2024/2024-08-15/photo.jpg</summary>
    YearMonthDay,

    /// <summary>e.g. 2024/photo.jpg</summary>
    YearOnly,

    /// <summary>All files placed directly into the root target folder.</summary>
    Flat,

    /// <summary>Subfolder named after the album or library (e.g. Summer Vacation/photo.jpg).</summary>
    AlbumOrSourceName,
}

/// <summary>File naming convention for organized photos.</summary>
public enum OrganizeFileNameFormat
{
    /// <summary>Keep original file name (e.g. IMG_1234.jpg).</summary>
    Original,

    /// <summary>Prefix with capture date (e.g. 2024-08-15_IMG_1234.jpg).</summary>
    DatePrefixed,

    /// <summary>Prefix with capture date and time (e.g. 20240815_143000_IMG_1234.jpg).</summary>
    DateTimePrefixed,
}

/// <summary>Parameters defining a non-destructive organize/export run.</summary>
public sealed record OrganizeRequest(
    string DestinationRoot,
    OrganizeFolderStructure Structure = OrganizeFolderStructure.YearSlashYearMonth,
    OrganizeFileNameFormat Naming = OrganizeFileNameFormat.Original,
    long? LibraryId = null,
    long? AlbumId = null,
    string? CustomFolderName = null);

/// <summary>Dry-run projection for a single photo.</summary>
public sealed record OrganizePlanItem(
    long MediaItemId,
    string SourcePath,
    string DestinationPath,
    long FileSizeBytes,
    DateTimeOffset DateTaken,
    bool DestinationExists,
    bool IsIdentical,
    string FinalFileName);

/// <summary>Dry-run summary of an organization plan before executing.</summary>
public sealed record OrganizePlan(
    string DestinationRoot,
    int TotalFiles,
    long TotalBytes,
    int ExistingFiles,
    int IdenticalFiles,
    int Conflicts,
    IReadOnlyList<OrganizePlanItem> SampleItems);

/// <summary>Live progress reporting during file organization.</summary>
public sealed record OrganizeProgress(
    int FilesProcessed,
    int FilesTotal,
    int FilesCopied,
    int FilesSkipped,
    int ConflictsResolved,
    long BytesCopied,
    long BytesTotal,
    string CurrentFile);

/// <summary>Final outcome of a file organization run.</summary>
public sealed record OrganizeResult(
    bool Succeeded,
    int FilesCopied,
    int FilesSkipped,
    int ConflictsResolved,
    long BytesCopied,
    string? Error)
{
    public static OrganizeResult Success(int copied, int skipped, int conflicts, long bytes) =>
        new(true, copied, skipped, conflicts, bytes, null);

    public static OrganizeResult Failed(string error) =>
        new(false, 0, 0, 0, 0, error);
}

/// <summary>
/// Safely copies cataloged photos into structured date folders on disk (ADR 0031).
/// Original photographs are strictly read-only and never modified, renamed, moved, or deleted.
/// </summary>
public interface IFileOrganizerService
{
    /// <summary>
    /// Computes a dry-run plan showing where files will be copied and any conflicts detected,
    /// without modifying any files or directories on disk.
    /// </summary>
    Task<OrganizePlan> CreatePlanAsync(
        OrganizeRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes the safe, non-destructive copy operation according to the request.
    /// Source files are strictly read-only.
    /// </summary>
    Task<OrganizeResult> ExecuteAsync(
        OrganizeRequest request,
        IProgress<OrganizeProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
