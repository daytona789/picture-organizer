using PictureOrganizer.Core.Media;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Locates and reads Google Photos Takeout sidecar and album metadata files without modifying source files.
/// </summary>
public interface IGooglePhotosSidecarReader
{
    /// <summary>
    /// Attempts to locate the companion sidecar JSON file for the specified media file.
    /// Handles .supplemental-metadata.json, .json, Takeout name truncations, and duplicate numbered suffixes.
    /// </summary>
    string? TryFindSidecarPath(string mediaFilePath);

    /// <summary>
    /// Reads and parses a Google Photos supplemental metadata JSON file.
    /// Returns null if the file cannot be read or is invalid.
    /// </summary>
    GooglePhotosMediaMetadata? ReadSidecar(string sidecarPath);

    /// <summary>
    /// Reads and parses an album metadata.json file from an album directory.
    /// Returns null if not present or not an album metadata file.
    /// </summary>
    GooglePhotosAlbumMetadata? ReadAlbumMetadata(string albumDirectoryPath);
}
