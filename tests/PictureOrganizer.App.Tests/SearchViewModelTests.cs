using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Gallery;
using Xunit;

namespace PictureOrganizer.App.Tests;

/// <summary>
/// Search page behavior (ADR 0012): filter changes re-run immediately, text applies on
/// command, filters flow through to the query untouched, and paging resets per run.
/// </summary>
public sealed class SearchViewModelTests
{
    private readonly FakeSearchQuery _search = new();

    private readonly FakeSemanticIndexer _semanticIndexer = new();

    private readonly FakeGalleryQuery _details = new();

    private readonly InMemoryLibraryRepository _libraries = new();

    private readonly InMemoryMediaItemRepository _mediaItems = new();

    private readonly InMemoryTagRepository _tags = new();

    private readonly InMemoryAlbumRepository _albums = new();

    public SearchViewModelTests()
    {
        _mediaItems.ItemMutated += item => _details.ObserveItemMutation(item);
    }

    [Fact]
    public async Task Selecting_a_library_loads_page_one_and_tag_filters()
    {
        var library = await MakeLibraryAsync();
        SeedEntries(library.Id, 3);
        await _tags.CreateAsync("Family");

        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        await SettleAsync(vm);

        Assert.Single(vm.Rows);
        Assert.Equal(3, vm.TotalCount);
        Assert.Equal("Family", vm.TagFilters.Single().Name);
        Assert.Null(vm.SelectedTagFilter);
    }

    [Fact]
    public async Task Text_search_applies_on_command_and_resets_paging()
    {
        var library = await MakeLibraryAsync();
        SeedEntries(library.Id, 6, name: i => (i <= 2 ? "beach" : "city") + $"-{i:00}.jpg");

        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        await SettleAsync(vm);

        vm.SearchText = "beach";
        vm.RunSearchCommand.Execute(null);
        await SettleAsync(vm);

        Assert.Equal(2, vm.TotalCount);
        Assert.All(vm.Rows.SelectMany(row => row.Tiles), tile => Assert.StartsWith("beach", tile.FileName));
        var request = _search.Requests[^1];
        Assert.Equal("beach", request.Query);
        Assert.Equal(0, request.Offset); // Paging restarted.
    }

    [Fact]
    public async Task Toggled_filters_rerun_immediately_and_reach_the_query()
    {
        var library = await MakeLibraryAsync();
        SeedEntries(library.Id, 4);

        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        await SettleAsync(vm);
        var requestsBefore = _search.Requests.Count;

        vm.FavoritesOnly = true;
        await SettleAsync(vm);

        Assert.Equal(requestsBefore + 1, _search.Requests.Count);
        Assert.True(_search.Requests[^1].FavoritesOnly);
    }

    [Fact]
    public async Task Rating_placeholder_zero_is_ignored_but_real_values_flow_through()
    {
        var library = await MakeLibraryAsync();
        SeedEntries(library.Id, 2);

        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        await SettleAsync(vm);
        var baseline = _search.Requests.Count;

        vm.MinRatingChoice = 0; // "Any rating" placeholder — no re-run.
        await SettleAsync(vm);
        Assert.Equal(baseline, _search.Requests.Count);

        vm.MinRatingChoice = 4;
        await SettleAsync(vm);
        Assert.Equal(baseline + 1, _search.Requests.Count);
        Assert.Equal(4, _search.Requests[^1].MinRating);
    }

    [Fact]
    public async Task Tag_filter_selection_flows_to_the_query()
    {
        var library = await MakeLibraryAsync();
        SeedEntries(library.Id, 2);
        var tag = await _tags.CreateAsync("Keepers");

        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        await SettleAsync(vm);

        vm.SelectedTagFilter = tag;
        await SettleAsync(vm);

        Assert.Equal(tag.Id, _search.Requests[^1].TagId);
    }

    [Fact]
    public async Task Empty_libraries_show_guidance_instead_of_querying()
    {
        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();

        Assert.Empty(vm.Rows);
        Assert.Empty(_search.Requests);
        Assert.Contains("Add and scan a library", vm.StatusMessage);
    }

    [Fact]
    public async Task Scrolling_loads_next_page_until_exhausted()
    {
        var library = await MakeLibraryAsync();
        SeedEntries(library.Id, 450);

        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        await SettleAsync(vm);

        for (var attempt = 0; attempt < 5 && vm.Rows.SelectMany(row => row.Tiles).Count() < 450; attempt++)
        {
            vm.OnScrolledNearBottom();
            await SettleAsync(vm);
        }

        Assert.Equal(450, vm.Rows.SelectMany(row => row.Tiles).Count());
        Assert.Contains("450", vm.StatusMessage);
    }

    private SearchViewModel CreateViewModel() => new(
        _search,
        _semanticIndexer,
        _details,
        _libraries,
        _mediaItems,
        _tags,
        _albums,
        new FakeApplicationPaths(),
        Microsoft.Extensions.Logging.Abstractions.NullLogger<SearchViewModel>.Instance);

    /// <summary>Drains fire-and-forget continuations; fakes complete synchronously.</summary>
    private static async Task SettleAsync(SearchViewModel vm)
    {
        await Task.Yield();
        await Task.Yield();
    }

