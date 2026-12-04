using PictureOrganizer.App.Services;
using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Gallery;
using Xunit;

namespace PictureOrganizer.App.Tests;

public sealed class AlbumsViewModelTests
{
    private readonly FakeGalleryQuery _gallery = new();

    private readonly InMemoryAlbumRepository _albums = new();

    public AlbumsViewModelTests()
    {
        // Album membership and gallery projections model the same catalog rows.
        _albums.ItemRemoved += (albumId, itemId) => _gallery.RemoveAlbumItem(albumId, itemId);
    }

    private static GalleryEntry EntryFor(long id) => new(
        MediaItemId: id,
        LibraryId: 1,
        FileName: $"img{id}.jpg",
        DisplayPath: $@"C:\anywhere\img{id}.jpg",
        DirectoryPath: @"C:\anywhere",
        Extension: ".jpg",
        DateTakenUtc: null,
        WidthPx: null,
        HeightPx: null,
        Orientation: 1,
        CameraMake: null,
        CameraModel: null,
        GridThumbnailRelativePath: null);

    [Fact]
    public async Task Creating_album_persists_and_refreshes_list()
    {
        var vm = CreateViewModel();
        await vm.LoadAlbumsAsync();

        vm.NewAlbumName = "Vacation";
        await vm.CreateAlbumCommand.ExecuteAsync(null);

        Assert.Single(vm.Albums);
        Assert.Equal("Vacation", vm.Albums[0].Name);
        Assert.Equal(string.Empty, vm.NewAlbumName); // Input cleared.
    }

    [Fact]
    public async Task Duplicate_album_name_reports_instead_of_throwing()
    {
        var vm = CreateViewModel();
        await _albums.CreateAsync("Trips");
        await vm.LoadAlbumsAsync(); // Existing album visible before the attempt.

        vm.NewAlbumName = "trips"; // Case-insensitive duplicate.
        await vm.CreateAlbumCommand.ExecuteAsync(null);

        Assert.Single(vm.Albums);
        Assert.Contains("already exists", vm.StatusMessage);
    }

    [Fact]
    public async Task Empty_name_is_rejected_with_guidance()
    {
        var vm = CreateViewModel();

        await vm.CreateAlbumCommand.ExecuteAsync(null);

        Assert.Empty(vm.Albums);
        Assert.Contains("Enter a name", vm.StatusMessage);
    }

    [Fact]
    public async Task Selecting_album_loads_its_members_as_tiles()
    {
        var album = await _albums.CreateAsync("Family");
        _gallery.SeedAlbum(album.Id, EntryFor(11), EntryFor(12), EntryFor(13));

        var vm = CreateViewModel();
        await vm.LoadAlbumsAsync();
        vm.SelectedAlbum = vm.Albums[0];
        await Task.Yield(); // Page load completes synchronously against fakes.

        Assert.Equal(3, vm.TotalCount);
        Assert.Equal([3], vm.Rows.Select(row => row.Tiles.Count)); // Default 6 columns → one row.

        // Scrolling past exhaustion must not fetch again.
        vm.OnScrolledNearBottom();
        await Task.Yield();
        Assert.Equal(3, vm.Rows.Sum(row => row.Tiles.Count));
    }

    [Fact]
    public async Task Removing_member_updates_rows_and_counts()
    {
        var album = await _albums.CreateAsync("Family");
        // Membership goes through the repository (as production does); projections mirror it.
        await _albums.AddItemAsync(album.Id, 21);
        await _albums.AddItemAsync(album.Id, 22);
        _gallery.SeedAlbum(album.Id, EntryFor(21), EntryFor(22));

        var vm = CreateViewModel();
        await vm.LoadAlbumsAsync();
        vm.SelectedAlbum = vm.Albums[0];
        await Task.Yield();

        var tile = vm.Rows[0].Tiles[0];
        vm.SelectTileCommand.Execute(tile);
        await vm.RemoveFromAlbumCommand.ExecuteAsync(tile);
        await Task.Yield();

        Assert.Single(vm.Rows[0].Tiles);
        Assert.Equal(1, vm.Albums[0].ItemCount);

        // Removing the same item twice reports a failure message instead of throwing.
        await vm.RemoveFromAlbumCommand.ExecuteAsync(tile);
        Assert.Contains("Could not remove from album", vm.StatusMessage);
    }

