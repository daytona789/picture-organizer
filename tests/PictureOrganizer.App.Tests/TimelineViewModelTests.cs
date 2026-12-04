using PictureOrganizer.App.Services;
using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Gallery;
using Xunit;

namespace PictureOrganizer.App.Tests;

public sealed class TimelineViewModelTests
{
    private readonly FakeGalleryQuery _gallery = new();

    private readonly InMemoryLibraryRepository _libraries = new();

    [Fact]
    public async Task Loading_groups_entries_into_month_sections_newest_first()
    {
        var library = await SeedLibraryAsync();
        // Query order is authoritative; entries arrive newest-first.
        _gallery.Seed(
            library.Id,
            MakeEntry(1, new DateTimeOffset(2024, 3, 10, 0, 0, 0, TimeSpan.Zero)),
            MakeEntry(2, new DateTimeOffset(2024, 3, 2, 0, 0, 0, TimeSpan.Zero)),
            MakeEntry(3, new DateTimeOffset(2024, 1, 5, 0, 0, 0, TimeSpan.Zero)),
            MakeEntry(4, null)); // Undated sorts last in the query.

        var vm = CreateViewModel(2);
        await vm.LoadLibrariesAsync();

        var rows = vm.Rows.ToList();
        Assert.IsType<TimelineRow.Header>(rows[0]);
        Assert.Equal("March 2024", Assert.IsType<TimelineRow.Header>(rows[0]).Title);
        Assert.Equal(2, Assert.IsType<TimelineRow.Tiles>(rows[1]).Items.Count); // Chunked by columns.
        Assert.Equal("January 2024", Assert.IsType<TimelineRow.Header>(rows[2]).Title);
        Assert.Single(Assert.IsType<TimelineRow.Tiles>(rows[3]).Items);
        Assert.Equal("Undated", Assert.IsType<TimelineRow.Header>(rows[4]).Title);
    }

    [Fact]
    public async Task Scrolling_appends_into_existing_sections_without_duplicates()
    {
        var library = await SeedLibraryAsync();
        // 250 same-month entries force two pages at PageSize 200.
        var entries = Enumerable.Range(1, 250)
            .Select(i => MakeEntry(i, new DateTimeOffset(2024, 5, 1, 0, 0, 0, TimeSpan.Zero)));
        _gallery.Seed(library.Id, entries.ToArray());

        var vm = CreateViewModel(6);
        await vm.LoadLibrariesAsync();
        Assert.Equal(200, Rows(vm).Count());

        vm.OnScrolledNearBottom(); // Second page.
        await Task.Yield();

        Assert.Equal(250, Rows(vm).Count());
        Assert.Equal(Enumerable.Range(1, 250).Select(id => (long)id), Rows(vm).Select(tile => tile.MediaItemId));
        Assert.Single(vm.Rows.OfType<TimelineRow.Header>());

        // Exhausted: further scroll events must not fetch again.
        vm.OnScrolledNearBottom();
        await Task.Yield();
        Assert.Equal(2, _gallery.PageRequests);
    }

    [Fact]
    public async Task Changing_columns_rechunks_rows_but_keeps_headers()
    {
        var library = await SeedLibraryAsync();
        _gallery.Seed(
            library.Id,
            MakeEntry(1, new DateTimeOffset(2024, 3, 10, 0, 0, 0, TimeSpan.Zero)),
            MakeEntry(2, new DateTimeOffset(2024, 3, 2, 0, 0, 0, TimeSpan.Zero)),
            MakeEntry(3, null));

        var vm = CreateViewModel(3);
        await vm.LoadLibrariesAsync();
        Assert.Equal(4, vm.Rows.Count); // Header(March) + chunk + Header(Undated) + chunk.

        vm.Columns = 1;
        var rows = vm.Rows.ToList();
        Assert.Equal(5, rows.Count); // H, T, T (March split) + H + T (undated).
        Assert.Equal(2, rows.OfType<TimelineRow.Header>().Count());
        Assert.Equal(3, rows.OfType<TimelineRow.Tiles>().Count());
    }

