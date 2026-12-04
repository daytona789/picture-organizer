using PictureOrganizer.App.Services;
using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Gallery;
using Xunit;

namespace PictureOrganizer.App.Tests;

public sealed class GalleryViewModelTests
{
    private readonly FakeGalleryQuery _gallery = new();
    private readonly InMemoryLibraryRepository _libraries = new();

    [Fact]
    public async Task Loading_libraries_selects_first_library_and_opens_first_page()
    {
        var library = await SeedLibraryAsync("Trip", 5);

        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();

        Assert.Equal(library.Id, vm.SelectedLibrary?.Library.Id);
        Assert.Single(vm.Rows);
        Assert.Equal(5, vm.TotalCount);
        Assert.Equal(5, vm.Rows[0].Tiles.Count); // Default 6 columns fit all five tiles in one row.
        Assert.Contains("5", vm.StatusMessage);
    }

    [Fact]
    public async Task Empty_catalog_shows_guidance_instead_of_rows()
    {
        await _libraries.CreateAsync(MakeLibrary("Nothing"));

        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();

        Assert.Empty(vm.Rows);
        Assert.Equal(0, vm.TotalCount);
    }

    [Fact]
    public async Task Scrolling_loads_pages_until_exhausted_then_stops_fetching()
    {
        var library = await SeedLibraryAsync("Big", 450);

        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        Assert.Equal(200, vm.Rows.Sum(row => row.Tiles.Count));

        vm.OnScrolledNearBottom();
        await Task.Yield(); // Let the fire-and-forget load complete deterministically.
        Assert.Equal(400, CountTiles(vm));

        vm.OnScrolledNearBottom();
        await Task.Yield();
        Assert.Equal(450, CountTiles(vm));

        // Exhausted: further scroll events must not trigger another query.
        vm.OnScrolledNearBottom();
        await Task.Yield();
        Assert.Equal(450, CountTiles(vm));

        // Initial load + two scroll-triggered pages; nothing after exhaustion.
        Assert.Equal(3, _gallery.PageRequests);
        Assert.Equal(library.Id, vm.SelectedLibrary?.Library.Id);
    }

    [Fact]
    public async Task Changing_columns_rechunks_existing_tiles()
    {
        await SeedLibraryAsync("Chunky", 7);

        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        Assert.Equal([6, 1], vm.Rows.Select(row => row.Tiles.Count));

        vm.Columns = 3;
        Assert.Equal([3, 3, 1], vm.Rows.Select(row => row.Tiles.Count));
    }

    [Fact]
    public async Task Selecting_a_tile_loads_details_and_close_clears_them()
    {
        await SeedLibraryAsync("Details", 2);

        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        var tile = vm.Rows[0].Tiles[0];

        vm.SelectTileCommand.Execute(tile);
        await Task.Yield(); // Details load asynchronously.

        Assert.NotNull(vm.Details);
        Assert.Equal(tile.MediaItemId, vm.Details.MediaItemId);
        Assert.Equal(
            System.IO.Path.Combine(new FakeApplicationPaths().ThumbnailCacheDirectory, "01", "1-v1-Preview.jpg"),
            vm.Details.PreviewPath);
        Assert.Equal("TestCam Model Z", vm.Details.Camera);

        vm.CloseDetailsCommand.Execute(null);
        Assert.Null(vm.Details);
        Assert.Null(vm.SelectedTile);
    }

