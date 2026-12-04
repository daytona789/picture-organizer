using System.IO;
using Microsoft.Extensions.Logging;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Media;
using PictureOrganizer.Core.Scanning;

namespace PictureOrganizer.Infrastructure.Scanning;

/// <summary>
/// Deterministic recursive scanner. Semantics (see docs/decisions/0007-scanner-semantics.md):
/// - User files are only ever read for metadata; never renamed, moved, written, or deleted.
/// - All regular files are indexed regardless of extension; format awareness arrives in M4.
/// - Reparse points (junctions, symlinks) are never followed.
/// - Files process in case-insensitive sorted path order; DateAddedUtc is the scan start time.
/// - Absence is only proven after a fully successful enumeration: any directory-access
///   warning skips reconciliation entirely ("one failed scan proves nothing").
/// - Cancellation propagates and records no generation row.
/// </summary>
public sealed partial class FileSystemLibraryScanner(
    IMediaItemRepository mediaItems,
    IScanGenerationRepository generations,
    ILogger<FileSystemLibraryScanner> logger) : ILibraryScanner
{
    /// <summary>Progress reporting interval; keeps UI updates off the per-file hot path.</summary>
    private const int ProgressInterval = 128;

    /// <summary>Catalog write batch: one transaction per chunk instead of one per file (ADR 0046).
    /// A crash between chunks loses at most one batch, and the next scan re-adds them
    /// idempotently via the unique (library, normalized path) constraint.</summary>
    private const int WriteBatchSize = 256;

    public async Task<ScanResult> ScanAsync(
        Library library,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(library);
        var startedAt = DateTimeOffset.UtcNow;

        var filePaths = new List<string>();
        var warnings = new List<FileScanWarning>();

        if (!Directory.Exists(library.RootPath))
        {
            var missingReason = $"The library folder does not exist on disk: '{library.RootPath}'.";
            warnings.Add(new FileScanWarning(library.NormalizedRootPath, FileScanWarningKind.DirectoryAccess, missingReason));
            LogRootUnreadable(logger, library.RootPath, new DirectoryNotFoundException(missingReason));
            return await RecordFailureAsync(library, startedAt, missingReason, warnings);
        }

        var enumerationFailedAtRoot = !TryEnumerateTree(library.RootPath, library.NormalizedRootPath, filePaths, warnings, cancellationToken);

        if (enumerationFailedAtRoot)
        {
            var rootWarning = warnings.FirstOrDefault(w => w.Kind == FileScanWarningKind.DirectoryAccess);
            var failureReason = rootWarning is not null
                ? $"The library root could not be enumerated: {rootWarning.Message}"
                : "The library root could not be enumerated.";
            return await RecordFailureAsync(library, startedAt, failureReason, warnings);
        }

        // Sorted order makes every run identical for identical trees.
        filePaths.Sort(StringComparer.OrdinalIgnoreCase);

        var existing = (await mediaItems.GetAllForLibraryAsync(library.Id, cancellationToken))
            .ToDictionary(item => item.NormalizedPath, StringComparer.OrdinalIgnoreCase);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        var updated = 0;
        var unchanged = 0;
        var pendingAdds = new List<MediaItem>(WriteBatchSize);
        var pendingObservations = new List<MediaObservation>(WriteBatchSize);

        for (var index = 0; index < filePaths.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fullPath = filePaths[index];
            var normalizedPath = CatalogPaths.Normalize(fullPath);
            seen.Add(normalizedPath);

            if (progress is not null && (index % ProgressInterval == 0 || index == filePaths.Count - 1))
            {
                var isKnown = existing.ContainsKey(normalizedPath);
                var label = isKnown
                    ? $"[Verifying] {Path.GetFileName(fullPath)} ({unchanged + 1:N0} verified)"
                    : $"[Indexing] {Path.GetFileName(fullPath)} ({added + 1:N0} new)";
                progress.Report(new ScanProgress(index + 1, filePaths.Count, label));
            }

            if (!TryStatFile(fullPath, normalizedPath, warnings, out var stat))
            {
                // Existence was proven by enumeration; leave any cataloged attributes untouched.
                continue;
            }

            if (!existing.TryGetValue(normalizedPath, out var item))
            {
                pendingAdds.Add(
                    new MediaItem(
                        Id: 0,
                        LibraryId: library.Id,
                        NormalizedPath: normalizedPath,
                        DisplayPath: fullPath,
                        DirectoryPath: CatalogPaths.Normalize(Path.GetDirectoryName(fullPath)!),
                        FileName: Path.GetFileName(fullPath),
                        Extension: Path.GetExtension(fullPath),
                        FileSizeBytes: stat.SizeBytes,
                        LastWriteTimeUtc: stat.LastWriteTimeUtc,
                        DateAddedUtc: startedAt,
                        Status: MediaItemStatus.Present));
                added++;
                if (pendingAdds.Count >= WriteBatchSize)
                {
                    await mediaItems.AddRangeAsync(pendingAdds, cancellationToken);
                    pendingAdds.Clear();
                }

                continue;
            }

            var attributesChanged =
                item.FileSizeBytes != stat.SizeBytes
                || item.LastWriteTimeUtc != stat.LastWriteTimeUtc;

            if (item.Status == MediaItemStatus.Present && !attributesChanged)
            {
                unchanged++;
                continue;
            }

            // Changed content info, or a previously missing file reappeared.
            pendingObservations.Add(new MediaObservation(
                item.Id,
                stat.SizeBytes,
                stat.LastWriteTimeUtc,
                MediaItemStatus.Present));
            updated++;
            if (pendingObservations.Count >= WriteBatchSize)
            {
                await mediaItems.RecordObservationsAsync(pendingObservations, cancellationToken);
                pendingObservations.Clear();
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (pendingAdds.Count > 0)
        {
            await mediaItems.AddRangeAsync(pendingAdds, cancellationToken);
        }

        if (pendingObservations.Count > 0)
        {
            await mediaItems.RecordObservationsAsync(pendingObservations, cancellationToken);
        }

        // Reconciliation: absence is only proven when no directory was inaccessible.
        var reconciliationSkipped = warnings.Any(w => w.Kind == FileScanWarningKind.DirectoryAccess);
        var markedMissing = 0;

        if (!reconciliationSkipped)
        {
            if (progress is not null && filePaths.Count > 0)
            {
                progress.Report(new ScanProgress(filePaths.Count, filePaths.Count, "Reconciling missing files…"));
            }

            List<MediaItem> presentButUnseen = [];
            foreach (var item in existing.Values)
            {
                if (item.Status == MediaItemStatus.Present && !seen.Contains(item.NormalizedPath))
                {
                    presentButUnseen.Add(item);
                }
            }

            if (presentButUnseen.Count > 0)
            {
                await mediaItems.SetStatusesAsync(
                    [.. presentButUnseen.Select(i => i.Id)],
                    MediaItemStatus.Missing,
                    cancellationToken);
                markedMissing += presentButUnseen.Count;
            }
        }
        else
        {
            LogReconciliationSkipped(logger, library.Name, warnings.Count);
        }

        if (progress is not null && filePaths.Count > 0)
        {
            progress.Report(new ScanProgress(filePaths.Count, filePaths.Count, "Finalizing scan…"));
        }

        var generation = await generations.AddAsync(
            new ScanGeneration(
                Id: 0,
                LibraryId: library.Id,
                StartedAtUtc: startedAt,
                FinishedAtUtc: DateTimeOffset.UtcNow,
                Outcome: ScanOutcome.Completed,
                FilesSeen: filePaths.Count,
                FilesAdded: added,
                FilesUpdated: updated,
                FilesUnchanged: unchanged,
                FilesMarkedMissing: markedMissing,
                WarningCount: warnings.Count),
            cancellationToken);

        return new ScanResult(generation, warnings, reconciliationSkipped, FailureReason: null);
    }

    internal bool TryEnumerateTree(
        string rootPath,
        string normalizedRootPath,
        List<string> filePaths,
        List<FileScanWarning> warnings,
        CancellationToken cancellationToken) =>
        TryEnumerateDirectory(rootPath, normalizedRootPath, isRoot: true, filePaths, warnings, cancellationToken);

    internal bool TryEnumerateDirectory(
        string directoryPath,
        string normalizedPath,
        bool isRoot,
        List<string> filePaths,
        List<FileScanWarning> warnings,
        CancellationToken cancellationToken)
    {
        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = new DirectoryInfo(directoryPath).EnumerateFileSystemInfos();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add(new FileScanWarning(normalizedPath, FileScanWarningKind.DirectoryAccess, ex.Message));

            if (isRoot)
            {
                LogRootUnreadable(logger, directoryPath, ex);
            }

            return !isRoot; // A failed subtree is survivable; a failed root aborts the scan.
        }

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue; // Never follow junctions/symlinks: prevents loops and leaving the library.
            }

            if (entry is DirectoryInfo subdirectory)
            {
                TryEnumerateDirectory(
                    subdirectory.FullName,
                    CatalogPaths.Normalize(subdirectory.FullName),
                    isRoot: false,
                    filePaths,
                    warnings,
                    cancellationToken);
            }
            else if (entry is FileInfo)
            {
                if (!ImageFormats.IsIgnoredSidecar(entry.Extension))
                {
                    filePaths.Add(entry.FullName);
                }
            }
        }

        return true;
    }

    private readonly record struct FileStat(long SizeBytes, DateTimeOffset LastWriteTimeUtc);

    private static bool TryStatFile(
        string fullPath,
        string normalizedPath,
        List<FileScanWarning> warnings,
        out FileStat stat)
    {
        try
        {
            var info = new FileInfo(fullPath);
            stat = new FileStat(info.Length, new DateTimeOffset(info.LastWriteTimeUtc));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add(new FileScanWarning(normalizedPath, FileScanWarningKind.FileMetadata, ex.Message));
            stat = default;
            return false;
        }
    }

    private async Task<ScanResult> RecordFailureAsync(
        Library library,
        DateTimeOffset startedAt,
        string reason,
        List<FileScanWarning> warnings)
    {
        var generation = await generations.AddAsync(
            new ScanGeneration(
                Id: 0,
                LibraryId: library.Id,
                StartedAtUtc: startedAt,
                FinishedAtUtc: DateTimeOffset.UtcNow,
                Outcome: ScanOutcome.Failed,
                FilesSeen: 0,
                FilesAdded: 0,
                FilesUpdated: 0,
                FilesUnchanged: 0,
                FilesMarkedMissing: 0,
                WarningCount: warnings.Count));
        return ScanResult.Failed(generation, reason);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning,
        Message = "Scan of library '{LibraryName}' skipped reconciliation because {WarningCount} directories were inaccessible.")]
    private static partial void LogReconciliationSkipped(ILogger logger, string libraryName, int warningCount);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error,
        Message = "Library root '{RootPath}' could not be enumerated.")]
    private static partial void LogRootUnreadable(ILogger logger, string rootPath, Exception exception);
}
