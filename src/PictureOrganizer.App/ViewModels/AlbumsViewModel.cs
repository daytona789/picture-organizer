using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PictureOrganizer.App.Services;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;
using PictureOrganizer.Core.Gallery;

namespace PictureOrganizer.App.ViewModels;

/// <summary>
/// Logical albums: named collections that reference cataloged pictures in place.
/// Supports both manual albums (joined via album_item) and smart dynamic albums
/// evaluated at query time via SmartAlbumCriteria.
/// Deleting an album or removing a member never touches files.
/// </summary>
public sealed partial class AlbumsViewModel : ViewModelBase
{
    private readonly IAlbumRepository _albumsRepository;

    private readonly IGalleryQuery _galleryQuery;

    private readonly string _thumbnailCacheRoot;

    private readonly ILogger<AlbumsViewModel> _logger;

    private readonly Action<Action> _marshal;

    private int _loadedCount;

    private bool _loadingPage;

    public const int PageSize = 200;

    public const double TileSizePixels = 180;

    private readonly ILibraryRepository? _libraries;

    private readonly IMediaItemRepository? _mediaItems;

    private readonly IThumbnailRepository? _thumbnails;

    private readonly IEventClusterer? _eventClusterer;

    private readonly ITagRepository? _tags;

    private readonly IPersonRepository? _people;

    private readonly IAlbumSuggestionService? _albumSuggestionService;

    public AlbumsViewModel(
        IAlbumRepository albumsRepository,
        IGalleryQuery galleryQuery,
        IApplicationPaths applicationPaths,
        ILogger<AlbumsViewModel> logger,
        Action<Action>? uiMarshal = null,
        ILibraryRepository? libraryRepository = null,
        IMediaItemRepository? mediaItemRepository = null,
        IThumbnailRepository? thumbnailRepository = null,
        IEventClusterer? eventClusterer = null,
        ITagRepository? tagRepository = null,
        IPersonRepository? personRepository = null,
        IAlbumSuggestionService? albumSuggestionService = null) : base("Albums")
    {
        _albumsRepository = albumsRepository ?? throw new ArgumentNullException(nameof(albumsRepository));
        _galleryQuery = galleryQuery ?? throw new ArgumentNullException(nameof(galleryQuery));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _thumbnailCacheRoot = applicationPaths.ThumbnailCacheDirectory;
        _marshal = uiMarshal ?? (action => action());
        _libraries = libraryRepository;
        _mediaItems = mediaItemRepository;
        _thumbnails = thumbnailRepository;
        _eventClusterer = eventClusterer;
        _tags = tagRepository;
        _people = personRepository;
        _albumSuggestionService = albumSuggestionService;

        CreateAlbumCommand = new AsyncRelayCommand(CreateAlbumAsync);
        DeleteAlbumCommand = new AsyncRelayCommand(DeleteAlbumAsync);
        RemoveFromAlbumCommand = new AsyncRelayCommand<GalleryTileViewModel>(RemoveFromAlbumAsync!, _ => CanRemoveFromSelectedAlbum);
        SelectTileCommand = new RelayCommand<GalleryTileViewModel>(tile => SelectedTile = tile);
        LoadNextPageCommand = new AsyncRelayCommand(() => LoadNextPageAsync());
        DetectEventsCommand = new AsyncRelayCommand(DetectEventsAsync, () => !IsDetectingEvents);
        ImportFolderAlbumsCommand = new AsyncRelayCommand(ImportFolderAlbumsAsync, () => !IsImportingFolderAlbums);
        CreateSuggestedAlbumCommand = new AsyncRelayCommand<SuggestedAlbumViewModel>(CreateSuggestedAlbumAsync);
        SaveSuggestedAsSmartAlbumCommand = new AsyncRelayCommand<SuggestedAlbumViewModel>(SaveSuggestedAsSmartAlbumAsync);
        DismissSuggestedAlbumCommand = new RelayCommand<SuggestedAlbumViewModel>(DismissSuggestedAlbum);

        ToggleSmartAlbumCreatorCommand = new RelayCommand(() => IsCreatingSmartAlbum = !IsCreatingSmartAlbum);
        CreateSmartAlbumCommand = new AsyncRelayCommand(CreateSmartAlbumAsync);
        CancelSmartAlbumCreatorCommand = new RelayCommand(() => IsCreatingSmartAlbum = false);
    }

