using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Provides catalog maintenance, online backups, integrity checking, and metadata export (ADR 0026).
/// Original photographs are read-only and never modified.
/// </summary>
public interface ICatalogMaintenanceService
{
    /// <summary>Executes PRAGMA integrity_check on the catalog database.</summary>
    Task<IntegrityCheckResult> CheckIntegrityAsync(CancellationToken cancellationToken = default);

    /// <summary>Executes VACUUM and PRAGMA optimize, measuring reclaimed disk space.</summary>
    Task<VacuumResult> VacuumAndOptimizeAsync(CancellationToken cancellationToken = default);

    /// <summary>Creates a clean online backup using SQLite VACUUM INTO.</summary>
    Task<BackupResult> CreateBackupAsync(string? customDestinationPath = null, CancellationToken cancellationToken = default);

    /// <summary>Lists existing catalog backups discovered in the backups directory.</summary>
    Task<IReadOnlyList<BackupInfo>> GetBackupsAsync(CancellationToken cancellationToken = default);

    /// <summary>Exports catalog metadata to a formatted JSON document in the exports directory.</summary>
    Task<ExportResult> ExportMetadataAsync(string? customDestinationPath = null, CancellationToken cancellationToken = default);
}
