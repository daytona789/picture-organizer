using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Gallery;
using Xunit;

namespace PictureOrganizer.App.Tests;

public sealed class BatchOperationsTests
{
    private readonly FakeGalleryQuery _gallery = new();
    private readonly InMemoryLibraryRepository _libraries = new();
    private readonly InMemoryMediaItemRepository _mediaItems = new();
    private readonly InMemoryTagRepository _tags = new();
    private readonly InMemoryAlbumRepository _albums = new();

    public BatchOperationsTests()
    {
        _mediaItems.ItemMutated += item => _gallery.ObserveItemMutation(item);
        _albums.ItemRemoved += (albumId, itemId) => _gallery.RemoveAlbumItem(albumId, itemId);
    }

    [Fact]
    public async Task MultiSelection_Toggle_SelectAll_And_ClearSelection_Work()
    {
        var library = await SeedLibraryWithItemsAsync(5);
        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();

        Assert.Equal(5, vm.Rows[0].Tiles.Count);
        var tile1 = vm.Rows[0].Tiles[0];
        var tile2 = vm.Rows[0].Tiles[1];

        // Toggle selection on tile 1
        vm.ToggleTileSelectionCommand.Execute(tile1);
        Assert.True(tile1.IsSelected);
        Assert.Single(vm.SelectedTiles);
        Assert.Equal(1, vm.SelectedCount);
        Assert.True(vm.IsMultiSelectActive);

        // Toggle selection on tile 2
        vm.ToggleTileSelectionCommand.Execute(tile2);
        Assert.True(tile2.IsSelected);
        Assert.Equal(2, vm.SelectedCount);
        Assert.True(vm.IsMultiSelectActive);

        // Toggle tile 1 off
        vm.ToggleTileSelectionCommand.Execute(tile1);
        Assert.False(tile1.IsSelected);
        Assert.Single(vm.SelectedTiles);
        Assert.Equal(1, vm.SelectedCount);

        // Select all
        vm.SelectAllCommand.Execute(null);
        Assert.Equal(5, vm.SelectedCount);
        Assert.All(vm.Rows[0].Tiles, t => Assert.True(t.IsSelected));

        // Clear selection
        vm.ClearSelectionCommand.Execute(null);
        Assert.Equal(0, vm.SelectedCount);
        Assert.Empty(vm.SelectedTiles);
        Assert.False(vm.IsMultiSelectActive);
        Assert.All(vm.Rows[0].Tiles, t => Assert.False(t.IsSelected));
    }

    [Fact]
    public async Task BatchToggleFavorite_Updates_All_Selected_Items()
    {
        var library = await SeedLibraryWithItemsAsync(3);
        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();

        // Select all 3 items (initially all non-favorite)
        vm.SelectAllCommand.Execute(null);
        Assert.True(vm.BatchToggleFavoriteCommand.CanExecute(null));

        // Batch toggle favorite: since some/all are not favorite, it marks all as favorite
        await vm.BatchToggleFavoriteCommand.ExecuteAsync(null);

        var allItems = await _mediaItems.GetAllForLibraryAsync(library.Id);
        Assert.All(allItems, i => Assert.True(i.IsFavorite));
        Assert.All(vm.Rows[0].Tiles, t => Assert.True(t.IsFavorite));
        Assert.Contains("Marked 3 item(s) as favorite", vm.StatusMessage);

        // Batch toggle favorite again: since all are favorite, it un-favorites all
        await vm.BatchToggleFavoriteCommand.ExecuteAsync(null);
        allItems = await _mediaItems.GetAllForLibraryAsync(library.Id);
        Assert.All(allItems, i => Assert.False(i.IsFavorite));
        Assert.All(vm.Rows[0].Tiles, t => Assert.False(t.IsFavorite));
        Assert.Contains("Removed 3 item(s) from favorites", vm.StatusMessage);
    }