    [Fact]
    public async Task Deleting_album_clears_selection_and_rows()
    {
        var album = await _albums.CreateAsync("Temp");
        _gallery.SeedAlbum(album.Id, EntryFor(31));
        var other = await _albums.CreateAsync("Keeper");

        var vm = CreateViewModel();
        await vm.LoadAlbumsAsync();
        vm.SelectedAlbum = vm.Albums.First(a => a.Id == album.Id);
        await Task.Yield();
        Assert.Single(vm.Rows);

        await vm.DeleteAlbumCommand.ExecuteAsync(null);

        Assert.Null(vm.SelectedAlbum);
        Assert.Empty(vm.Rows);
        Assert.Single(vm.Albums);
        Assert.Equal(other.Id, vm.Albums[0].Id);
        Assert.Contains("Files were not touched", vm.StatusMessage);
    }

    [Fact]
    public async Task Detecting_events_populates_suggested_albums()
    {
        var lib = await _libraries.CreateAsync(new PictureOrganizer.Core.Entities.Library(0, "Photos", @"C:\Photos", @"C:\Photos", DateTimeOffset.UtcNow));
        var baseDate = new DateTimeOffset(2024, 7, 15, 10, 0, 0, TimeSpan.Zero);
        for (var i = 1; i <= 5; i++)
        {
            await _mediaItems.AddAsync(new PictureOrganizer.Core.Entities.MediaItem(
                Id: i,
                LibraryId: lib.Id,
                NormalizedPath: $"p{i}.jpg",
                DisplayPath: $@"C:\Photos\p{i}.jpg",
                DirectoryPath: @"C:\Photos",
                FileName: $"p{i}.jpg",
                Extension: ".jpg",
                FileSizeBytes: 1024,
                LastWriteTimeUtc: baseDate.AddHours(i),
                DateAddedUtc: baseDate,
                Status: PictureOrganizer.Core.Entities.MediaItemStatus.Present));
        }

        var vm = CreateViewModelWithClustering();
        await vm.DetectEventsCommand.ExecuteAsync(null);

        Assert.True(vm.HasSuggestedAlbums);
        Assert.Single(vm.SuggestedAlbums);
        Assert.Equal(5, vm.SuggestedAlbums[0].PhotoCount);
        Assert.Contains("July 15, 2024", vm.SuggestedAlbums[0].Title);
    }

    [Fact]
    public async Task Creating_suggested_album_creates_album_with_items_and_removes_from_suggestions()
    {
        var lib = await _libraries.CreateAsync(new PictureOrganizer.Core.Entities.Library(0, "Photos", @"C:\Photos", @"C:\Photos", DateTimeOffset.UtcNow));
        var baseDate = new DateTimeOffset(2024, 8, 20, 10, 0, 0, TimeSpan.Zero);
        for (var i = 1; i <= 5; i++)
        {
            await _mediaItems.AddAsync(new PictureOrganizer.Core.Entities.MediaItem(
                Id: i,
                LibraryId: lib.Id,
                NormalizedPath: $"p{i}.jpg",
                DisplayPath: $@"C:\Photos\p{i}.jpg",
                DirectoryPath: @"C:\Photos",
                FileName: $"p{i}.jpg",
                Extension: ".jpg",
                FileSizeBytes: 1024,
                LastWriteTimeUtc: baseDate.AddHours(i),
                DateAddedUtc: baseDate,
                Status: PictureOrganizer.Core.Entities.MediaItemStatus.Present));
        }

        var vm = CreateViewModelWithClustering();
        await vm.DetectEventsCommand.ExecuteAsync(null);

        Assert.Single(vm.SuggestedAlbums);
        var suggestion = vm.SuggestedAlbums[0];

        await vm.CreateSuggestedAlbumCommand.ExecuteAsync(suggestion);

        Assert.Empty(vm.SuggestedAlbums);
        Assert.False(vm.HasSuggestedAlbums);
        Assert.Single(vm.Albums);
        Assert.Equal(suggestion.Title, vm.Albums[0].Name);
        Assert.Equal(5, vm.Albums[0].ItemCount);
    }

