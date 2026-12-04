namespace PictureOrganizer.Core.Entities;

/// <summary>Result of PRAGMA integrity_check on the catalog database.</summary>
public sealed record IntegrityCheckResult(
    bool IsHealthy,
    IReadOnlyList<string> Messages);

/// <summary>Outcome of VACUUM and PRAGMA optimize on the catalog database.</summary>
public sealed record VacuumResult(
    long BytesBefore,
    long BytesAfter,
    long BytesReclaimed,
    long DurationMs);

/// <summary>Information about an existing catalog backup file.</summary>
public sealed record BackupInfo(
    string FilePath,
    string FileName,
    long FileSizeBytes,
    DateTimeOffset CreatedAtUtc);

/// <summary>Outcome of a backup operation.</summary>
public sealed record BackupResult(
    bool Succeeded,
    BackupInfo? Backup,
    string? Error);

/// <summary>Outcome of a metadata export operation.</summary>
public sealed record ExportResult(
    bool Succeeded,
    string? FilePath,
    int ItemCount,
    string? Error);

/// <summary>Exported catalog metadata document for portability.</summary>
public sealed record CatalogExportData(
    DateTimeOffset ExportedAtUtc,
    string AppVersion,
    IReadOnlyList<ExportLibraryItem> Libraries,
    IReadOnlyList<ExportMediaItem> Items);

public sealed record ExportLibraryItem(
    long Id,
    string Name,
    string RootPath);

public sealed record ExportMediaItem(
    long Id,
    long LibraryId,
    string RelativePath,
    string FileName,
    long FileSizeBytes,
    DateTimeOffset LastWriteTimeUtc,
    bool IsFavorite,
    int? Rating,
    string? CameraMake,
    string? CameraModel,
    DateTimeOffset? DateTakenUtc,
    int? WidthPx,
    int? HeightPx,
    double? GpsLatitude,
    double? GpsLongitude,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Albums,
    string? OcrText);