    public ObservableCollection<AlbumSummary> Albums { get; } = [];

    public ObservableCollection<SuggestedAlbumViewModel> SuggestedAlbums { get; } = [];

    public ObservableCollection<SuggestedAlbumViewModel> FilteredSuggestedAlbums { get; } = [];

    public IReadOnlyList<string> Granularities { get; } = ["Standard (24h)", "Day Outings (8h)", "Vacations & Trips (48h)"];

    [ObservableProperty]
    private string _selectedGranularity = "Standard (24h)";

    public IReadOnlyList<string> CategoryFilters { get; } = ["All", "Trips", "Outings", "People", "Best Of", "Holidays & Seasons"];

    [ObservableProperty]
    private string _selectedCategoryFilter = "All";

    partial void OnSelectedCategoryFilterChanged(string value) => ReapplyCategoryFilter();

    public ObservableCollection<GalleryRow> Rows { get; } = [];

    public ObservableCollection<Tag> AvailableTags { get; } = [];

    public ObservableCollection<PersonSummary> AvailablePeople { get; } = [];

    public IAsyncRelayCommand CreateAlbumCommand { get; }

    public IAsyncRelayCommand DeleteAlbumCommand { get; }

    public IAsyncRelayCommand<GalleryTileViewModel> RemoveFromAlbumCommand { get; }

    public IRelayCommand<GalleryTileViewModel> SelectTileCommand { get; }

    public IAsyncRelayCommand LoadNextPageCommand { get; }

    public IAsyncRelayCommand DetectEventsCommand { get; }

    public IAsyncRelayCommand ImportFolderAlbumsCommand { get; }

    public IAsyncRelayCommand<SuggestedAlbumViewModel> CreateSuggestedAlbumCommand { get; }

    public IAsyncRelayCommand<SuggestedAlbumViewModel> SaveSuggestedAsSmartAlbumCommand { get; }

    public IRelayCommand<SuggestedAlbumViewModel> DismissSuggestedAlbumCommand { get; }

    public IRelayCommand ToggleSmartAlbumCreatorCommand { get; }

    public IAsyncRelayCommand CreateSmartAlbumCommand { get; }

    public IRelayCommand CancelSmartAlbumCreatorCommand { get; }

    [ObservableProperty]
    private bool _isDetectingEvents;

    [ObservableProperty]
    private bool _isImportingFolderAlbums;

    [ObservableProperty]
    private bool _hasSuggestedAlbums;

    [ObservableProperty]
    private AlbumSummary? _selectedAlbum;

    public bool IsSelectedAlbumSmart => SelectedAlbum?.IsSmart == true;

    public bool CanRemoveFromSelectedAlbum => SelectedAlbum is not null && !SelectedAlbum.IsSmart;

    [ObservableProperty]
    private string _newAlbumName = string.Empty;

    [ObservableProperty]
    private bool _isCreatingSmartAlbum;

    [ObservableProperty]
    private string _smartAlbumName = string.Empty;

    [ObservableProperty]
    private int? _smartMinRating;

    [ObservableProperty]
    private bool _smartFavoritesOnly;

    [ObservableProperty]
    private Tag? _selectedSmartTag;

    [ObservableProperty]
    private PersonSummary? _selectedSmartPerson;

    [ObservableProperty]
    private string _smartTextQuery = string.Empty;

    [ObservableProperty]
    private GalleryTileViewModel? _selectedTile;

    partial void OnSelectedTileChanged(GalleryTileViewModel? oldValue, GalleryTileViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
        }

