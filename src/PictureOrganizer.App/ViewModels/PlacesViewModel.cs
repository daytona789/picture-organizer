using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PictureOrganizer.App.Services;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Gallery;
using PictureOrganizer.Core.Media;
using PictureOrganizer.Core.Places;

namespace PictureOrganizer.App.ViewModels;

public enum PlacesViewLevel
{
    Countries,
    Cities,
    CityPhotos
}

public sealed partial class PlacesViewModel : ViewModelBase
{
    private readonly IPlacesQuery _placesQuery;
    private readonly ILibraryRepository _libraries;
    private readonly string _thumbnailCacheRoot;
    private readonly ILogger<PlacesViewModel> _logger;
    private readonly Action<Action> _marshal;
    private readonly ITagRepository? _tags;
    private readonly IGalleryQuery? _detailQuery;
    private readonly IOfflineReverseGeocoder? _geocoder;

    private const int PageSize = 100;
    private int _offset;
    private bool _hasMore;
    private bool _loadingPage;

    public PlacesViewModel(
        IPlacesQuery placesQuery,
        ILibraryRepository libraryRepository,
        IApplicationPaths applicationPaths,
        ILogger<PlacesViewModel> logger,
        Action<Action>? uiMarshal = null,
        ITagRepository? tagRepository = null,
        IGalleryQuery? detailQuery = null,
        IOfflineReverseGeocoder? geocoder = null,
        IVideoPlayerService? videoPlayerService = null) : base("Places")
    {
        _placesQuery = placesQuery ?? throw new ArgumentNullException(nameof(placesQuery));
        _libraries = libraryRepository ?? throw new ArgumentNullException(nameof(libraryRepository));
        _thumbnailCacheRoot = applicationPaths.ThumbnailCacheDirectory;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _marshal = uiMarshal ?? (action => action());
        _tags = tagRepository;
        _detailQuery = detailQuery;
        _geocoder = geocoder;
        _videoPlayerService = videoPlayerService;

        SelectCardCommand = new AsyncRelayCommand<PlaceCardViewModel>(SelectCardAsync);
        NavigateAllPlacesCommand = new AsyncRelayCommand(NavigateAllPlacesAsync);
        NavigateCountryCommand = new AsyncRelayCommand(NavigateCountryAsync);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        LoadNextPageCommand = new AsyncRelayCommand(LoadNextPageAsync);
        SelectTileCommand = new AsyncRelayCommand<GalleryTileViewModel>(SelectTileAsync);
        CloseDetailsCommand = new RelayCommand(() => Details = null);
        PlayVideoTileCommand = new RelayCommand<GalleryTileViewModel>(tile =>
        {
            if (tile?.Entry.IsVideo == true)
            {
                _videoPlayerService?.OpenVideo(tile.Entry.DisplayPath, tile.FileName, tile.Entry.DurationSeconds);
            }
        });
    }

    private readonly IVideoPlayerService? _videoPlayerService;

    public IRelayCommand<GalleryTileViewModel> PlayVideoTileCommand { get; }

    public ObservableCollection<LibraryEntryViewModel> Libraries { get; } = [];

    [ObservableProperty]
    private LibraryEntryViewModel? _selectedLibrary;

    [ObservableProperty]
    private PlacesViewLevel _currentLevel = PlacesViewLevel.Countries;

    [ObservableProperty]
    private string? _selectedCountry;

    [ObservableProperty]
    private string? _selectedCity;

    [ObservableProperty]
    private int _totalGeotaggedCount;

    [ObservableProperty]
    private int _totalCountriesCount;

    [ObservableProperty]
    private int _totalCitiesCount;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _searchFilter = string.Empty;

    [ObservableProperty]
    private GalleryDetailsViewModel? _details;

    [ObservableProperty]
    private GalleryTileViewModel? _selectedTile;

    public ObservableCollection<PlaceCardViewModel> Cards { get; } = [];

    public ObservableCollection<PlaceCardViewModel> FilteredCards { get; } = [];

    public ObservableCollection<GalleryTileViewModel> Photos { get; } = [];

    public IAsyncRelayCommand<PlaceCardViewModel> SelectCardCommand { get; }

    public IAsyncRelayCommand NavigateAllPlacesCommand { get; }

