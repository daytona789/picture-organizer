using System.IO;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Gallery;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class SqliteGalleryQueryTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly Library _library;
    private readonly SqliteMediaItemRepository _mediaItems;
    private readonly SqliteMediaMetadataRepository _metadata;
    private readonly SqliteThumbnailRepository _thumbnails;
    private readonly SqliteGalleryQuery _query;

    public SqliteGalleryQueryTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();
        var libraries = new SqliteLibraryRepository(_database);
        _mediaItems = new SqliteMediaItemRepository(_database);
        _metadata = new SqliteMediaMetadataRepository(_database);
        _thumbnails = new SqliteThumbnailRepository(_database);
        _query = new SqliteGalleryQuery(_database);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "photos"));
        _library = libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Photos",
            RootPath: root.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(root.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Orders_dated_items_newest_first_then_undated_by_id_descending()
    {
        var older = await AddImageAsync("older.jpg");
        var newer = await AddImageAsync("newer.jpg");
        var undatedWithRow = await AddImageAsync("undated-row.jpg");
        var undatedNoRow = await AddImageAsync("undated-none.jpg");

        await _metadata.UpsertAsync(MakeMetadata(older.Id, dateTaken: new DateTimeOffset(2023, 5, 1, 0, 0, 0, TimeSpan.Zero)));
        await _metadata.UpsertAsync(MakeMetadata(newer.Id, dateTaken: new DateTimeOffset(2024, 9, 1, 0, 0, 0, TimeSpan.Zero)));
        await _metadata.UpsertAsync(MakeMetadata(undatedWithRow.Id, dateTaken: null));

        var page = await _query.QueryPageAsync(
            _library.Id, new GalleryPageRequest(0, 10));

        Assert.Equal(
            [newer.Id, older.Id, undatedNoRow.Id, undatedWithRow.Id],
            page.Entries.Select(entry => entry.MediaItemId).ToArray());
    }

    [Fact]
    public async Task Paging_walks_every_entry_exactly_once()
    {
        // Seed 7 items; page size 3 forces a partial final page.
        var seeded = new List<MediaItem>();
        for (var i = 1; i <= 7; i++)
        {
            var item = await AddImageAsync($"img{i:00}.jpg");
            await _metadata.UpsertAsync(MakeMetadata(item.Id, dateTaken: new DateTimeOffset(2024, 1, i, 0, 0, 0, TimeSpan.Zero)));
            seeded.Add(item);
        }

        var seen = new List<long>();
        var offset = 0;
        while (true)
        {
            var page = await _query.QueryPageAsync(_library.Id, new GalleryPageRequest(offset, 3));
            Assert.Equal(7, page.TotalCount);
            seen.AddRange(page.Entries.Select(entry => entry.MediaItemId));
            if (!page.HasMore)
            {
                break;
            }

            offset += page.Entries.Count;
        }

        Assert.Equal(seeded.OrderByDescending(item => item.Id).Select(item => item.Id), seen);
    }

    [Fact]
    public async Task Filters_out_missing_items_and_non_image_extensions_case_insensitively()
    {
        var visible = await AddImageAsync("visible.jpg");
        var upperCase = await AddImageAsync("upper.JPG"); // On-disk casing must not hide the file.
        var missing = await AddImageAsync("missing.jpg", MediaItemStatus.Missing);
        var textFile = await AddImageAsync("notes.txt");

        var page = await _query.QueryPageAsync(_library.Id, new GalleryPageRequest(0, 10));

        var ids = page.Entries.Select(entry => entry.MediaItemId).ToHashSet();
        Assert.Contains(visible.Id, ids);
        Assert.Contains(upperCase.Id, ids);
        Assert.DoesNotContain(missing.Id, ids);
        Assert.DoesNotContain(textFile.Id, ids);
        Assert.Equal(2, page.TotalCount);
    }

    [Fact]
    public async Task Entries_carry_metadata_and_grid_thumbnail_when_current()
    {
        var item = await AddImageAsync("rich.jpg");
        await _metadata.UpsertAsync(MakeMetadata(item.Id, dateTaken: new DateTimeOffset(2024, 3, 3, 12, 0, 0, TimeSpan.Zero)));
        await _thumbnails.UpsertAsync(MakeThumbnail(item.Id, ThumbnailVariant.Grid, "42/42-v1-Grid.jpg"));

        var page = await _query.QueryPageAsync(_library.Id, new GalleryPageRequest(0, 10));
        var entry = Assert.Single(page.Entries);

        Assert.Equal("42/42-v1-Grid.jpg", entry.GridThumbnailRelativePath);
        Assert.Equal(new DateTimeOffset(2024, 3, 3, 12, 0, 0, TimeSpan.Zero), entry.DateTakenUtc);
        Assert.Equal("TestCam", entry.CameraMake);
    }

    [Fact]
    public async Task Detail_projection_includes_preview_path_gps_and_defaults()
    {
        var rich = await AddImageAsync("rich.jpg");
        var bare = await AddImageAsync("bare.jpg");

        await _metadata.UpsertAsync(MakeMetadata(rich.Id, dateTaken: new DateTimeOffset(2024, 3, 3, 12, 0, 0, TimeSpan.Zero)));
        await _thumbnails.UpsertAsync(MakeThumbnail(rich.Id, ThumbnailVariant.Grid, "g/grid.jpg"));
        await _thumbnails.UpsertAsync(MakeThumbnail(rich.Id, ThumbnailVariant.Preview, "p/preview.jpg"));

        var detail = await _query.FindDetailAsync(rich.Id);
        Assert.NotNull(detail);
        Assert.Equal("p/preview.jpg", detail.PreviewThumbnailRelativePath);
        Assert.Equal("g/grid.jpg", detail.GridThumbnailRelativePath);
        Assert.Equal(41.9, detail.GpsLatitude);
        Assert.Equal(12.5, detail.GpsLongitude);

        // Item without metadata still appears with orientation defaulting to 1.
        var bareDetail = await _query.FindDetailAsync(bare.Id);
        Assert.NotNull(bareDetail);
        Assert.Equal(1, bareDetail.Orientation);
        Assert.Null(bareDetail.DateTakenUtc);

        Assert.Null(await _query.FindDetailAsync(-12345));
    }

    [Fact]
    public async Task Empty_library_reports_zero_total_and_no_more()
    {
        var otherLibraryRoot = Directory.CreateDirectory(Path.Combine(_tempRoot, "empty"));
        var libraries = new SqliteLibraryRepository(_database);
        var empty = await libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Empty",
            RootPath: otherLibraryRoot.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(otherLibraryRoot.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow));

        var page = await _query.QueryPageAsync(empty.Id, new GalleryPageRequest(0, 50));

        Assert.Empty(page.Entries);
        Assert.Equal(0, page.TotalCount);
        Assert.False(page.HasMore);
    }

    [Fact]
    public async Task Album_pages_order_by_membership_recency_and_hide_missing()
    {
        var albumRepo = new SqliteAlbumRepository(_database);
        var album = await albumRepo.CreateAsync("Picks");
        var older = await AddImageAsync("older.jpg");
        var newer = await AddImageAsync("newer.jpg");
        var missing = await AddImageAsync("gone.jpg", MediaItemStatus.Missing);

        await albumRepo.AddItemAsync(album.Id, older.Id);
        await albumRepo.AddItemAsync(album.Id, newer.Id);
        await albumRepo.AddItemAsync(album.Id, missing.Id);

        var page = await _query.QueryAlbumPageAsync(album.Id, new GalleryPageRequest(0, 10));

        // Newest membership first; the Missing item is hidden from browsing.
        Assert.Equal([newer.Id, older.Id], page.Entries.Select(entry => entry.MediaItemId));
        Assert.Equal(2, page.TotalCount);
        Assert.False(page.HasMore);
    }

    [Fact]
    public async Task QueryAlbumPageAsync_evaluates_smart_album_criteria_dynamically()
    {
        var albumRepo = new SqliteAlbumRepository(_database);
        var tags = new SqliteTagRepository(_database);

        var first = await AddImageAsync("fav-5star.jpg");
        var second = await AddImageAsync("fav-3star.jpg");
        var third = await AddImageAsync("nonfav-5star.jpg");

        await _mediaItems.SetFavoriteAsync(first.Id, true);
        await _mediaItems.SetRatingAsync(first.Id, 5);
        await _metadata.UpsertAsync(MakeMetadata(first.Id, dateTaken: new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)));

        await _mediaItems.SetFavoriteAsync(second.Id, true);
        await _mediaItems.SetRatingAsync(second.Id, 3);
        await _metadata.UpsertAsync(MakeMetadata(second.Id, dateTaken: new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero)));

        await _mediaItems.SetFavoriteAsync(third.Id, false);
        await _mediaItems.SetRatingAsync(third.Id, 5);
        await _metadata.UpsertAsync(MakeMetadata(third.Id, dateTaken: new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero)));

        var tripTag = await tags.CreateAsync("Trip");
        await tags.AssignToMediaItemAsync(first.Id, tripTag.Id);

        // Smart Album 1: Favorites with rating >= 4
        var smartFav4 = await albumRepo.CreateSmartAlbumAsync("Top Favorites", new SmartAlbumCriteria
        {
            FavoritesOnly = true,
            MinRating = 4
        });

        var favPage = await _query.QueryAlbumPageAsync(smartFav4.Id, new GalleryPageRequest(0, 10));
        Assert.Single(favPage.Entries);
        Assert.Equal(first.Id, favPage.Entries[0].MediaItemId);
        Assert.Equal(1, favPage.TotalCount);

        // Smart Album 2: All rating >= 5 (favorite or not), sorted newest first
        var smartStars5 = await albumRepo.CreateSmartAlbumAsync("5-Stars", new SmartAlbumCriteria
        {
            MinRating = 5
        });

        var starPage = await _query.QueryAlbumPageAsync(smartStars5.Id, new GalleryPageRequest(0, 10));
        Assert.Equal(2, starPage.TotalCount);
        Assert.Equal([third.Id, first.Id], starPage.Entries.Select(e => e.MediaItemId));

        // Smart Album 3: Filter by tag
        var smartTag = await albumRepo.CreateSmartAlbumAsync("Trip Photos", new SmartAlbumCriteria
        {
            TagId = tripTag.Id
        });

        var tagPage = await _query.QueryAlbumPageAsync(smartTag.Id, new GalleryPageRequest(0, 10));
        Assert.Single(tagPage.Entries);
        Assert.Equal(first.Id, tagPage.Entries[0].MediaItemId);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup on Windows file locking.
        }
    }

    private async Task<MediaItem> AddImageAsync(string fileName, MediaItemStatus status = MediaItemStatus.Present)
    {
        return await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: CatalogPaths.Normalize(Path.Combine(_library.RootPath, fileName)),
            DisplayPath: Path.Combine(_library.RootPath, fileName),
            DirectoryPath: _library.RootPath,
            FileName: fileName,
            Extension: Path.GetExtension(fileName),
            FileSizeBytes: 100,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: status));
    }

    private static Core.Entities.MediaMetadata MakeMetadata(long itemId, DateTimeOffset? dateTaken) =>
        new(
            MediaItemId: itemId,
            SourceFileSizeBytes: 100,
            SourceLastWriteTimeUtc: DateTimeOffset.UtcNow,
            CameraMake: "TestCam",
            CameraModel: "Model Z",
            DateTakenUtc: dateTaken,
            WidthPx: 800,
            HeightPx: 600,
            Orientation: 1,
            GpsLatitude: 41.9,
            GpsLongitude: 12.5);

    private static Thumbnail MakeThumbnail(long itemId, ThumbnailVariant variant, string relativePath) =>
        new(
            MediaItemId: itemId,
            Variant: variant,
            RelativePath: relativePath,
            Format: "JPEG",
            WidthPx: 256,
            HeightPx: 192,
            SourceFileSizeBytes: 100,
            SourceLastWriteTimeUtc: DateTimeOffset.UtcNow,
            GeneratedAtUtc: DateTimeOffset.UtcNow);

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-gallery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
