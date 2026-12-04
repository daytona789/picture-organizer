using System.IO;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class SqliteAlbumRepositoryTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly Library _library;
    private readonly MediaItem _firstItem;
    private readonly MediaItem _secondItem;
    private readonly SqliteMediaItemRepository _mediaItems;
    private readonly SqliteAlbumRepository _repository;

    public SqliteAlbumRepositoryTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();
        var libraries = new SqliteLibraryRepository(_database);
        _mediaItems = new SqliteMediaItemRepository(_database);
        _repository = new SqliteAlbumRepository(_database);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "photos"));
        _library = libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Photos",
            RootPath: root.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(root.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();

        _firstItem = AddItemAsync(_mediaItems, "a.jpg").GetAwaiter().GetResult();
        _secondItem = AddItemAsync(_mediaItems, "b.jpg").GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Summaries_list_counts_and_case_insensitive_ordering()
    {
        var alpha = await _repository.CreateAsync("alpha");
        await _repository.CreateAsync("Beach");
        await _repository.AddItemAsync(alpha.Id, _firstItem.Id);

        var summaries = await _repository.GetAllSummariesAsync();

        Assert.Equal(["alpha", "Beach"], summaries.Select(album => album.Name));
        Assert.Equal(1, summaries.Single(album => album.Name == "alpha").ItemCount);
        Assert.Equal(0, summaries.Single(album => album.Name == "Beach").ItemCount);
    }

    [Fact]
    public async Task Duplicate_name_and_unknown_ids_are_rejected()
    {
        await _repository.CreateAsync("Trips");

        await Assert.ThrowsAsync<DuplicateEntityException>(() => _repository.CreateAsync("trips"));

        var album = (await _repository.GetAllSummariesAsync()).Single();
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.AddItemAsync(99999, _firstItem.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.AddItemAsync(album.Id, 99999));
    }

    [Fact]
    public async Task Membership_add_remove_round_trips_with_duplicate_protection()
    {
        var album = await _repository.CreateAsync("Picks");

        await _repository.AddItemAsync(album.Id, _firstItem.Id);
        await Assert.ThrowsAsync<DuplicateEntityException>(
            () => _repository.AddItemAsync(album.Id, _firstItem.Id));

        await _repository.RemoveItemAsync(album.Id, _firstItem.Id);
        Assert.Equal(0, (await _repository.GetAllSummariesAsync()).Single().ItemCount);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _repository.RemoveItemAsync(album.Id, _secondItem.Id));
    }

    [Fact]
    public async Task Deleting_album_cascades_membership_but_keeps_media_items()
    {
        var album = await _repository.CreateAsync("Temp");
        await _repository.AddItemAsync(album.Id, _firstItem.Id);
        await _repository.AddItemAsync(album.Id, _secondItem.Id);

        await _repository.DeleteAsync(album.Id);

        Assert.Empty(await _repository.GetAllSummariesAsync());
        // The media items themselves are untouched — albums only reference files.
        Assert.NotNull(await new SqliteMediaItemRepository(_database).FindByIdAsync(_firstItem.Id));

        // Membership rows cascaded away: re-adding to a fresh album with the same name works.
        var recreated = await _repository.CreateAsync("Temp");
        await _repository.AddItemAsync(recreated.Id, _firstItem.Id);
        Assert.Equal(1, (await _repository.GetAllSummariesAsync()).Single().ItemCount);
    }

    [Fact]
    public async Task CreateSmartAlbum_persists_rules_and_sets_is_smart()
    {
        var criteria = new SmartAlbumCriteria
        {
            FavoritesOnly = true,
            MinRating = 4,
            TextQuery = "beach"
        };

        var album = await _repository.CreateSmartAlbumAsync("Best Beaches", criteria);

        Assert.True(album.IsSmart);
        Assert.NotNull(album.CriteriaJson);
        Assert.Contains("beach", album.CriteriaJson);

        var loaded = await _repository.FindByIdAsync(album.Id);
        Assert.NotNull(loaded);
        Assert.True(loaded.IsSmart);
        Assert.Equal("Best Beaches", loaded.Name);

        var summaries = await _repository.GetAllSummariesAsync();
        var summary = summaries.Single(s => s.Id == album.Id);
        Assert.True(summary.IsSmart);
        Assert.NotNull(summary.CriteriaJson);
    }

    [Fact]
    public async Task Smart_album_disallows_manual_membership_add_or_remove()
    {
        var smart = await _repository.CreateSmartAlbumAsync("Dynamic Stars", new SmartAlbumCriteria { MinRating = 5 });

        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.AddItemAsync(smart.Id, _firstItem.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.RemoveItemAsync(smart.Id, _firstItem.Id));
    }

    [Fact]
    public async Task Smart_album_summary_calculates_dynamic_count()
    {
        var mediaItems = new SqliteMediaItemRepository(_database);
        await mediaItems.SetFavoriteAsync(_firstItem.Id, true);
        await mediaItems.SetRatingAsync(_firstItem.Id, 5);

        var smart = await _repository.CreateSmartAlbumAsync("5-Star Favorites", new SmartAlbumCriteria
        {
            FavoritesOnly = true,
            MinRating = 5
        });

        var summaries = await _repository.GetAllSummariesAsync();
        var smartSummary = summaries.Single(s => s.Id == smart.Id);

        Assert.Equal(1, smartSummary.ItemCount);
    }

    [Fact]
    public async Task ImportFolderAlbumsAsync_creates_albums_from_subfolders_and_metadata_json_excluding_system_and_root()
    {
        var mediaItems = new SqliteMediaItemRepository(_database);

        // 1. Subfolder without metadata.json (e.g. split Takeout archive or user subfolder)
        var italyDir = Directory.CreateDirectory(Path.Combine(_library.RootPath, "Summer in Italy"));
        await mediaItems.AddAsync(new MediaItem(
            0, _library.Id, CatalogPaths.Normalize(Path.Combine(italyDir.FullName, "1.jpg")),
            Path.Combine(italyDir.FullName, "1.jpg"), italyDir.FullName, "1.jpg", ".jpg",
            100, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, MediaItemStatus.Present));
        await mediaItems.AddAsync(new MediaItem(
            0, _library.Id, CatalogPaths.Normalize(Path.Combine(italyDir.FullName, "2.jpg")),
            Path.Combine(italyDir.FullName, "2.jpg"), italyDir.FullName, "2.jpg", ".jpg",
            100, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, MediaItemStatus.Present));

        // 2. Subfolder WITH metadata.json overriding truncated folder name
        var ardennenDir = Directory.CreateDirectory(Path.Combine(_library.RootPath, "Ardennen_Truncated"));
        await File.WriteAllTextAsync(Path.Combine(ardennenDir.FullName, "metadata.json"), "{\"title\":\"Ardennen Weekend 2023\"}");
        await mediaItems.AddAsync(new MediaItem(
            0, _library.Id, CatalogPaths.Normalize(Path.Combine(ardennenDir.FullName, "3.jpg")),
            Path.Combine(ardennenDir.FullName, "3.jpg"), ardennenDir.FullName, "3.jpg", ".jpg",
            100, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, MediaItemStatus.Present));

        // 3. Excluded chronological folder ("Photos from 2022") and root items
        var chronoDir = Directory.CreateDirectory(Path.Combine(_library.RootPath, "Photos from 2022"));
        await mediaItems.AddAsync(new MediaItem(
            0, _library.Id, CatalogPaths.Normalize(Path.Combine(chronoDir.FullName, "4.jpg")),
            Path.Combine(chronoDir.FullName, "4.jpg"), chronoDir.FullName, "4.jpg", ".jpg",
            100, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, MediaItemStatus.Present));

        var firstRun = await _repository.ImportFolderAlbumsAsync();

        Assert.Equal(2, firstRun.AlbumsCreated);
        Assert.Equal(0, firstRun.AlbumsUpdated);
        Assert.Equal(3, firstRun.PhotosLinked);

        var summaries = await _repository.GetAllSummariesAsync();
        Assert.Equal(2, summaries.Count);
        Assert.Equal(1, summaries.Single(s => s.Name == "Ardennen Weekend 2023").ItemCount);
        Assert.Equal(2, summaries.Single(s => s.Name == "Summer in Italy").ItemCount);

        // Second run is idempotent when no new items exist
        var secondRun = await _repository.ImportFolderAlbumsAsync();
        Assert.Equal(0, secondRun.AlbumsCreated);
        Assert.Equal(0, secondRun.AlbumsUpdated);
        Assert.Equal(0, secondRun.PhotosLinked);
    }

    [Fact]
    public async Task AddItemsAsync_batch_adds_multiple_items_and_ignores_duplicates()
    {
        var item1 = await AddItemAsync(_mediaItems, "alb1.jpg");
        var item2 = await AddItemAsync(_mediaItems, "alb2.jpg");
        var item3 = await AddItemAsync(_mediaItems, "alb3.jpg");

        var album = await _repository.CreateAsync("Vacation");

        // Add item1 individually first
        await _repository.AddItemAsync(album.Id, item1.Id);

        // Batch add all 3 items (item 1 should be ignored without error)
        var result = await _repository.AddItemsAsync(album.Id, [item1.Id, item2.Id, item3.Id]);

        // The write reports the per-id outcome, not just a total (ADR 0051).
        Assert.Equal([item2.Id, item3.Id], result.ChangedIds);
        Assert.Equal([item1.Id], result.SkippedIds);

        var summaries = await _repository.GetAllSummariesAsync();
        var vacSummary = summaries.Single(s => s.Name == "Vacation");
        Assert.Equal(3, vacSummary.ItemCount);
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

    private static async Task<MediaItem> AddItemAsync(SqliteMediaItemRepository mediaItems, string fileName)
    {
        return await mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: 1,
            NormalizedPath: CatalogPaths.Normalize(@"C:\photos\" + fileName),
            DisplayPath: @"C:\photos\" + fileName,
            DirectoryPath: @"C:\photos",
            FileName: fileName,
            Extension: ".jpg",
            FileSizeBytes: 100,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present));
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-albums-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