    private async Task<Library> MakeLibraryAsync()
    {
        return await _libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Photos",
            RootPath: @"C:\photos",
            NormalizedRootPath: CatalogPaths.Normalize(@"C:\photos"),
            CreatedAtUtc: DateTimeOffset.UtcNow));
    }

    private void SeedEntries(long libraryId, int count, Func<int, string>? name = null)
    {
        var entries = Enumerable.Range(1, count).Select(i =>
        {
            var fileName = name?.Invoke(i) ?? $"img{i:00}.jpg";
            return new GalleryEntry(
                MediaItemId: i,
                LibraryId: libraryId,
                FileName: fileName,
                DisplayPath: @"C:\photos\" + fileName,
                DirectoryPath: @"C:\photos",
                Extension: ".jpg",
                DateTakenUtc: null,
                WidthPx: null,
                HeightPx: null,
                Orientation: 1,
                CameraMake: null,
                CameraModel: null,
                GridThumbnailRelativePath: null);
        }).ToArray();
        _search.Seed(libraryId, entries);
    }
}

// ---- Semantic mode (ADR 0017) ----

public sealed class SearchSemanticTests
{
    private sealed class Fixture
    {
        public FakeSearchQuery Search { get; } = new();

        public FakeSemanticIndexer Indexer { get; } = new();

        public FakeGalleryQuery Details { get; } = new();

        public InMemoryLibraryRepository Libraries { get; } = new();

        public InMemoryMediaItemRepository MediaItems { get; } = new();

        public InMemoryTagRepository Tags { get; } = new();

        public InMemoryAlbumRepository Albums { get; } = new();

        public Fixture()
        {
            MediaItems.ItemMutated += item => Details.ObserveItemMutation(item);
            Libraries.CreateAsync(new Library(
                Id: 0,
                Name: "Photos",
                RootPath: @"C:\photos",
                NormalizedRootPath: CatalogPaths.Normalize(@"C:\photos"),
                CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();
        }

        public async Task<SearchViewModel> CreateReadyAsync()
        {
            var vm = new SearchViewModel(
                Search,
                Indexer,
                Details,
                Libraries,
                MediaItems,
                Tags,
                Albums,
                new FakeApplicationPaths(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<SearchViewModel>.Instance);
            await vm.LoadLibrariesAsync();
            vm.SelectedLibrary = vm.Libraries[0];
            return vm;
        }
    }

    [Fact]
    public async Task Ai_mode_search_indexes_first_then_queries_with_semantic_text()
    {
        var fixture = new Fixture();
        var vm = await fixture.CreateReadyAsync();

        vm.SemanticMode = true;
        vm.SemanticText = "dog on the beach";
        var requestsBefore = fixture.Search.Requests.Count;
        vm.RunSearchCommand.Execute(null);
        await Settle(vm);

        Assert.Equal(1, fixture.Indexer.Calls);
        var semanticRequest = fixture.Search.Requests[^1]; // The AI-mode query, after any initial load.
        Assert.Equal("dog on the beach", semanticRequest.SemanticText);
        Assert.Equal(vm.SelectedLibrary!.Library.Id, semanticRequest.LibraryId);
        Assert.Contains("matching your search", vm.StatusMessage);
    }

    [Fact]
    public async Task Missing_model_shows_setup_guidance_and_skips_the_query()
    {
        var fixture = new Fixture();
        fixture.Indexer.ResultToReturn = new SemanticIndexResult(0, 0, 0, "model pack folder not found");
        var vm = await fixture.CreateReadyAsync();

        var requestsBefore = fixture.Search.Requests.Count;
        vm.SemanticMode = true;
        vm.SemanticText = "sunset";
        vm.RunSearchCommand.Execute(null);
        await Settle(vm);

        Assert.Equal(requestsBefore, fixture.Search.Requests.Count); // No AI query was issued.
        Assert.Contains("model pack", vm.StatusMessage);
        Assert.Contains("0016", vm.StatusMessage); // Points at setup docs.
    }

    [Fact]
    public async Task Structured_mode_does_not_touch_the_indexer()
    {
        var fixture = new Fixture();
        var vm = await fixture.CreateReadyAsync();

        vm.SearchText = "IMG";
        vm.RunSearchCommand.Execute(null);
        await Settle(vm);

        Assert.Equal(0, fixture.Indexer.Calls);
        var lastRequest = fixture.Search.Requests[^1];
        Assert.Null(lastRequest.SemanticText);
        Assert.Equal("IMG", lastRequest.Query);
    }

    [Fact]
    public async Task Toggling_ai_mode_alone_does_not_rerun()
    {
        var fixture = new Fixture();
        var vm = await fixture.CreateReadyAsync();

        var requestsBefore = fixture.Search.Requests.Count;
        vm.SemanticMode = true;
        vm.SemanticText = "anything";
        await Task.Delay(60);

        Assert.Equal(requestsBefore, fixture.Search.Requests.Count); // Explicit Enter/button still required.
        Assert.Equal(0, fixture.Indexer.Calls);
    }

    [Fact]
    public async Task Save_search_as_smart_album_persists_criteria_and_reports_status()
    {
        var fixture = new Fixture();
        var vm = await fixture.CreateReadyAsync();

        vm.SearchText = "sunset";
        vm.FavoritesOnly = true;
        vm.MinRatingChoice = 4;

        await vm.SaveSearchAsSmartAlbumCommand.ExecuteAsync(null);

        var summaries = await fixture.Albums.GetAllSummariesAsync();
        Assert.Single(summaries);
        var smart = summaries[0];
        Assert.True(smart.IsSmart);
        Assert.Equal("Search: sunset", smart.Name);
        Assert.NotNull(smart.CriteriaJson);
        Assert.Contains("sunset", smart.CriteriaJson);
        Assert.Contains("Saved smart album 'Search: sunset'", vm.StatusMessage);
    }

    private static async Task Settle(SearchViewModel vm)
    {
        for (var i = 0; i < 12; i++)
        {
            await Task.Delay(20);
            if (!vm.StatusMessage.Contains("Preparing") && !vm.StatusMessage.Contains("Building AI"))
            {
                break;
            }
        }

        await Task.Delay(60);
    }
}