    [Fact]
    public void Section_title_uses_capture_month_or_undated_bucket()
    {
        var dated = new GalleryTileViewModel(MakeEntry(9, new DateTimeOffset(2023, 12, 25, 0, 0, 0, TimeSpan.Zero)), @"C:\t");
        var undated = new GalleryTileViewModel(MakeEntry(8, null), @"C:\t");

        Assert.Equal("December 2023", TimelineViewModel.SectionTitleFor(dated));
        Assert.Equal("Undated", TimelineViewModel.SectionTitleFor(undated));

        // Empty input yields no rows.
        Assert.Empty(TimelineViewModel.GroupIntoRows([], 4).ToList());

        // Invalid column counts are rejected.
        Assert.Throws<ArgumentOutOfRangeException>(() => TimelineViewModel.GroupIntoRows([], 0).ToList());
    }

    [Fact]
    public async Task Selecting_tile_opens_details_and_close_clears()
    {
        var library = await SeedLibraryAsync();
        _gallery.Seed(library.Id, MakeEntry(1, new DateTimeOffset(2024, 3, 10, 0, 0, 0, TimeSpan.Zero)));

        var vm = CreateViewModel(3);
        await vm.LoadLibrariesAsync();

        vm.SelectTileCommand.Execute(vm.Rows.OfType<TimelineRow.Tiles>().First().Items[0]);
        await Task.Yield();
        Assert.NotNull(vm.Details);

        vm.CloseDetailsCommand.Execute(null);
        Assert.Null(vm.Details);
        Assert.Null(vm.SelectedTile);
    }

    [Fact]
    public async Task FixDatesFromFilenames_invokes_recovery_and_updates_status()
    {
        var library = await SeedLibraryAsync();
        var fakeRepo = new FakeMediaMetadataRepository { RecoveredCount = 5 };
        var vm = new TimelineViewModel(
            _gallery,
            _libraries,
            new FakeApplicationPaths(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TimelineViewModel>.Instance,
            fakeRepo);

        await vm.LoadLibrariesAsync();
        Assert.NotNull(vm.SelectedLibrary);

        await vm.FixDatesFromFilenamesCommand.ExecuteAsync(null);

        Assert.Equal("Successfully recovered 5 photo dates from filenames!", vm.StatusMessage);
        Assert.False(vm.IsFixingDates);
    }

    private sealed class FakeMediaMetadataRepository : Core.Abstractions.IMediaMetadataRepository
    {
        public int RecoveredCount { get; set; } = 3;
        public Task UpsertAsync(MediaMetadata metadata, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<MediaMetadata?> FindForItemAsync(long mediaItemId, CancellationToken cancellationToken = default) => Task.FromResult<MediaMetadata?>(null);
        public Task<int> RecoverDatesFromFilenamesAsync(long? libraryId = null, CancellationToken cancellationToken = default) => Task.FromResult(RecoveredCount);
        public Task<IReadOnlyDictionary<long, (long SizeBytes, DateTimeOffset LastWriteTimeUtc)>> GetFileStampsForLibraryAsync(long libraryId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<long, (long SizeBytes, DateTimeOffset LastWriteTimeUtc)>>(new Dictionary<long, (long SizeBytes, DateTimeOffset LastWriteTimeUtc)>());
    }

    private static IEnumerable<GalleryEntry> FirstPageEntries() =>
        Enumerable.Range(1, 6)
            .Select(i => MakeEntry(i, new DateTimeOffset(2024, 5, 1, 0, 0, 0, TimeSpan.Zero)));

    private static IEnumerable<GalleryTileViewModel> Rows(TimelineViewModel vm) =>
        vm.Rows.OfType<TimelineRow.Tiles>().SelectMany(row => row.Items);

    private TimelineViewModel CreateViewModel(int columns) =>
        new(
            _gallery,
            _libraries,
            new FakeApplicationPaths(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TimelineViewModel>.Instance)
        {
            Columns = columns,
        };

    private async Task<Library> SeedLibraryAsync()
    {
        return await _libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Timeline",
            RootPath: @"C:\timeline",
            NormalizedRootPath: CatalogPaths.Normalize(@"C:\timeline"),
            CreatedAtUtc: DateTimeOffset.UtcNow));
    }

    private static GalleryEntry MakeEntry(long id, DateTimeOffset? dateTaken) => new(
        MediaItemId: id,
        LibraryId: 1,
        FileName: $"img{id}.jpg",
        DisplayPath: $@"C:\anywhere\img{id}.jpg",
        DirectoryPath: @"C:\anywhere",
        Extension: ".jpg",
        DateTakenUtc: dateTaken,
        WidthPx: 800,
        HeightPx: 600,
        Orientation: 1,
        CameraMake: null,
        CameraModel: null,
        GridThumbnailRelativePath: $"00/{id}-v1-Grid.jpg");
}
