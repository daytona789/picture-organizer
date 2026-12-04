using PictureOrganizer.Core.Media;
using PictureOrganizer.Core.Scanning;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Reads descriptive metadata from an image file without modifying it.
/// Returns null when the file cannot be parsed as a known image format.
/// Dimensions are optional here; the thumbnail generator reports authoritative
/// post-orientation dimensions.
/// </summary>
public interface IMetadataReader
{
    Task<ImageFacts?> ReadAsync(string filePath, CancellationToken cancellationToken = default);
}