    [Fact]
    public async Task Dismissing_suggested_album_removes_it_from_list()
    {
        var lib = await _libraries.CreateAsync(new PictureOrganizer.Core.Entities.Library(0, "Photos", @"C:\Photos", @"C:\Photos", DateTimeOffset.UtcNow));
        var baseDate = new DateTimeOffset(2024, 9, 1, 10, 0, 0, TimeSpan.Zero);
        for (var i = 1; i <= 5; i++)
        {
            await _mediaItems.AddAsync(new PictureOrganizer.Core.Entities.MediaItem(
                Id: i,
                LibraryId: lib.Id,
                NormalizedPath: $"p{i}.jpg",
                DisplayPath: $@"C:\Photos\p{i}.jpg",
                DirectoryPath: @"C:\Photos",
                FileName: $"p{i}.jpg",
                Extension: ".jpg",
                FileSizeBytes: 1024,
                LastWriteTimeUtc: baseDate.AddHours(i),
                DateAddedUtc: baseDate,
                Status: PictureOrganizer.Core.Entities.MediaItemStatus.Present));
        }

        var vm = CreateViewModelWithClustering();
        await vm.DetectEventsCommand.ExecuteAsync(null);

        Assert.Single(vm.SuggestedAlbums);
        vm.DismissSuggestedAlbumCommand.Execute(vm.SuggestedAlbums[0]);

        Assert.Empty(vm.SuggestedAlbums);
        Assert.False(vm.HasSuggestedAlbums);
    }

    [Fact]
    public async Task Creating_smart_album_persists_and_sets_selected_album()
    {
        var vm = CreateViewModel();
        await vm.LoadAlbumsAsync();

        vm.ToggleSmartAlbumCreatorCommand.Execute(null);
        Assert.True(vm.IsCreatingSmartAlbum);

        vm.SmartAlbumName = "5-Star Favorites";
        vm.SmartFavoritesOnly = true;
        vm.SmartMinRating = 5;

        await vm.CreateSmartAlbumCommand.ExecuteAsync(null);

        Assert.False(vm.IsCreatingSmartAlbum);
        Assert.Single(vm.Albums);
        Assert.True(vm.Albums[0].IsSmart);
        Assert.Equal("5-Star Favorites", vm.Albums[0].Name);
        Assert.NotNull(vm.SelectedAlbum);
        Assert.Equal(vm.Albums[0].Id, vm.SelectedAlbum.Id);
        Assert.True(vm.IsSelectedAlbumSmart);
        Assert.False(vm.CanRemoveFromSelectedAlbum);
    }

    [Fact]
    public async Task Smart_album_selection_disables_remove_from_album_command()
    {
        var smart = await _albums.CreateSmartAlbumAsync("Favorites", new PictureOrganizer.Core.Entities.SmartAlbumCriteria { FavoritesOnly = true });
        var vm = CreateViewModel();
        await vm.LoadAlbumsAsync();

        vm.SelectedAlbum = vm.Albums.First(a => a.Id == smart.Id);

        Assert.True(vm.IsSelectedAlbumSmart);
        Assert.False(vm.CanRemoveFromSelectedAlbum);
        Assert.False(vm.RemoveFromAlbumCommand.CanExecute(new GalleryTileViewModel(EntryFor(1), @"C:\fake")));
    }

    [Fact]
    public async Task Saving_suggested_smart_album_creates_smart_album_and_updates_selection()
    {
        var vm = CreateViewModel();
        await vm.LoadAlbumsAsync();

        var suggestion = CreateSuggestion(
            title: "Best of 2024",
            category: "Best Of",
            photoCount: 15,
            smartCriteria: new PictureOrganizer.Core.Entities.SmartAlbumCriteria { MinRating = 4, FavoritesOnly = true });

        vm.SuggestedAlbums.Add(suggestion);
        vm.FilteredSuggestedAlbums.Add(suggestion);
        vm.HasSuggestedAlbums = true;

        await vm.SaveSuggestedAsSmartAlbumCommand.ExecuteAsync(suggestion);

        Assert.Empty(vm.SuggestedAlbums);
        Assert.Empty(vm.FilteredSuggestedAlbums);
        Assert.False(vm.HasSuggestedAlbums);
        Assert.Single(vm.Albums);
        Assert.True(vm.Albums[0].IsSmart);
        Assert.Equal("Best of 2024", vm.Albums[0].Name);
        Assert.NotNull(vm.SelectedAlbum);
        Assert.Equal(vm.Albums[0].Id, vm.SelectedAlbum.Id);
    }

