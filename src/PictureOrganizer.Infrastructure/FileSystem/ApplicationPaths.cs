using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Environment;

namespace PictureOrganizer.Infrastructure.FileSystem;

/// <summary>Resolves the well-known application directories for the current build profile.</summary>
public sealed class ApplicationPaths : IApplicationPaths
{
    public ApplicationPaths(string localAppDataDirectory, bool isDevelopmentBuild)
    {
        RootDirectory = ApplicationEnvironmentProfile.GetRootDirectory(localAppDataDirectory, isDevelopmentBuild);
        DataDirectory = ApplicationEnvironmentProfile.GetDataDirectory(RootDirectory);
        CacheDirectory = ApplicationEnvironmentProfile.GetCacheDirectory(RootDirectory);
        ThumbnailCacheDirectory = ApplicationEnvironmentProfile.GetThumbnailCacheDirectory(CacheDirectory);
        LogsDirectory = Path.Combine(RootDirectory, ApplicationEnvironmentProfile.LogsFolderName);
        ModelsDirectory = Path.Combine(RootDirectory, ApplicationEnvironmentProfile.ModelsFolderName);
        BackupsDirectory = Path.Combine(RootDirectory, ApplicationEnvironmentProfile.BackupsFolderName);
        ExportsDirectory = Path.Combine(RootDirectory, ApplicationEnvironmentProfile.ExportsFolderName);
        CatalogDatabasePath = Path.Combine(DataDirectory, "catalog.db");
    }

    public string RootDirectory { get; }

    public string DataDirectory { get; }

    public string CacheDirectory { get; }

    public string ThumbnailCacheDirectory { get; }

    public string LogsDirectory { get; }

    public string ModelsDirectory { get; }

    public string BackupsDirectory { get; }

    public string ExportsDirectory { get; }

    public string CatalogDatabasePath { get; }
}