    [Fact]
    public async Task BatchSetRating_Sets_And_Clears_Rating_On_Selected_Items()
    {
        var library = await SeedLibraryWithItemsAsync(3);
        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();

        vm.ToggleTileSelectionCommand.Execute(vm.Rows[0].Tiles[0]);
        vm.ToggleTileSelectionCommand.Execute(vm.Rows[0].Tiles[1]);
        Assert.Equal(2, vm.SelectedCount);

        // Batch rate 4 stars
        await vm.BatchSetRatingCommand.ExecuteAsync(4);
        var item1 = await _mediaItems.FindByIdAsync(vm.Rows[0].Tiles[0].MediaItemId);
        var item2 = await _mediaItems.FindByIdAsync(vm.Rows[0].Tiles[1].MediaItemId);
        var item3 = await _mediaItems.FindByIdAsync(vm.Rows[0].Tiles[2].MediaItemId);

        Assert.Equal(4, item1?.Rating);
        Assert.Equal(4, item2?.Rating);
        Assert.Null(item3?.Rating);
        Assert.Contains("Rated 2 item(s) 4 star(s)", vm.StatusMessage);

        // Batch clear rating
        await vm.BatchSetRatingCommand.ExecuteAsync(null);
        item1 = await _mediaItems.FindByIdAsync(vm.Rows[0].Tiles[0].MediaItemId);
        item2 = await _mediaItems.FindByIdAsync(vm.Rows[0].Tiles[1].MediaItemId);
        Assert.Null(item1?.Rating);
        Assert.Null(item2?.Rating);
        Assert.Contains("Cleared rating for 2 item(s)", vm.StatusMessage);
    }

    [Fact]
    public async Task BatchAddTag_Assigns_Tag_To_All_Selected_Items()
    {
        var library = await SeedLibraryWithItemsAsync(3);
        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();

        vm.ToggleTileSelectionCommand.Execute(vm.Rows[0].Tiles[0]);
        vm.ToggleTileSelectionCommand.Execute(vm.Rows[0].Tiles[2]);

        vm.BatchTagName = "Vacation2026";
        Assert.True(vm.BatchAddTagCommand.CanExecute(null));

        await vm.BatchAddTagCommand.ExecuteAsync(null);

        var id0 = vm.Rows[0].Tiles[0].MediaItemId;
        var id1 = vm.Rows[0].Tiles[1].MediaItemId;
        var id2 = vm.Rows[0].Tiles[2].MediaItemId;

        var tags0 = await _tags.GetForMediaItemAsync(id0);
        var tags1 = await _tags.GetForMediaItemAsync(id1);
        var tags2 = await _tags.GetForMediaItemAsync(id2);

        Assert.Contains(tags0, t => t.Name == "Vacation2026");
        Assert.Empty(tags1);
        Assert.Contains(tags2, t => t.Name == "Vacation2026");
        Assert.Equal(string.Empty, vm.BatchTagName);
        Assert.Contains("Tagged 2 item(s) with 'Vacation2026'", vm.StatusMessage);
    }

    [Fact]
    public async Task BatchAddToAlbum_Adds_All_Selected_Items_To_Album()
    {
        var library = await SeedLibraryWithItemsAsync(3);
        var album = await _albums.CreateAsync("Summer Trip");
        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();

        vm.SelectAllCommand.Execute(null);

        var summary = new AlbumSummary(album.Id, album.Name, 0);
        Assert.True(vm.BatchAddToAlbumCommand.CanExecute(summary));

        await vm.BatchAddToAlbumCommand.ExecuteAsync(summary);

        var allSummaries = await _albums.GetAllSummariesAsync();
        var albumSummary = Assert.Single(allSummaries, a => a.Id == album.Id);
        Assert.Equal(3, albumSummary.ItemCount);
        Assert.Contains("Added 3 item(s) to album 'Summer Trip'", vm.StatusMessage);
    }

    [Fact]
    public async Task Cancel_during_write_leaves_every_photo_unchanged()
    {
        var library = await SeedLibraryWithItemsAsync(3);
        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        vm.SelectAllCommand.Execute(null);

        var gateEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mediaItems.BeforeSetFavoritesAsync = async cancellationToken =>
        {
            gateEntered.TrySetResult();
            await releaseWrite.Task;
            cancellationToken.ThrowIfCancellationRequested();
        };

        var batch = vm.BatchToggleFavoriteCommand.ExecuteAsync(null);
        await gateEntered.Task;

        // While the batch runs: controls disabled, Cancel offered, one batch at a time.
        Assert.True(vm.IsBatchRunning);
        Assert.False(vm.IsBatchIdle);
        Assert.False(vm.BatchToggleFavoriteCommand.CanExecute(null));
        Assert.False(vm.BatchSetRatingCommand.CanExecute(4));
        Assert.True(vm.CancelBatchCommand.CanExecute(null));

        vm.CancelBatchCommand.Execute(null);
        releaseWrite.TrySetResult();
        await batch;

        // The write never committed, so no photo changed.
        var allItems = await _mediaItems.GetAllForLibraryAsync(library.Id);
        Assert.All(allItems, item => Assert.False(item.IsFavorite));
        Assert.Contains("Batch cancelled — no photos were changed.", vm.StatusMessage);

        Assert.False(vm.IsBatchRunning);
        Assert.True(vm.IsBatchIdle);
        Assert.True(vm.BatchToggleFavoriteCommand.CanExecute(null));
        Assert.False(vm.CancelBatchCommand.CanExecute(null));
    }