        if (newValue is not null)
        {
            newValue.IsSelected = true;
        }
    }

    [ObservableProperty]
    private int _columns = 6;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private string _statusMessage = "Create an album to collect pictures without copying files.";

    /// <summary>Loads the album list and lookup tables for smart album filters.</summary>
    public async Task LoadAlbumsAsync()
    {
        try
        {
            var summaries = await _albumsRepository.GetAllSummariesAsync();
            ReplaceItems(Albums, summaries);

            if (SelectedAlbum is not null && Albums.Any(a => a.Id == SelectedAlbum.Id))
            {
                SelectedAlbum = Albums.First(a => a.Id == SelectedAlbum.Id); // Refresh count display.
            }

            _ = LoadFilterLookupsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load albums.");
            StatusMessage = "Could not read albums — see logs.";
        }
    }

    private async Task LoadFilterLookupsAsync()
    {
        if (_tags is not null)
        {
            try
            {
                var tags = await _tags.GetAllAsync();
                _marshal(() => ReplaceItems(AvailableTags, tags));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load tags for smart album creation.");
            }
        }

        if (_people is not null)
        {
            try
            {
                var people = await _people.GetAllSummariesAsync();
                _marshal(() => ReplaceItems(AvailablePeople, people));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load people for smart album creation.");
            }
        }
    }

    partial void OnSelectedAlbumChanged(AlbumSummary? value)
    {
        OnPropertyChanged(nameof(IsSelectedAlbumSmart));
        OnPropertyChanged(nameof(CanRemoveFromSelectedAlbum));
        RemoveFromAlbumCommand.NotifyCanExecuteChanged();

        if (value is not null)
        {
            _ = ReloadFromOffsetZeroAsync();
        }
    }

    public void OnScrolledNearBottom()
    {
        if (!_loadingPage && _loadedCount < TotalCount)
        {
            _ = LoadNextPageAsync();
        }
    }

    public async Task DetectEventsAsync()
    {
        if (_mediaItems is null || _libraries is null || (_eventClusterer is null && _albumSuggestionService is null) || IsDetectingEvents)
        {
            return;
        }

        IsDetectingEvents = true;
        DetectEventsCommand.NotifyCanExecuteChanged();
        StatusMessage = "Analyzing catalog for trips, events, people, and highlights…";

        var maxGap = SelectedGranularity switch
        {
            "Day Outings (8h)" => TimeSpan.FromHours(8),
            "Vacations & Trips (48h)" => TimeSpan.FromHours(48),
            _ => TimeSpan.FromHours(24)
        };

        try
        {
            IReadOnlyList<EventCluster> clusters;
            if (_albumSuggestionService is not null)
            {
                clusters = await _albumSuggestionService.GenerateSuggestionsAsync(maxGap: maxGap, minPhotosPerEvent: 5);
            }
            else if (_eventClusterer is not null)
            {
                var libraries = await _libraries.GetAllAsync();
                var allItems = new List<MediaItem>();

                foreach (var lib in libraries)
                {
                    var items = await _mediaItems.GetAllForLibraryAsync(lib.Id);
                    allItems.AddRange(items);
                }

                if (allItems.Count == 0)
                {
                    StatusMessage = "No photos available to detect events.";
                    return;
                }

                clusters = await Task.Run(() => _eventClusterer.Cluster(allItems, maxGapBetweenPhotos: maxGap));
            }
            else
            {
                clusters = [];
            }

            var viewModels = new List<SuggestedAlbumViewModel>(clusters.Count);
            foreach (var cluster in clusters)
            {
                string? thumbRel = cluster.CoverThumbnailRelativePath;
                if (thumbRel is null && _thumbnails is not null && cluster.CoverMediaItemId.HasValue)
                {
                    var thumb = await _thumbnails.FindForItemAsync(cluster.CoverMediaItemId.Value, ThumbnailVariant.Grid);
                    thumbRel = thumb?.RelativePath;
                }

                var clusterWithThumb = thumbRel is not null && thumbRel != cluster.CoverThumbnailRelativePath
                    ? cluster with { CoverThumbnailRelativePath = thumbRel }
                    : cluster;

                viewModels.Add(new SuggestedAlbumViewModel(clusterWithThumb, _thumbnailCacheRoot));
            }

            _marshal(() =>
            {
                SuggestedAlbums.Clear();
                foreach (var vm in viewModels)
                {
                    SuggestedAlbums.Add(vm);
                }
                ReapplyCategoryFilter();
                HasSuggestedAlbums = SuggestedAlbums.Count > 0;
            });

            StatusMessage = clusters.Count == 0
                ? "No album suggestions detected with current filters."
                : $"Found {clusters.Count} suggested album{(clusters.Count == 1 ? string.Empty : "s")} & highlights.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to detect event clusters.");
            StatusMessage = "Event detection failed — see logs.";
        }
        finally
        {
            IsDetectingEvents = false;
            DetectEventsCommand.NotifyCanExecuteChanged();
        }
    }

    public async Task ImportFolderAlbumsAsync()
    {
        if (IsImportingFolderAlbums)
        {
            return;
        }

        IsImportingFolderAlbums = true;
        ImportFolderAlbumsCommand.NotifyCanExecuteChanged();
        StatusMessage = "Scanning catalog folders and Takeout albums…";

        try
        {
            var result = await _albumsRepository.ImportFolderAlbumsAsync();
            await LoadAlbumsAsync();

            if (result.AlbumsCreated == 0 && result.AlbumsUpdated == 0 && result.PhotosLinked == 0)
            {
                StatusMessage = "All folder and Takeout albums are already up to date.";
            }
            else
            {
                StatusMessage = $"Imported folder albums: {result.AlbumsCreated:N0} created, {result.AlbumsUpdated:N0} updated, {result.PhotosLinked:N0} picture{(result.PhotosLinked == 1 ? string.Empty : "s")} linked.";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to import folder albums.");
            StatusMessage = "Could not import folder albums — see logs.";
        }
        finally
        {
            IsImportingFolderAlbums = false;
            ImportFolderAlbumsCommand.NotifyCanExecuteChanged();
        }
    }

    private void ReapplyCategoryFilter()
    {
        var filter = SelectedCategoryFilter;
        var filtered = SuggestedAlbums.Where(item => filter switch
        {
            "Trips" => item.Category == "Trip",
            "Outings" => item.Category == "Outing",
            "People" => item.Category == "People",
            "Best Of" => item.Category == "Best Of",
            "Holidays & Seasons" => item.Category is "Holiday" or "Season",
            _ => true
        }).ToList();

        _marshal(() => ReplaceItems(FilteredSuggestedAlbums, filtered));
    }

    private async Task CreateSuggestedAlbumAsync(SuggestedAlbumViewModel? suggestion)
    {
        if (suggestion is null)
        {
            return;
        }

        try
        {
            var album = await _albumsRepository.CreateWithItemsAsync(suggestion.Title, suggestion.MediaItemIds);
            _marshal(() =>
            {
                SuggestedAlbums.Remove(suggestion);
                ReapplyCategoryFilter();
                HasSuggestedAlbums = SuggestedAlbums.Count > 0;
            });

            StatusMessage = $"Created album '{album.Name}' with {suggestion.PhotoCount} pictures.";
            await LoadAlbumsAsync();

            var createdSummary = Albums.FirstOrDefault(a => a.Id == album.Id);
            if (createdSummary is not null)
            {
                SelectedAlbum = createdSummary;
            }
        }
        catch (DuplicateEntityException)
        {
            StatusMessage = $"An album named '{suggestion.Title}' already exists.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create suggested album '{Title}'.", suggestion.Title);
            StatusMessage = "Could not create album — see logs.";
        }
    }

    private async Task SaveSuggestedAsSmartAlbumAsync(SuggestedAlbumViewModel? suggestion)
    {
        if (suggestion is null || suggestion.SmartCriteria is null)
        {
            return;
        }

        try
        {
            var album = await _albumsRepository.CreateSmartAlbumAsync(suggestion.Title, suggestion.SmartCriteria);
            _marshal(() =>
            {
                SuggestedAlbums.Remove(suggestion);
                ReapplyCategoryFilter();
                HasSuggestedAlbums = SuggestedAlbums.Count > 0;
            });

            StatusMessage = $"Created dynamic Smart Album '{album.Name}'.";
            await LoadAlbumsAsync();

            var createdSummary = Albums.FirstOrDefault(a => a.Id == album.Id);
            if (createdSummary is not null)
            {
                SelectedAlbum = createdSummary;
            }
        }
        catch (DuplicateEntityException)
        {
            StatusMessage = $"An album named '{suggestion.Title}' already exists.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create smart album from suggestion '{Title}'.", suggestion.Title);
            StatusMessage = "Could not create smart album — see logs.";
        }
    }

    private void DismissSuggestedAlbum(SuggestedAlbumViewModel? suggestion)
    {
        if (suggestion is null)
        {
            return;
        }

        SuggestedAlbums.Remove(suggestion);
        ReapplyCategoryFilter();
        HasSuggestedAlbums = SuggestedAlbums.Count > 0;
        StatusMessage = "Dismissed suggested album.";
    }

    private async Task CreateAlbumAsync()
    {
        if (string.IsNullOrWhiteSpace(NewAlbumName))
        {
            StatusMessage = "Enter a name for the album first.";
            return;
        }

        try
        {
            await _albumsRepository.CreateAsync(NewAlbumName.Trim());
            StatusMessage = $"Created album '{NewAlbumName.Trim()}'.";
            NewAlbumName = string.Empty;
            await LoadAlbumsAsync();
        }
        catch (DuplicateEntityException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create album.");
            StatusMessage = "Could not create album — see logs.";
        }
    }

    private async Task CreateSmartAlbumAsync()
    {
        if (string.IsNullOrWhiteSpace(SmartAlbumName))
        {
            StatusMessage = "Enter a name for the smart album first.";
            return;
        }

        var criteria = new SmartAlbumCriteria
        {
            FavoritesOnly = SmartFavoritesOnly,
            MinRating = SmartMinRating,
            TagId = SelectedSmartTag?.Id,
            TagName = SelectedSmartTag?.Name,
            PersonId = SelectedSmartPerson?.Id,
            PersonName = SelectedSmartPerson?.Name,
            TextQuery = string.IsNullOrWhiteSpace(SmartTextQuery) ? null : SmartTextQuery.Trim()
        };

        try
        {
            var album = await _albumsRepository.CreateSmartAlbumAsync(SmartAlbumName.Trim(), criteria);
            StatusMessage = $"Created smart album '{album.Name}'.";
            SmartAlbumName = string.Empty;
            SmartMinRating = null;
            SmartFavoritesOnly = false;
            SelectedSmartTag = null;
            SelectedSmartPerson = null;
            SmartTextQuery = string.Empty;
            IsCreatingSmartAlbum = false;

            await LoadAlbumsAsync();

            var createdSummary = Albums.FirstOrDefault(a => a.Id == album.Id);
            if (createdSummary is not null)
            {
                SelectedAlbum = createdSummary;
            }
        }
        catch (DuplicateEntityException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create smart album.");
            StatusMessage = "Could not create smart album — see logs.";
        }
    }

    private async Task DeleteAlbumAsync()
    {
        if (SelectedAlbum is null)
        {
            return;
        }

        var albumToDelete = SelectedAlbum;
        try
        {
            // Only the album definition and its membership rows disappear; files stay put.
            await _albumsRepository.DeleteAsync(albumToDelete.Id);
            StatusMessage = $"Deleted album '{albumToDelete.Name}'. Files were not touched.";
            SelectedAlbum = null;
            _marshal(() => Rows.Clear());
            TotalCount = 0;
            _loadedCount = 0;
            await LoadAlbumsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete album {Id}.", albumToDelete.Id);
            StatusMessage = "Could not delete album — see logs.";
        }
    }

    private async Task RemoveFromAlbumAsync(GalleryTileViewModel tile)
    {
        if (SelectedAlbum is null || SelectedAlbum.IsSmart || tile is null)
        {
            return;
        }

        try
        {
            await _albumsRepository.RemoveItemAsync(SelectedAlbum.Id, tile.MediaItemId);
            StatusMessage = $"'{tile.FileName}' removed from '{SelectedAlbum.Name}'.";

            // Drop the tile locally and re-chunk; the next page load starts from the new count.
            var remaining = Rows.SelectMany(row => row.Tiles)
                .Where(candidate => candidate.MediaItemId != tile.MediaItemId)
                .ToList();
            _loadedCount = remaining.Count;
            ReplaceRows(remaining, Columns);
            await LoadAlbumsAsync(); // Keep the member count current.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove item {Id} from album {AlbumId}.", tile.MediaItemId, SelectedAlbum.Id);
            StatusMessage = "Could not remove from album — see logs.";
        }
    }

    private async Task ReloadFromOffsetZeroAsync()
    {
        _loadedCount = 0;
        _marshal(() => Rows.Clear());
        SelectedTile = null;
        await LoadNextPageCoreAsync();
    }

    private async Task LoadNextPageAsync()
    {
        if (SelectedAlbum is null || _loadingPage || _loadedCount >= TotalCount)
        {
            return;
        }

        await LoadNextPageCoreAsync();
    }

    private async Task LoadNextPageCoreAsync()
    {
        if (SelectedAlbum is null || _loadingPage)
        {
            return;
        }

        _loadingPage = true;
        try
        {
            var result = await _galleryQuery.QueryAlbumPageAsync(
                SelectedAlbum.Id,
                new GalleryPageRequest(_loadedCount, PageSize));

            var cacheRoot = _thumbnailCacheRoot;
            var freshTiles = result.Entries.Select(entry => new GalleryTileViewModel(entry, cacheRoot)).ToList();

            _loadedCount += freshTiles.Count;
            TotalCount = result.TotalCount;

            var columns = Columns;
            _marshal(() =>
            {
                var existing = Rows.SelectMany(row => row.Tiles).ToList();
                existing.AddRange(freshTiles);
                ReplaceRows(existing, columns);
            });

            if (SelectedAlbum.IsSmart)
            {
                var rulesText = string.Empty;
                if (!string.IsNullOrWhiteSpace(SelectedAlbum.CriteriaJson))
                {
                    try
                    {
                        var parsed = JsonSerializer.Deserialize<SmartAlbumCriteria>(SelectedAlbum.CriteriaJson);
                        if (parsed is not null)
                        {
                            rulesText = $" ({parsed.ToSummaryText()})";
                        }
                    }
                    catch
                    {
                    }
                }

                StatusMessage = $"⚡ Smart Album: '{SelectedAlbum.Name}' · {TotalCount:N0} pictures{rulesText}";
            }
            else
            {
                StatusMessage = $"'{SelectedAlbum.Name}' · {TotalCount:N0} pictures";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load album page at offset {Offset}.", _loadedCount);
            StatusMessage = "Could not load album pictures — see logs.";
        }
        finally
        {
            _loadingPage = false;
        }
    }

    private void RebuildRows()
    {
        var existing = Rows.SelectMany(row => row.Tiles).ToList();
        ReplaceRows(existing, Columns);
    }

    partial void OnColumnsChanged(int value) => RebuildRows();

    private void ReplaceRows(IReadOnlyList<GalleryTileViewModel> tiles, int columns)
    {
        Rows.Clear();
        foreach (var row in GalleryViewModel.ChunkIntoRows(tiles, columns))
        {
            Rows.Add(new GalleryRow(row));
        }
    }

    private static void ReplaceItems<T>(ObservableCollection<T> collection, IEnumerable<T> items)
    {
        collection.Clear();
        foreach (var item in items)
        {
            collection.Add(item);
        }
    }
}
