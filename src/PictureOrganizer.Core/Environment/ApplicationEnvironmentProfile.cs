namespace PictureOrganizer.Core.Environment;

/// <summary>
/// Pure rules for resolving application data locations.
/// Kept free of I/O so the rules can be tested without touching a real filesystem.
///
/// Development builds keep their catalog completely separate from released builds:
///   Debug:   %LOCALAPPDATA%\PictureOrganizer\Development\
///   Release: %LOCALAPPDATA%\PictureOrganizer\
/// </summary>
public static class ApplicationEnvironmentProfile
{
    public const string ProductFolderName = "PictureOrganizer";
    public const string DevelopmentFolderName = "Development";

    public const string DataFolderName = "data";
    public const string CacheFolderName = "cache";
    public const string ThumbnailsFolderName = "thumbnails";
    public const string LogsFolderName = "logs";
    public const string ModelsFolderName = "models";
    public const string BackupsFolderName = "backups";
    public const string ExportsFolderName = "exports";

    /// <summary>Returns the root directory for the given build profile.</summary>
    public static string GetRootDirectory(string localAppDataDirectory, bool isDevelopmentBuild)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localAppDataDirectory);

        return isDevelopmentBuild
            ? Path.Combine(localAppDataDirectory, ProductFolderName, DevelopmentFolderName)
            : Path.Combine(localAppDataDirectory, ProductFolderName);
    }

    public static string GetDataDirectory(string rootDirectory) =>
        Path.Combine(rootDirectory, DataFolderName);

    public static string GetCacheDirectory(string rootDirectory) =>
        Path.Combine(rootDirectory, CacheFolderName);

    public static string GetThumbnailCacheDirectory(string cacheDirectory) =>
        Path.Combine(cacheDirectory, ThumbnailsFolderName);
}