    [Fact]
    public async Task Switching_selected_library_resets_to_its_first_page()
    {
        var first = await SeedLibraryAsync("First", 4);
        var second = await SeedLibraryAsync("Second", 9);

        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        Assert.Equal(first.Id, vm.SelectedLibrary?.Library.Id);
        Assert.Equal(4, CountTiles(vm));

        vm.SelectedLibrary = vm.Libraries.First(entry => entry.Library.Id == second.Id);
        await Task.Yield();

        Assert.Equal(9, CountTiles(vm));
        Assert.Equal(9, vm.TotalCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Chunking_rejects_invalid_column_counts(int columns) =>
        Assert.Throws<ArgumentOutOfRangeException>(
            () => GalleryViewModel.ChunkIntoRows([], columns).ToList());

    [Fact]
    public void Chunking_handles_empty_and_partial_rows()
    {
        Assert.Empty(GalleryViewModel.ChunkIntoRows([], 4).ToList());

        var tiles = Enumerable.Range(0, 5)
            .Select(_ => new GalleryTileViewModel(MakeEntry(1), @"C:\thumbs"))
            .ToList();
        var rows = GalleryViewModel.ChunkIntoRows(tiles, 2).ToList();

        Assert.Equal([2, 2, 1], rows.Select(row => row.Count));
    }

    private GalleryViewModel CreateViewModel() => new(
        _gallery,
        _libraries,
        new InMemoryMediaItemRepository(),
        new InMemoryTagRepository(),
        new InMemoryAlbumRepository(),
        new FakeApplicationPaths(),
        Microsoft.Extensions.Logging.Abstractions.NullLogger<GalleryViewModel>.Instance);

    private async Task<Library> SeedLibraryAsync(string name, int imageCount)
    {
        var library = await _libraries.CreateAsync(MakeLibrary(name));
        var entries = new GalleryEntry[imageCount];
        for (var i = 1; i <= imageCount; i++)
        {
            entries[i - 1] = MakeEntry(i);
        }

        _gallery.Seed(library.Id, entries);
        return library;
    }

    private static Library MakeLibrary(string name) => new(
        Id: 0,
        Name: name,
        RootPath: @"C:\" + name,
        NormalizedRootPath: CatalogPaths.Normalize(@"C:\" + name),
        CreatedAtUtc: DateTimeOffset.UtcNow);

    private static GalleryEntry MakeEntry(long id) => new(
        MediaItemId: id,
        LibraryId: 1,
        FileName: $"img{id}.jpg",
        DisplayPath: $@"C:\anywhere\img{id}.jpg",
        DirectoryPath: @"C:\anywhere",
        Extension: ".jpg",
        DateTakenUtc: new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero),
        WidthPx: 800,
        HeightPx: 600,
        Orientation: 1,
        CameraMake: "TestCam",
        CameraModel: "Model Z",
        GridThumbnailRelativePath: $"00/{id}-v1-Grid.jpg")
    {
        PreviewThumbnailRelativePath = $"0{(id < 10 ? id : id % 10)}/{id}-v1-Preview.jpg",
    };

    private static int CountTiles(GalleryViewModel vm) => vm.Rows.Sum(row => row.Tiles.Count);

    [Fact]
    public async Task Tile_selection_updates_IsSelected_and_clears_on_deselect()
    {
        await SeedLibraryAsync("Trip", 5);
        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();

        var tile0 = vm.Rows[0].Tiles[0];
        var tile1 = vm.Rows[0].Tiles[1];

        Assert.False(tile0.IsSelected);
        Assert.False(tile1.IsSelected);

        // Select first tile
        vm.SelectTileCommand.Execute(tile0);
        Assert.True(tile0.IsSelected);
        Assert.False(tile1.IsSelected);
        Assert.Same(tile0, vm.SelectedTile);

        // Select second tile -> first should be deselected
        vm.SelectTileCommand.Execute(tile1);
        Assert.False(tile0.IsSelected);
        Assert.True(tile1.IsSelected);
        Assert.Same(tile1, vm.SelectedTile);

        // Close details -> selection cleared
        vm.CloseDetailsCommand.Execute(null);
        Assert.False(tile0.IsSelected);
        Assert.False(tile1.IsSelected);
        Assert.Null(vm.SelectedTile);
    }
}

public sealed class GalleryOrganizationTests
{
    private readonly FakeGalleryQuery _gallery = new();

    private readonly InMemoryLibraryRepository _libraries = new();

    private readonly InMemoryMediaItemRepository _mediaItems = new();

    private readonly InMemoryTagRepository _tags = new();

    private readonly InMemoryAlbumRepository _albums = new();

    public GalleryOrganizationTests()
    {
        // Both fakes model the same catalog row, like the real database would.
        _mediaItems.ItemMutated += item => _gallery.ObserveItemMutation(item);
        _albums.ItemRemoved += (albumId, itemId) => _gallery.RemoveAlbumItem(albumId, itemId);
    }

    [Fact]
    public async Task Toggling_favorite_persists_and_updates_tile_and_details()
    {
        var mediaItem = await SeedSingleImageAsync();

        var vm = await OpenDetailsOnFirstTileAsync();

        Assert.False(vm.Details?.Entry.IsFavorite);
        await vm.ToggleFavoriteCommand.ExecuteAsync(null);

        Assert.True(vm.Details?.Entry.IsFavorite);
        Assert.True(vm.Rows[0].Tiles[0].IsFavorite);

        var stored = await _mediaItems.FindByIdAsync(mediaItem.Id);
        Assert.True(stored?.IsFavorite);

        // Toggle back off.
        await vm.ToggleFavoriteCommand.ExecuteAsync(null);
        Assert.False(vm.Details?.Entry.IsFavorite);
    }

    [Fact]
    public async Task Setting_rating_updates_projection_and_rejects_out_of_range()
    {
        var mediaItem = await SeedSingleImageAsync();
        var vm = await OpenDetailsOnFirstTileAsync();

        await vm.SetRatingCommand.ExecuteAsync(4);
        Assert.Equal(4, vm.Details?.Entry.Rating);

        // Clearing goes through the rating picker convention (-1 → null).
        vm.RatingChoice = -1;
        await vm.SetRatingCommand.ExecuteAsync(null); // No-op guard path.
        Assert.Null(vm.Details?.Entry.Rating);

        var stored = await _mediaItems.FindByIdAsync(mediaItem.Id);
        Assert.Null(stored?.Rating);

        await Assert.ThrowsAnyAsync<ArgumentOutOfRangeException>(
            () => _mediaItems.SetRatingAsync(mediaItem.Id, 9));
    }

    [Fact]
    public async Task Adding_tag_creates_it_when_missing_and_assigns()
    {
        await SeedSingleImageAsync();
        var vm = await OpenDetailsOnFirstTileAsync();

        await vm.AddTagCommand.ExecuteAsync("Beach");
        Assert.Single(vm.Details?.Tags ?? []);
        Assert.Equal("Beach", vm.Details?.Tags[0].Name);
        Assert.Equal(string.Empty, vm.NewTagName); // Input cleared after apply.

        // Assigning an existing tag (case-insensitive) must not duplicate it.
        await vm.AddTagCommand.ExecuteAsync("beach");
        var assigned = Assert.Single(vm.Details?.Tags ?? []);
        Assert.Equal("Beach", assigned.Name);

        // Duplicate assignment reports a status message instead of failing.
        await vm.AddTagCommand.ExecuteAsync("Beach");
        Assert.Contains("already on this picture", vm.StatusMessage);
    }

    [Fact]
    public async Task Removing_tag_unassigns_it()
    {
        await SeedSingleImageAsync();
        var vm = await OpenDetailsOnFirstTileAsync();

        await vm.AddTagCommand.ExecuteAsync("Mountain");
        var tag = (vm.Details?.Tags ?? []).Single();

        await vm.RemoveTagCommand.ExecuteAsync(tag);
        Assert.Empty(vm.Details?.Tags ?? []);
    }

    [Fact]
    public async Task Adding_to_album_records_membership_and_reports_duplicates()
    {
        await SeedSingleImageAsync();
        var album = await _albums.CreateAsync("Summer");
        var summary = new AlbumSummary(album.Id, album.Name, 0);

        var vm = await OpenDetailsOnFirstTileAsync();
        await vm.AddToAlbumCommand.ExecuteAsync(summary);

        Assert.Contains("Added to album 'Summer'", vm.StatusMessage);
        Assert.Equal(1, _albums.AddItemCalls);

        await vm.AddToAlbumCommand.ExecuteAsync(summary);
        Assert.Contains("Already in album 'Summer'.", vm.StatusMessage);

        // Sanity: membership is queryable through the repository.
        var summaries = await _albums.GetAllSummariesAsync();
        Assert.Equal(1, summaries.Single().ItemCount);
    }

    [Fact]
    public async Task Setting_SelectedAlbumToAdd_adds_photo_to_album_and_resets()
    {
        await SeedSingleImageAsync();
        var album = await _albums.CreateAsync("Holidays");
        var summary = new AlbumSummary(album.Id, album.Name, 0);

        var vm = await OpenDetailsOnFirstTileAsync();
        vm.SelectedAlbumToAdd = summary;

        Assert.Contains("Added to album 'Holidays'", vm.StatusMessage);
        Assert.Equal(1, _albums.AddItemCalls);
        Assert.Null(vm.SelectedAlbumToAdd);
    }

    [Fact]
    public async Task AvailableAlbums_excludes_smart_albums()
    {
        await SeedSingleImageAsync();
        await _albums.CreateAsync("Manual Album");
        await _albums.CreateSmartAlbumAsync("Smart Album", new SmartAlbumCriteria { MinRating = 4 });

        var vm = await OpenDetailsOnFirstTileAsync();

        Assert.Contains(vm.AvailableAlbums, a => a.Name == "Manual Album");
        Assert.DoesNotContain(vm.AvailableAlbums, a => a.Name == "Smart Album");
    }

    private async Task<MediaItem> SeedSingleImageAsync()
    {
        var library = await _libraries.CreateAsync(MakeLibrary("Org"));
        var item = await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: library.Id,
            NormalizedPath: @"c:\org\pic.jpg",
            DisplayPath: @"C:\org\pic.jpg",
            DirectoryPath: @"C:\org",
            FileName: "pic.jpg",
            Extension: ".jpg",
            FileSizeBytes: 10,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present));

        _gallery.Seed(library.Id, MakeGalleryEntry(item.Id, library.Id));
        return item;
    }

