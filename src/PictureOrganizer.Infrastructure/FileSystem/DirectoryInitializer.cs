using PictureOrganizer.Core.Abstractions;

namespace PictureOrganizer.Infrastructure.FileSystem;

/// <summary>Creates the well-known application directories. Safe to call repeatedly.</summary>
public static class DirectoryInitializer
{
    /// <summary>
    /// Ensures all application directories exist.
    /// Returns the list of directories that were ensured (not necessarily newly created).
    /// </summary>
    public static IReadOnlyList<string> EnsureDirectories(IApplicationPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var directories = new[]
        {
            paths.RootDirectory,
            paths.DataDirectory,
            paths.CacheDirectory,
            paths.ThumbnailCacheDirectory,
            paths.LogsDirectory,
            paths.ModelsDirectory,
            paths.BackupsDirectory,
            paths.ExportsDirectory,
        };

        foreach (var directory in directories)
        {
            Directory.CreateDirectory(directory);
        }

        return directories;
    }
}
