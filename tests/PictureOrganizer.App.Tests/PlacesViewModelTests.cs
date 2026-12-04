using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Gallery;
using PictureOrganizer.Core.Places;
using Xunit;

namespace PictureOrganizer.App.Tests;

public sealed class PlacesViewModelTests
{
    private readonly FakePlacesQuery _placesQuery = new();
    private readonly InMemoryLibraryRepository _libraries = new();

    [Fact]
    public async Task Initialize_and_Refresh_populates_countries_and_counts()
    {
        var lib = await _libraries.CreateAsync(new Library(1, "Photos", @"C:\Photos", "c:/photos", DateTimeOffset.UtcNow));
        _placesQuery.GeotaggedCount = 15;
        _placesQuery.Hierarchy =
        [
            new PlaceHierarchy("Japan", [new PlaceSummary("Japan", "Tokyo", 10, null)], 10, null),
            new PlaceHierarchy("France", [new PlaceSummary("France", "Paris", 5, null)], 5, null)
        ];

        var vm = CreateViewModel();
        await vm.InitializeAsync();
        await vm.RefreshAsync();

        Assert.Equal(15, vm.TotalGeotaggedCount);
        Assert.Equal(2, vm.TotalCountriesCount);
        Assert.Equal(2, vm.TotalCitiesCount);
        Assert.True(vm.IsInCountriesView);
        Assert.Equal(2, vm.Cards.Count);
        Assert.Equal("Japan", vm.Cards[0].Name);
    }

    [Fact]
    public async Task Selecting_country_card_navigates_to_cities_level()
    {
        var lib = await _libraries.CreateAsync(new Library(1, "Photos", @"C:\Photos", "c:/photos", DateTimeOffset.UtcNow));
        _placesQuery.Hierarchy =
        [
            new PlaceHierarchy("Japan", [
                new PlaceSummary("Japan", "Tokyo", 6, null),
                new PlaceSummary("Japan", "Kyoto", 4, null)
            ], 10, null)
        ];
        _placesQuery.CitiesByCountry["Japan"] =
        [
            new PlaceSummary("Japan", "Tokyo", 6, null),
            new PlaceSummary("Japan", "Kyoto", 4, null)
        ];

        var vm = CreateViewModel();
        await vm.InitializeAsync();
        await vm.RefreshAsync();

        var countryCard = vm.Cards[0];
        await vm.SelectCardCommand.ExecuteAsync(countryCard);

        Assert.True(vm.IsInCitiesView);
        Assert.Equal("Japan", vm.SelectedCountry);
        Assert.Equal(2, vm.Cards.Count);
        Assert.Equal("Tokyo", vm.Cards[0].Name);

        // Navigate back to all places
        await vm.NavigateAllPlacesCommand.ExecuteAsync(null);
        Assert.True(vm.IsInCountriesView);
        Assert.Null(vm.SelectedCountry);
    }

    [Fact]
    public async Task SearchFilter_filters_place_cards()
    {
        var lib = await _libraries.CreateAsync(new Library(1, "Photos", @"C:\Photos", "c:/photos", DateTimeOffset.UtcNow));
        _placesQuery.Hierarchy =
        [
            new PlaceHierarchy("Japan", [], 10, null),
            new PlaceHierarchy("Germany", [], 8, null),
            new PlaceHierarchy("France", [], 5, null)
        ];

        var vm = CreateViewModel();
        await vm.InitializeAsync();
        await vm.RefreshAsync();

        Assert.Equal(3, vm.FilteredCards.Count);

        vm.SearchFilter = "Ger";
        Assert.Single(vm.FilteredCards);
        Assert.Equal("Germany", vm.FilteredCards[0].Name);

        vm.SearchFilter = string.Empty;
        Assert.Equal(3, vm.FilteredCards.Count);
    }

    private PlacesViewModel CreateViewModel() =>
        new(
            _placesQuery,
            _libraries,
            new FakeApplicationPaths(),
            new Microsoft.Extensions.Logging.Abstractions.NullLogger<PlacesViewModel>());

    private sealed class FakePlacesQuery : IPlacesQuery
    {
        public int GeotaggedCount { get; set; }
        public IReadOnlyList<PlaceHierarchy> Hierarchy { get; set; } = [];
        public Dictionary<string, IReadOnlyList<PlaceSummary>> CitiesByCountry { get; } = [];

        public Task<IReadOnlyList<PlaceHierarchy>> GetPlacesHierarchyAsync(long libraryId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Hierarchy);

        public Task<IReadOnlyList<PlaceSummary>> GetCountriesAsync(long libraryId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PlaceSummary>>(Hierarchy.Select(h => new PlaceSummary(h.CountryName, null, h.TotalPhotos, h.CoverThumbnailRelativePath)).ToList());

        public Task<IReadOnlyList<PlaceSummary>> GetCitiesAsync(long libraryId, string countryName, CancellationToken cancellationToken = default) =>
            Task.FromResult(CitiesByCountry.TryGetValue(countryName, out var cities) ? cities : (IReadOnlyList<PlaceSummary>)[]);

        public Task<GalleryPageResult> QueryPlacePhotosAsync(long libraryId, string? countryName, string? cityName, int limit, int offset, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GalleryPageResult([], 0, false));

        public Task<int> GetGeotaggedCountAsync(long libraryId, CancellationToken cancellationToken = default) =>
            Task.FromResult(GeotaggedCount);
    }
}