    [Fact]
    public async Task Cancel_during_view_refresh_keeps_the_committed_write()
    {
        var library = await SeedLibraryWithItemsAsync(3);
        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        vm.SelectAllCommand.Execute(null);

        int detailReads = 0;
        _gallery.BeforeFindDetailAsync = _ =>
        {
            detailReads++;
            if (detailReads == 1)
            {
                vm.CancelBatchCommand.Execute(null);
            }

            return Task.CompletedTask;
        };

        await vm.BatchSetRatingCommand.ExecuteAsync(5);

        // The atomic rating write committed before the refresh started.
        var allItems = await _mediaItems.GetAllForLibraryAsync(library.Id);
        Assert.All(allItems, item => Assert.Equal(5, item.Rating));
        Assert.Equal(1, detailReads);
        Assert.Contains("the view refresh was interrupted", vm.StatusMessage);

        Assert.False(vm.IsBatchRunning);
        Assert.True(vm.IsBatchIdle);
        Assert.False(vm.CancelBatchCommand.CanExecute(null));
    }

    [Fact]
    public async Task BatchAddTag_reports_already_tagged_photos_by_name()
    {
        var library = await SeedLibraryWithItemsAsync(3);
        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        vm.SelectAllCommand.Execute(null);

        var firstTile = vm.Rows[0].Tiles[0];
        var tag = await _tags.CreateAsync("Vacation2026");
        await _tags.AssignToMediaItemAsync(firstTile.MediaItemId, tag.Id);

        vm.BatchTagName = "Vacation2026";
        await vm.BatchAddTagCommand.ExecuteAsync(null);

        // Skipped is not failed: the other two were tagged and the tag stayed on the first.
        Assert.Contains("Tagged 2 item(s) with 'Vacation2026'", vm.StatusMessage);
        Assert.Contains("1 skipped (already tagged or no longer in the catalog)", vm.StatusMessage);
        Assert.Contains("Skipped:", vm.BatchOutcomeText);
        Assert.Contains(firstTile.FileName, vm.BatchOutcomeText);

        var allItems = await _mediaItems.GetAllForLibraryAsync(library.Id);
        foreach (var item in allItems)
        {
            Assert.Contains(await _tags.GetForMediaItemAsync(item.Id), candidate => candidate.Id == tag.Id);
        }
    }

    [Fact]
    public async Task BatchAddToAlbum_reports_photos_already_in_the_album()
    {
        var library = await SeedLibraryWithItemsAsync(3);
        var album = await _albums.CreateAsync("Summer Trip");
        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        vm.SelectAllCommand.Execute(null);

        var firstTile = vm.Rows[0].Tiles[0];
        await _albums.AddItemAsync(album.Id, firstTile.MediaItemId);

        await vm.BatchAddToAlbumCommand.ExecuteAsync(new AlbumSummary(album.Id, album.Name, 0));

        Assert.Contains("Added 2 item(s) to album 'Summer Trip'", vm.StatusMessage);
        Assert.Contains("1 skipped (already in the album or no longer in the catalog)", vm.StatusMessage);
        Assert.Contains("Skipped:", vm.BatchOutcomeText);
        Assert.Contains(firstTile.FileName, vm.BatchOutcomeText);

        var summary = (await _albums.GetAllSummariesAsync()).Single(candidate => candidate.Id == album.Id);
        Assert.Equal(3, summary.ItemCount);
    }

