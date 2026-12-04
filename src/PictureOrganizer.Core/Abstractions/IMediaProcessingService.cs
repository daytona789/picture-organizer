using PictureOrganizer.Core.Media;
using PictureOrganizer.Core.Scanning;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Library-wide pass that extracts metadata and renders thumbnails for every cataloged
/// image whose recorded state is missing or stale. Read-only toward originals; all output
/// lands in the application's own cache directory.
/// </summary>
public interface IMediaProcessingService
{
    /// <summary>
    /// Processes one library. Reports progress as work completes. Throws
    /// OperationCanceledException when cancelled; returns a Failed result when the run
    /// could not proceed at all (e.g., cache directory unwritable).
    /// </summary>
    Task<MediaProcessingResult> ProcessLibraryAsync(
        long libraryId,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken = default,
        Func<CancellationToken, Task>? pauseWait = null);
}