    public IAsyncRelayCommand NavigateCountryCommand { get; }

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand LoadNextPageCommand { get; }

    public IAsyncRelayCommand<GalleryTileViewModel> SelectTileCommand { get; }

    public IRelayCommand CloseDetailsCommand { get; }

    public bool IsInCountriesView => CurrentLevel == PlacesViewLevel.Countries;

    public bool IsInCitiesView => CurrentLevel == PlacesViewLevel.Cities;

    public bool IsInCityPhotosView => CurrentLevel == PlacesViewLevel.CityPhotos;

    public bool HasPhotos => Photos.Count > 0;

    partial void OnSearchFilterChanged(string value)
    {
        ApplyFilter();
    }

    partial void OnSelectedLibraryChanged(LibraryEntryViewModel? value)
    {
        if (value is not null)
        {
            _ = RefreshAsync();
        }
    }

    public async Task InitializeAsync()
    {
        try
        {
            var libs = await _libraries.GetAllAsync();
            Libraries.Clear();
            foreach (var lib in libs)
            {
                Libraries.Add(new LibraryEntryViewModel(lib, 0));
            }

            SelectedLibrary = Libraries.FirstOrDefault();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load libraries for Places.");
        }
    }

    public async Task RefreshAsync()
    {
        if (SelectedLibrary is null)
        {
            await InitializeAsync();
            if (SelectedLibrary is null)
            {
                return;
            }
        }

        IsLoading = true;
        try
        {
            var libId = SelectedLibrary.Library.Id;
            TotalGeotaggedCount = await _placesQuery.GetGeotaggedCountAsync(libId);

            var hierarchy = await _placesQuery.GetPlacesHierarchyAsync(libId);
            TotalCountriesCount = hierarchy.Count;
            TotalCitiesCount = hierarchy.Sum(h => h.Cities.Count);

            if (CurrentLevel == PlacesViewLevel.Countries)
            {
                await LoadCountriesAsync(hierarchy);
            }
            else if (CurrentLevel == PlacesViewLevel.Cities && SelectedCountry is not null)
            {
                await LoadCitiesForCountryAsync(SelectedCountry);
            }
            else if (CurrentLevel == PlacesViewLevel.CityPhotos)
            {
                await LoadPhotosAsync(reset: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to refresh places.");
        }
        finally
        {
            IsLoading = false;
        }
    }

    private async Task LoadCountriesAsync(IReadOnlyList<PlaceHierarchy>? hierarchy = null)
    {
        if (SelectedLibrary is null)
        {
            return;
        }

        CurrentLevel = PlacesViewLevel.Countries;
        NotifyLevelProperties();

        hierarchy ??= await _placesQuery.GetPlacesHierarchyAsync(SelectedLibrary.Library.Id);

        _marshal(() =>
        {
            Cards.Clear();
            foreach (var h in hierarchy)
            {
                var cover = ResolveThumbnailPath(h.CoverThumbnailRelativePath);
                Cards.Add(new PlaceCardViewModel(
                    name: h.CountryName,
                    subtitle: $"{h.Cities.Count} {(h.Cities.Count == 1 ? "city" : "cities")}",
                    photoCount: h.TotalPhotos,
                    coverPath: cover,
                    isCountry: true,
                    countryName: h.CountryName,
                    cityName: null,
                    icon: "🌍"));
            }

            ApplyFilter();
        });
    }

    private async Task LoadCitiesForCountryAsync(string countryName)
    {
        if (SelectedLibrary is null)
        {
            return;
        }

        SelectedCountry = countryName;
        SelectedCity = null;
        CurrentLevel = PlacesViewLevel.Cities;
        NotifyLevelProperties();

        var cities = await _placesQuery.GetCitiesAsync(SelectedLibrary.Library.Id, countryName);

        _marshal(() =>
        {
            Cards.Clear();
            foreach (var c in cities)
            {
                var cover = ResolveThumbnailPath(c.CoverThumbnailRelativePath);
                Cards.Add(new PlaceCardViewModel(
                    name: c.CityName ?? "Unknown City",
                    subtitle: countryName,
                    photoCount: c.PhotoCount,
                    coverPath: cover,
                    isCountry: false,
                    countryName: countryName,
                    cityName: c.CityName,
                    icon: "📍"));
            }

            ApplyFilter();
        });

        await LoadPhotosAsync(reset: true);
    }

    private async Task SelectCardAsync(PlaceCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        if (card.IsCountry)
        {
            await LoadCitiesForCountryAsync(card.CountryName);
        }
        else
        {
            SelectedCity = card.CityName;
            CurrentLevel = PlacesViewLevel.CityPhotos;
            NotifyLevelProperties();
            await LoadPhotosAsync(reset: true);
        }
    }

    private async Task NavigateAllPlacesAsync()
    {
        SelectedCountry = null;
        SelectedCity = null;
        await LoadCountriesAsync();
    }

    private async Task NavigateCountryAsync()
    {
        if (SelectedCountry is not null)
        {
            await LoadCitiesForCountryAsync(SelectedCountry);
        }
    }

    private async Task LoadPhotosAsync(bool reset)
    {
        if (SelectedLibrary is null || _loadingPage)
        {
            return;
        }

        _loadingPage = true;
        try
        {
            if (reset)
            {
                _offset = 0;
                _marshal(() => Photos.Clear());
            }

            var result = await _placesQuery.QueryPlacePhotosAsync(
                SelectedLibrary.Library.Id,
                SelectedCountry,
                SelectedCity,
                PageSize,
                _offset);

            _hasMore = result.HasMore;
            _offset += result.Entries.Count;

            _marshal(() =>
            {
                foreach (var entry in result.Entries)
                {
                    Photos.Add(new GalleryTileViewModel(entry, _thumbnailCacheRoot));
                }

                OnPropertyChanged(nameof(HasPhotos));
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load photos for place {Country}/{City}", SelectedCountry, SelectedCity);
        }
        finally
        {
            _loadingPage = false;
        }
    }

    private async Task LoadNextPageAsync()
    {
        if (_hasMore && !_loadingPage)
        {
            await LoadPhotosAsync(reset: false);
        }
    }

    private async Task SelectTileAsync(GalleryTileViewModel? tile)
    {
        SelectedTile = tile;
        if (tile is null)
        {
            Details = null;
            return;
        }

        try
        {
            GalleryEntry? entry = tile.Entry;
            if (_detailQuery is not null)
            {
                var detailEntry = await _detailQuery.FindDetailAsync(tile.MediaItemId);
                if (detailEntry is not null)
                {
                    entry = detailEntry;
                }
            }

            IReadOnlyList<Tag> tags = [];
            if (_tags is not null)
            {
                tags = await _tags.GetForMediaItemAsync(tile.MediaItemId);
            }

            Details = new GalleryDetailsViewModel(entry, tags, _thumbnailCacheRoot, _geocoder, _videoPlayerService);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load details for tile {MediaItemId}", tile.MediaItemId);
        }
    }

    private void ApplyFilter()
    {
        FilteredCards.Clear();
        var query = SearchFilter?.Trim();
        foreach (var c in Cards)
        {
            if (string.IsNullOrWhiteSpace(query) ||
                c.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (c.Subtitle?.Contains(query, StringComparison.OrdinalIgnoreCase) == true))
            {
                FilteredCards.Add(c);
            }
        }
    }

    private void NotifyLevelProperties()
    {
        OnPropertyChanged(nameof(IsInCountriesView));
        OnPropertyChanged(nameof(IsInCitiesView));
        OnPropertyChanged(nameof(IsInCityPhotosView));
    }

    private string? ResolveThumbnailPath(string? relativePath) =>
        string.IsNullOrWhiteSpace(relativePath)
            ? null
            : Path.Combine(_thumbnailCacheRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
}

/// <summary>View model for a country or city card in Places view.</summary>
public sealed class PlaceCardViewModel(
    string name,
    string? subtitle,
    int photoCount,
    string? coverPath,
    bool isCountry,
    string countryName,
    string? cityName,
    string icon)
{
    public string Name { get; } = name;
    public string? Subtitle { get; } = subtitle;
    public int PhotoCount { get; } = photoCount;
    public string? CoverPath { get; } = coverPath;
    public bool IsCountry { get; } = isCountry;
    public string CountryName { get; } = countryName;
    public string? CityName { get; } = cityName;
    public string Icon { get; } = icon;

    public string PhotoCountFormatted => $"{PhotoCount:N0} {(PhotoCount == 1 ? "photo" : "photos")}";
}