    [Fact]
    public async Task Batch_progress_tracks_the_refresh_and_clears_when_done()
    {
        var library = await SeedLibraryWithItemsAsync(3);
        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        vm.SelectAllCommand.Execute(null);

        var secondReadEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int detailReads = 0;
        _gallery.BeforeFindDetailAsync = async _ =>
        {
            if (Interlocked.Increment(ref detailReads) == 2)
            {
                secondReadEntered.TrySetResult();
                await releaseRefresh.Task;
            }
        };

        var batch = vm.BatchSetRatingCommand.ExecuteAsync(3);
        await secondReadEntered.Task;

        // The write has committed; one of three tiles has been refreshed so far.
        Assert.True(vm.IsBatchRunning);
        Assert.False(vm.IsBatchWritePhase);
        Assert.Equal(3, vm.BatchTotal);
        Assert.Equal(1, vm.BatchProcessed);
        Assert.Contains("Refreshing 1 of 3", vm.BatchProgressText);

        releaseRefresh.TrySetResult();
        await batch;

        Assert.Contains("Rated 3 item(s) 3 star(s)", vm.StatusMessage);
        Assert.Empty(vm.BatchOutcomeText);
        Assert.False(vm.HasBatchOutcome);

        // Progress is reset so the bar shows the selection count again.
        Assert.Equal(string.Empty, vm.BatchProgressText);
        Assert.Equal(0, vm.BatchTotal);
        Assert.Equal(0, vm.BatchProcessed);
        Assert.False(vm.IsBatchWritePhase);
    }

    [Fact]
    public async Task Batch_reports_tiles_that_could_not_be_refreshed()
    {
        var library = await SeedLibraryWithItemsAsync(3);
        var vm = CreateViewModel();
        await vm.LoadLibrariesAsync();
        vm.SelectAllCommand.Execute(null);

        var brokenTile = vm.Rows[0].Tiles[1];
        _gallery.BeforeFindDetailAsync = id =>
        {
            if (id == brokenTile.MediaItemId)
            {
                throw new InvalidOperationException("Projection unreadable.");
            }

            return Task.CompletedTask;
        };

        await vm.BatchSetRatingCommand.ExecuteAsync(4);

        // The write is untouched by the read failure; only that one tile stays stale.
        var allItems = await _mediaItems.GetAllForLibraryAsync(library.Id);
        Assert.All(allItems, item => Assert.Equal(4, item.Rating));
        var otherTiles = vm.Rows[0].Tiles.Where(tile => tile.MediaItemId != brokenTile.MediaItemId);
        Assert.All(otherTiles, tile => Assert.Equal(4, tile.Entry.Rating));
        Assert.Null(brokenTile.Entry.Rating); // The read failed, so this tile kept its stale projection.

        Assert.Contains("Rated 3 item(s) 4 star(s)", vm.StatusMessage);
        Assert.Contains("1 tile(s) not refreshed — see logs.", vm.StatusMessage);
        Assert.Contains("Not refreshed:", vm.BatchOutcomeText);
        Assert.Contains(brokenTile.FileName, vm.BatchOutcomeText);
        Assert.False(vm.IsBatchRunning);
    }

    private GalleryViewModel CreateViewModel()
    {
        return new GalleryViewModel(
            _gallery,
            _libraries,
            _mediaItems,
            _tags,
            _albums,
            new FakeApplicationPaths(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<GalleryViewModel>.Instance);
    }

    private async Task<Library> SeedLibraryWithItemsAsync(int count)
    {
        var library = await _libraries.CreateAsync(new Library(
            Id: 0,
            Name: "TestLib",
            RootPath: @"C:\testlib",
            NormalizedRootPath: CatalogPaths.Normalize(@"C:\testlib"),
            CreatedAtUtc: DateTimeOffset.UtcNow));

        for (int i = 1; i <= count; i++)
        {
            var item = await _mediaItems.AddAsync(new MediaItem(
                Id: 0,
                LibraryId: library.Id,
                NormalizedPath: $@"c:\testlib\photo_{i}.jpg",
                DisplayPath: $@"C:\testlib\photo_{i}.jpg",
                DirectoryPath: @"C:\testlib",
                FileName: $"photo_{i}.jpg",
                Extension: ".jpg",
                FileSizeBytes: 1024 * i,
                LastWriteTimeUtc: DateTimeOffset.UtcNow,
                DateAddedUtc: DateTimeOffset.UtcNow,
                Status: MediaItemStatus.Present));

            _gallery.Seed(library.Id, new GalleryEntry(
                MediaItemId: item.Id,
                LibraryId: library.Id,
                FileName: item.FileName,
                DisplayPath: item.DisplayPath,
                DirectoryPath: item.DirectoryPath,
                Extension: item.Extension,
                DateTakenUtc: DateTimeOffset.UtcNow,
                WidthPx: 1920,
                HeightPx: 1080,
                Orientation: 1,
                CameraMake: "Sony",
                CameraModel: "A7IV",
                GridThumbnailRelativePath: null));
        }

        return library;
    }
}
