using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Scanning;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>Scans one library folder and reconciles the catalog. Read-only on user files.</summary>
public interface ILibraryScanner
{
    /// <summary>
    /// Runs a full deterministic scan of the library root.
    /// Throws OperationCanceledException when cancelled; cancelled runs record no generation.
    /// </summary>
    Task<ScanResult> ScanAsync(
        Library library,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken);
}