    private async Task<GalleryViewModel> OpenDetailsOnFirstTileAsync()
    {
        var vm = new GalleryViewModel(
            _gallery,
            _libraries,
            _mediaItems,
            _tags,
            _albums,
            new FakeApplicationPaths(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<GalleryViewModel>.Instance);
        await vm.LoadLibrariesAsync();

        vm.SelectTileCommand.Execute(vm.Rows[0].Tiles[0]);
        await Task.Yield(); // Details load synchronously against in-memory fakes.
        Assert.NotNull(vm.Details);
        return vm;
    }

    private static Library MakeLibrary(string name) => new(
        Id: 0,
        Name: name,
        RootPath: @"C:\" + name,
        NormalizedRootPath: CatalogPaths.Normalize(@"C:\" + name),
        CreatedAtUtc: DateTimeOffset.UtcNow);

    private static GalleryEntry MakeGalleryEntry(long id, long libraryId) => new(
        MediaItemId: id,
        LibraryId: libraryId,
        FileName: "pic.jpg",
        DisplayPath: @"C:\org\pic.jpg",
        DirectoryPath: @"C:\org",
        Extension: ".jpg",
        DateTakenUtc: new DateTimeOffset(2024, 6, 1, 0, 0, 0, TimeSpan.Zero),
        WidthPx: 800,
        HeightPx: 600,
        Orientation: 1,
        CameraMake: null,
        CameraModel: null,
        GridThumbnailRelativePath: null)
    {
        PreviewThumbnailRelativePath = null,
    };
}

public sealed class GalleryAlbumPickerTests
{
    private readonly FakeGalleryQuery _gallery = new();

    private readonly InMemoryLibraryRepository _libraries = new();

    private readonly InMemoryMediaItemRepository _mediaItems = new();

    private readonly InMemoryTagRepository _tags = new();

    private readonly InMemoryAlbumRepository _albums = new();

    public GalleryAlbumPickerTests()
    {
        _mediaItems.ItemMutated += item => _gallery.ObserveItemMutation(item);
        _albums.ItemRemoved += (albumId, itemId) => _gallery.RemoveAlbumItem(albumId, itemId);
    }

    [Fact]
    public async Task Album_picker_reflects_albums_created_after_details_were_opened()
    {
        await SeedSingleImageAsync();
        var vm = await OpenDetailsOnFirstTileAsync();

        Assert.Empty(vm.AvailableAlbums); // Nothing existed when details opened.

        // An album is created on its own page while the gallery stays open.
        var created = await _albums.CreateAsync("Later");

        vm.SelectTileCommand.Execute(null); // Close details.
        vm.SelectTileCommand.Execute(vm.Rows[0].Tiles[0]); // Reopen.
        await Task.Yield(); // Picker reload runs against in-memory fakes.

        var album = Assert.Single(vm.AvailableAlbums);
        Assert.Equal(created.Name, album.Name);
        Assert.Equal(1, album.Id);
    }

    [Fact]
    public async Task Adding_to_album_refreshes_picker_counts_immediately()
    {
        await SeedSingleImageAsync();
        var album = await _albums.CreateAsync("Counts");
        var vm = await OpenDetailsOnFirstTileAsync();

        await vm.AddToAlbumCommand.ExecuteAsync(new AlbumSummary(album.Id, album.Name, 0));

        Assert.Equal(1, vm.AvailableAlbums.Single().ItemCount); // Not stale from before the add.
    }

    private async Task<MediaItem> SeedSingleImageAsync()
    {
        var library = await _libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Picker",
            RootPath: @"C:\picker",
            NormalizedRootPath: CatalogPaths.Normalize(@"C:\picker"),
            CreatedAtUtc: DateTimeOffset.UtcNow));
        var item = await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: library.Id,
            NormalizedPath: @"c:\picker\pic.jpg",
            DisplayPath: @"C:\picker\pic.jpg",
            DirectoryPath: @"C:\picker",
            FileName: "pic.jpg",
            Extension: ".jpg",
            FileSizeBytes: 10,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present));
        _gallery.Seed(library.Id, new GalleryEntry(
            MediaItemId: item.Id,
            LibraryId: library.Id,
            FileName: "pic.jpg",
            DisplayPath: @"C:\picker\pic.jpg",
            DirectoryPath: @"C:\picker",
            Extension: ".jpg",
            DateTakenUtc: null,
            WidthPx: null,
            HeightPx: null,
            Orientation: 1,
            CameraMake: null,
            CameraModel: null,
            GridThumbnailRelativePath: null));
        return item;
    }

    private async Task<GalleryViewModel> OpenDetailsOnFirstTileAsync()
    {
        var vm = new GalleryViewModel(
            _gallery,
            _libraries,
            _mediaItems,
            _tags,
            _albums,
            new FakeApplicationPaths(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<GalleryViewModel>.Instance);
        await vm.LoadLibrariesAsync();
        vm.SelectTileCommand.Execute(vm.Rows[0].Tiles[0]);
        await Task.Yield();
        return vm;
    }

    [Fact]
    public void GalleryTile_and_Details_expose_video_properties()
    {
        var entry = new GalleryEntry(
            MediaItemId: 42,
            LibraryId: 1,
            FileName: "vacation.mp4",
            DisplayPath: @"C:\photos\vacation.mp4",
            DirectoryPath: @"C:\photos",
            Extension: ".mp4",
            DateTakenUtc: DateTimeOffset.UtcNow,
            WidthPx: 1920,
            HeightPx: 1080,
            Orientation: 1,
            CameraMake: "GoPro",
            CameraModel: "Hero 12",
            GridThumbnailRelativePath: "thumbs/42.jpg")
        {
            DurationSeconds = 125.0
        };

        var tile = new GalleryTileViewModel(entry, @"C:\cache");
        Assert.True(tile.IsVideo);
        Assert.Equal("2:05", tile.DurationText);

        var details = new GalleryDetailsViewModel(entry, [], @"C:\cache");
        Assert.True(details.IsVideo);
        Assert.Equal("2:05", details.Duration);
    }
}
