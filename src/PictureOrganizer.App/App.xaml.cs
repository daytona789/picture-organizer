using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PictureOrganizer.App.Services;
using PictureOrganizer.App.ViewModels;
using PictureOrganizer.App.Views;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Infrastructure.Data;
using PictureOrganizer.Infrastructure.FileSystem;
using PictureOrganizer.Infrastructure.Metadata;
using PictureOrganizer.Infrastructure.Semantic;
using PictureOrganizer.Infrastructure.Thumbnails;
using PictureOrganizer.Infrastructure.Clustering;
using PictureOrganizer.Infrastructure.Jobs;
using PictureOrganizer.Infrastructure.Logging;
using PictureOrganizer.Infrastructure.Maintenance;
using PictureOrganizer.Infrastructure.Ocr;
using PictureOrganizer.Infrastructure.Scanning;
using PictureOrganizer.Infrastructure.Vision;
using PictureOrganizer.Core.Places;
using PictureOrganizer.Core.Media;
using PictureOrganizer.Infrastructure.Places;

namespace PictureOrganizer.App;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;

#if DEBUG
    private const bool IsDevelopmentBuild = true;
#else
    private const bool IsDevelopmentBuild = false;
#endif

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var paths = new ApplicationPaths(localAppData, IsDevelopmentBuild);

        // Directories first: the log destination must exist before logging starts.
        DirectoryInitializer.EnsureDirectories(paths);

        TryApplyFluentTheme();

        // The catalog is required by every feature; a failure here is fatal but explainable.
        var catalog = new SqliteCatalogDatabase(paths.CatalogDatabasePath);
        try
        {
            catalog.Initialize();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"The catalog database could not be opened:{Environment.NewLine}{paths.CatalogDatabasePath}{Environment.NewLine}{Environment.NewLine}" +
                $"Details: {ex.Message}{Environment.NewLine}{Environment.NewLine}" +
                "Picture Organizer will now close. No files were modified.",
                "Picture Organizer",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var services = new ServiceCollection();
        ConfigureServices(services, paths, catalog);
        _serviceProvider = services.BuildServiceProvider();

        var loggerFactory = _serviceProvider.GetRequiredService<ILoggerFactory>();
        var startupLogger = loggerFactory.CreateLogger("App.Startup");
        startupLogger.LogInformation(
            "Picture Organizer starting. Development build: {IsDevelopment}. Root: {Root}",
            IsDevelopmentBuild,
            paths.RootDirectory);

        DispatcherUnhandledException += (_, args) =>
        {
            loggerFactory.CreateLogger("App.Dispatcher").LogCritical(
                args.Exception,
                "Unhandled UI exception");
            MessageBox.Show(
                $"An unexpected error occurred. Details were written to the local log:{Environment.NewLine}{paths.LogsDirectory}",
                "Picture Organizer",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        var navigation = _serviceProvider.GetRequiredService<INavigationService>();
        navigation.Register(NavigationKeys.Library, () => _serviceProvider.GetRequiredService<LibraryViewModel>());
        navigation.Register(NavigationKeys.Gallery, () => _serviceProvider.GetRequiredService<GalleryViewModel>());
        navigation.Register(NavigationKeys.Timeline, () => _serviceProvider.GetRequiredService<TimelineViewModel>());
        navigation.Register(NavigationKeys.Albums, () => _serviceProvider.GetRequiredService<AlbumsViewModel>());
        navigation.Register(NavigationKeys.Places, () => _serviceProvider.GetRequiredService<PlacesViewModel>());
        navigation.Register(NavigationKeys.People, () => _serviceProvider.GetRequiredService<PeopleViewModel>());
        navigation.Register(NavigationKeys.Search, () => _serviceProvider.GetRequiredService<SearchViewModel>());
        navigation.Register(NavigationKeys.Duplicates, () => _serviceProvider.GetRequiredService<DuplicatesViewModel>());
        navigation.Register(NavigationKeys.Similar, () => _serviceProvider.GetRequiredService<SimilarityViewModel>());
        navigation.Register(NavigationKeys.Jobs, () => _serviceProvider.GetRequiredService<JobsViewModel>());
        navigation.Register(NavigationKeys.Organize, () => _serviceProvider.GetRequiredService<OrganizeViewModel>());
        navigation.Register(NavigationKeys.Settings, () => _serviceProvider.GetRequiredService<SettingsViewModel>());
        navigation.Register(NavigationKeys.Diagnostics, () => _serviceProvider.GetRequiredService<DiagnosticsViewModel>());

        var mainViewModel = _serviceProvider.GetRequiredService<MainWindowViewModel>();
        mainViewModel.Initialize();

        // Start persistent job processing (recovers stale state, resumes queued scans).
        // Startup is fatal if it fails: queued work would silently never run.
        try
        {
            await _serviceProvider.GetRequiredService<IScanJobService>().StartAsync();
            startupLogger.LogInformation("Persistent job service started.");
        }
        catch (Exception ex)
        {
            startupLogger.LogCritical(ex, "Starting the persistent job service failed.");
            MessageBox.Show(
                $"The background job system could not start. Details were written to the local log:{Environment.NewLine}{paths.LogsDirectory}",
                "Picture Organizer",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        // Warm the library page so its catalog load begins immediately.
        var libraryViewModel = _serviceProvider.GetRequiredService<LibraryViewModel>();
        _ = libraryViewModel.LoadLibrariesAsync();

        var galleryViewModel = _serviceProvider.GetRequiredService<GalleryViewModel>();
        _ = galleryViewModel.LoadLibrariesAsync();

        var timelineViewModel = _serviceProvider.GetRequiredService<TimelineViewModel>();
        _ = timelineViewModel.LoadLibrariesAsync();

        var albumsViewModel = _serviceProvider.GetRequiredService<AlbumsViewModel>();
        _ = albumsViewModel.LoadAlbumsAsync();

        var peopleViewModel = _serviceProvider.GetRequiredService<PeopleViewModel>();
        _ = peopleViewModel.LoadPeopleAsync();

        var searchViewModel = _serviceProvider.GetRequiredService<SearchViewModel>();
        _ = searchViewModel.LoadLibrariesAsync();

        var duplicatesViewModel = _serviceProvider.GetRequiredService<DuplicatesViewModel>();
        _ = duplicatesViewModel.LoadLibrariesAsync();

        var similarityViewModel = _serviceProvider.GetRequiredService<SimilarityViewModel>();
        _ = similarityViewModel.LoadLibrariesAsync();

        var organizeViewModel = _serviceProvider.GetRequiredService<OrganizeViewModel>();
        _ = organizeViewModel.InitializeAsync();

        var mainWindow = new MainWindow { DataContext = mainViewModel };
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Stop accepting new work and let a running scan persist its terminal state.
        if (_serviceProvider?.GetService<IScanJobService>() is { } scanJobs)
        {
            // The UI dispatcher is no longer pumping during exit, so draining on this thread
            // would deadlock on any continuation posted back to it. Run it on the pool and
            // never let a wedged scan block the application from closing (ADR 0047).
            var stopTask = Task.Run(scanJobs.StopAsync);

            if (!stopTask.Wait(TimeSpan.FromSeconds(5)))
            {
                // Observe a late failure so it is not reported as unhandled after exit.
                _ = stopTask.ContinueWith(
                    static task => _ = task.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
            else
            {
                _ = stopTask.Exception;
            }
        }

        _serviceProvider?.Dispose();
        base.OnExit(e);
    }

    private static void ConfigureServices(IServiceCollection services, IApplicationPaths paths, SqliteCatalogDatabase catalog)
    {
        services.AddSingleton<IApplicationPaths>(_ => paths);
        services.AddSingleton<IImageTextEmbedder>(sp =>
            new OnnxClipEmbedder(sp.GetRequiredService<IApplicationPaths>().ModelsDirectory));
        services.AddSingleton<ILocalVisionAssistant>(_ =>
            new LmStudioVisionClient(LmStudioVisionOptions.Load(paths.DataDirectory)));
        services.AddSingleton<IFaceAnalyzer>(_ => new OnnxFaceAnalyzer(paths.ModelsDirectory));
        services.AddSingleton<ILoggerProvider>(_ => new FileLoggerProvider(paths.LogsDirectory));

        // The default LoggerFactory resolves all registered ILoggerProvider instances.
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Information));

        services.AddSingleton(catalog);
        services.AddSingleton<ILibraryRepository, SqliteLibraryRepository>();
        services.AddSingleton<IMediaItemRepository, SqliteMediaItemRepository>();
        services.AddSingleton<IScanGenerationRepository, SqliteScanGenerationRepository>();
        services.AddSingleton<IBackgroundJobRepository, SqliteBackgroundJobRepository>();
        services.AddSingleton<IFileOperationRepository, SqliteFileOperationRepository>();
        services.AddSingleton<IFileOperationJournalService, FileOperationJournalService>();
        services.AddSingleton<IMediaMetadataRepository, SqliteMediaMetadataRepository>();
        services.AddSingleton<IThumbnailRepository, SqliteThumbnailRepository>();
        services.AddSingleton<IGalleryQuery, SqliteGalleryQuery>();
        services.AddSingleton<ISemanticIndexer, SqliteSemanticIndexer>();
        services.AddSingleton<ISearchQuery>(sp => new SqliteSearchQuery(
            sp.GetRequiredService<SqliteCatalogDatabase>(),
            sp.GetRequiredService<IImageTextEmbedder>()));
        services.AddSingleton<IDuplicateScanner, SqliteDuplicateScanner>();
        services.AddSingleton<ISimilarityScanner, SqliteSimilarityScanner>();
        services.AddSingleton<ITagRepository, SqliteTagRepository>();
        services.AddSingleton<IAlbumRepository, SqliteAlbumRepository>();
        services.AddSingleton<IPersonRepository, SqlitePersonRepository>();
        services.AddSingleton<IFaceIndexer, SqliteFaceIndexer>();
        services.AddSingleton<IOcrExtractor>(sp => new OnnxOcrExtractor(paths.ModelsDirectory));
        services.AddSingleton<IOcrRepository, SqliteOcrRepository>();
        services.AddSingleton<IOcrIndexer, SqliteOcrIndexer>();
        services.AddSingleton<IVisionSuggestionRepository, SqliteVisionSuggestionRepository>();
        services.AddSingleton<IVisionBatchIndexer, SqliteVisionBatchIndexer>();
        services.AddSingleton<IEventClusterer, DateTimeEventClusterer>();
        services.AddSingleton<IAlbumSuggestionService, AlbumSuggestionService>();
        services.AddSingleton<IMetadataReader, ExifMetadataReader>();
        services.AddSingleton<IGooglePhotosSidecarReader, GooglePhotosSidecarReader>();
        // Factory registration: the optional video-thumbnail constructor parameter is for
        // tests only; letting DI resolve it would create a circular dependency.
        services.AddSingleton<IThumbnailGenerator>(_ => new MagickThumbnailGenerator());
        services.AddSingleton<IMediaProcessingService, MediaProcessingService>();
        services.AddSingleton<ILibraryScanner, FileSystemLibraryScanner>();
        services.AddSingleton<IScanJobService, ScanJobService>();
        services.AddSingleton<ICatalogMaintenanceService, SqliteCatalogMaintenanceService>();
        services.AddSingleton<IFolderPickerService, OpenFolderPickerService>();
        services.AddSingleton<IShellService, WpfShellService>();
        services.AddSingleton<IClipboardService, ClipboardService>();
        services.AddSingleton<IFileOrganizerService, SqliteFileOrganizerService>();
        services.AddSingleton(PictureOrganizer.App.Services.BitmapLruCache.Default);

        services.AddSingleton<IOfflineReverseGeocoder, OfflineReverseGeocoder>();
        services.AddSingleton<IMediaPlaceRepository, SqliteMediaPlaceRepository>();
        services.AddSingleton<IPlacesQuery, SqlitePlacesQuery>();
        services.AddSingleton<INavigationService, NavigationService>();

        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<VideoPlayerViewModel>();
        services.AddSingleton<IVideoPlayerService>(sp => sp.GetRequiredService<VideoPlayerViewModel>());
        services.AddSingleton<LibraryViewModel>();
        services.AddSingleton<GalleryViewModel>();
        services.AddSingleton<TimelineViewModel>();
        services.AddSingleton<AlbumsViewModel>();
        services.AddSingleton<PlacesViewModel>();
        services.AddSingleton<PeopleViewModel>();
        services.AddSingleton<SearchViewModel>();
        services.AddSingleton<DuplicatesViewModel>();
        services.AddSingleton<SimilarityViewModel>();
        services.AddSingleton<JobsViewModel>();
        services.AddSingleton<OrganizeViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<DiagnosticsViewModel>();
    }

    /// <summary>
    /// Applies the built-in WPF Dark Fluent theme (.NET 9+). Picture Organizer uses a
    /// dark-first canvas and card palette, so Dark mode is forced explicitly even when
    /// Windows is configured in Light Mode (preventing black labels on dark surfaces).
    /// </summary>
    private void TryApplyFluentTheme()
    {
        try
        {
#pragma warning disable WPF0001
            ThemeMode = ThemeMode.Dark;
#pragma warning restore WPF0001
        }
        catch
        {
            // Ignore if ThemeMode is unsupported on the current runtime build; dictionary merge below handles it.
        }

        try
        {
            var fluentDark = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.Dark.xaml"),
            };
            Resources.MergedDictionaries.Insert(0, fluentDark);
        }
        catch (Exception ex) when (ex is IOException or UriFormatException)
        {
            try
            {
                var fluent = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.xaml"),
                };
                Resources.MergedDictionaries.Insert(0, fluent);
            }
            catch (Exception innerEx) when (innerEx is IOException or UriFormatException)
            {
                // No logger exists yet at this point; the classic theme remains active.
            }
        }
    }
}