    [Fact]
    public void Category_filtering_updates_filtered_suggested_albums()
    {
        var vm = CreateViewModel();

        var trip = CreateSuggestion("Summer Trip", "Trip");
        var outing = CreateSuggestion("Park Walk", "Outing");
        var person = CreateSuggestion("Photos with Alice", "People");
        var bestOf = CreateSuggestion("Best of 2024", "Best Of");
        var holiday = CreateSuggestion("Christmas 2024", "Holiday");

        vm.SuggestedAlbums.Add(trip);
        vm.SuggestedAlbums.Add(outing);
        vm.SuggestedAlbums.Add(person);
        vm.SuggestedAlbums.Add(bestOf);
        vm.SuggestedAlbums.Add(holiday);

        vm.SelectedCategoryFilter = "Trips";
        Assert.Single(vm.FilteredSuggestedAlbums);
        Assert.Equal("Summer Trip", vm.FilteredSuggestedAlbums[0].Title);

        vm.SelectedCategoryFilter = "All";
        Assert.Equal(5, vm.FilteredSuggestedAlbums.Count);

        vm.SelectedCategoryFilter = "Outings";
        Assert.Single(vm.FilteredSuggestedAlbums);
        Assert.Equal("Park Walk", vm.FilteredSuggestedAlbums[0].Title);

        vm.SelectedCategoryFilter = "People";
        Assert.Single(vm.FilteredSuggestedAlbums);
        Assert.Equal("Photos with Alice", vm.FilteredSuggestedAlbums[0].Title);

        vm.SelectedCategoryFilter = "Best Of";
        Assert.Single(vm.FilteredSuggestedAlbums);
        Assert.Equal("Best of 2024", vm.FilteredSuggestedAlbums[0].Title);

        vm.SelectedCategoryFilter = "Holidays & Seasons";
        Assert.Single(vm.FilteredSuggestedAlbums);
        Assert.Equal("Christmas 2024", vm.FilteredSuggestedAlbums[0].Title);
    }

    private static SuggestedAlbumViewModel CreateSuggestion(
        string title,
        string category,
        int photoCount = 5,
        PictureOrganizer.Core.Entities.SmartAlbumCriteria? smartCriteria = null)
    {
        var now = DateTimeOffset.UtcNow;
        var cluster = new PictureOrganizer.Core.Entities.EventCluster(
            SuggestedTitle: title,
            StartDateUtc: now,
            EndDateUtc: now,
            PhotoCount: photoCount,
            MediaItemIds: [1, 2, 3],
            CoverMediaItemId: 1,
            CoverThumbnailRelativePath: null,
            Category: category,
            Subtitle: $"{photoCount} photos",
            SmartCriteria: smartCriteria);
        return new SuggestedAlbumViewModel(cluster, @"C:\thumbnails");
    }

    [Fact]
    public void Smart_album_creator_toggle_and_cancel_resets_form()
    {
        var vm = CreateViewModel();
        Assert.False(vm.IsCreatingSmartAlbum);

        vm.ToggleSmartAlbumCreatorCommand.Execute(null);
        Assert.True(vm.IsCreatingSmartAlbum);

        vm.CancelSmartAlbumCreatorCommand.Execute(null);
        Assert.False(vm.IsCreatingSmartAlbum);
    }

    [Fact]
    public async Task Importing_folder_albums_populates_albums_and_updates_status()
    {
        _albums.PendingFolderAlbums.Add(("Summer in Italy", [101, 102]));
        _albums.PendingFolderAlbums.Add(("Ardennen Weekend", [103]));

        var vm = CreateViewModel();
        await vm.ImportFolderAlbumsCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Albums.Count);
        Assert.Contains("2 created", vm.StatusMessage);
        Assert.Contains("3 pictures linked", vm.StatusMessage);

        // Second execution reports already up to date
        await vm.ImportFolderAlbumsCommand.ExecuteAsync(null);
        Assert.Contains("already up to date", vm.StatusMessage);
    }

    private readonly InMemoryLibraryRepository _libraries = new();
    private readonly InMemoryMediaItemRepository _mediaItems = new();
    private readonly PictureOrganizer.Infrastructure.Clustering.DateTimeEventClusterer _clusterer = new();

    private AlbumsViewModel CreateViewModel() => new(
        _albums,
        _gallery,
        new FakeApplicationPaths(),
        Microsoft.Extensions.Logging.Abstractions.NullLogger<AlbumsViewModel>.Instance);

    private AlbumsViewModel CreateViewModelWithClustering() => new(
        _albums,
        _gallery,
        new FakeApplicationPaths(),
        Microsoft.Extensions.Logging.Abstractions.NullLogger<AlbumsViewModel>.Instance,
        uiMarshal: null,
        libraryRepository: _libraries,
        mediaItemRepository: _mediaItems,
        thumbnailRepository: null,
        eventClusterer: _clusterer);
}
