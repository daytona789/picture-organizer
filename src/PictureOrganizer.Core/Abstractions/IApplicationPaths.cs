namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Provides the well-known local storage locations used by the application.
/// Implemented in Infrastructure; consumed by application services and ViewModels.
/// </summary>
public interface IApplicationPaths
{
    /// <summary>Root directory for all application data (development or production).</summary>
    string RootDirectory { get; }

    /// <summary>Catalog databases and other durable data.</summary>
    string DataDirectory { get; }

    /// <summary>Derived, regenerable content such as thumbnails.</summary>
    string CacheDirectory { get; }

    /// <summary>Thumbnail cache below the cache directory.</summary>
    string ThumbnailCacheDirectory { get; }

    /// <summary>Local log files.</summary>
    string LogsDirectory { get; }

    /// <summary>Optional locally installed AI model packs.</summary>
    string ModelsDirectory { get; }

    /// <summary>Manual and automatic backups.</summary>
    string BackupsDirectory { get; }

    /// <summary>User-initiated exports.</summary>
    string ExportsDirectory { get; }

    /// <summary>Full path of the SQLite catalog database file.</summary>
    string CatalogDatabasePath { get; }
}
