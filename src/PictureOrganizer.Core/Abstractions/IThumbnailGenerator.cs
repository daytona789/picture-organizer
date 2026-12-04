using PictureOrganizer.Core.Media;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Renders one bounded-size derivative of an image into the thumbnail cache.
/// Implementations must auto-orient (bake EXIF rotation), strip metadata, and
/// never touch the source beyond reading it. Returns null when the source cannot
/// be decoded; throws only on infrastructure failures (destination unwritable).
/// </summary>
public interface IThumbnailGenerator
{
    Task<GeneratedThumbnail?> GenerateAsync(
        string sourcePath,
        string destinationPath,
        int maxEdgePixels,
        CancellationToken cancellationToken = default);

    Task<GeneratedThumbnail?> GenerateCropAsync(
        string sourcePath,
        string destinationPath,
        int x,
        int y,
        int width,
        int height,
        int maxEdgePixels,
        CancellationToken cancellationToken = default);
}
