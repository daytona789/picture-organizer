using System.IO;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class SqliteOcrRepositoryTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteOcrRepository _repository;
    private readonly SqliteMediaItemRepository _mediaItems;
    private readonly Library _library;

    public SqliteOcrRepositoryTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "po-ocr-repo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();

        _repository = new SqliteOcrRepository(_database);
        _mediaItems = new SqliteMediaItemRepository(_database);
        var libraries = new SqliteLibraryRepository(_database);

        _library = libraries.CreateAsync(new Library(
            0, "TestLib", _tempRoot, CatalogPaths.Normalize(_tempRoot), DateTimeOffset.UtcNow)).GetAwaiter().GetResult();
    }

    private async Task<MediaItem> CreateMediaItemAsync(string fileName, long size = 1000, DateTimeOffset? mtime = null)
    {
        var displayPath = Path.Combine(_tempRoot, fileName);
        var normalized = CatalogPaths.Normalize(displayPath);
        var dir = CatalogPaths.Normalize(Path.GetDirectoryName(displayPath)!);
        var item = new MediaItem(
            0,
            _library.Id,
            normalized,
            displayPath,
            dir,
            fileName,
            Path.GetExtension(fileName),
            size,
            mtime ?? DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            MediaItemStatus.Present);

        return await _mediaItems.AddAsync(item);
    }

    [Fact]
    public async Task StoreAsync_inserts_and_finds_ocr_record()
    {
        var item = await CreateMediaItemAsync("receipt.jpg");

        await _repository.StoreAsync(item.Id, "Coffee $4.50", 1, 2, 1000, item.LastWriteTimeUtc);

        var record = await _repository.FindByMediaItemIdAsync(item.Id);
        Assert.NotNull(record);
        Assert.Equal(item.Id, record.MediaItemId);
        Assert.Equal("Coffee $4.50", record.FullText);
        Assert.Equal(1, record.LineCount);
        Assert.Equal(2, record.WordCount);
    }

    [Fact]
    public async Task StoreAsync_updates_existing_record_on_conflict()
    {
        var item = await CreateMediaItemAsync("doc.jpg");

        await _repository.StoreAsync(item.Id, "Draft text", 1, 2, 1000, item.LastWriteTimeUtc);
        await _repository.StoreAsync(item.Id, "Final text revised", 1, 3, 1050, item.LastWriteTimeUtc);

        var record = await _repository.FindByMediaItemIdAsync(item.Id);
        Assert.NotNull(record);
        Assert.Equal("Final text revised", record.FullText);
        Assert.Equal(3, record.WordCount);
        Assert.Equal(1050, record.SourceFileSizeBytes);
    }

    [Fact]
    public async Task DeleteAsync_removes_ocr_record()
    {
        var item = await CreateMediaItemAsync("menu.png");

        await _repository.StoreAsync(item.Id, "Pizza Burger", 1, 2, 1000, item.LastWriteTimeUtc);
        await _repository.DeleteAsync(item.Id);

        var record = await _repository.FindByMediaItemIdAsync(item.Id);
        Assert.Null(record);
    }

    [Fact]
    public async Task Cascade_delete_removes_ocr_record_when_media_item_deleted()
    {
        var item = await CreateMediaItemAsync("temp.jpg");

        await _repository.StoreAsync(item.Id, "Text to cascade", 1, 3, 1000, item.LastWriteTimeUtc);

        using (var conn = _database.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM media_item WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", item.Id);
            cmd.ExecuteNonQuery();
        }

        var record = await _repository.FindByMediaItemIdAsync(item.Id);
        Assert.Null(record);
    }

    [Fact]
    public async Task GetStaleOrMissingMediaItemIdsAsync_detects_unindexed_and_changed_files()
    {
        var now = DateTimeOffset.UtcNow;
        var item1 = await CreateMediaItemAsync("item1.jpg", 100, now);
        var item2 = await CreateMediaItemAsync("item2.jpg", 200, now);

        // Store OCR for item1 only
        await _repository.StoreAsync(item1.Id, "Item 1 Text", 1, 3, 100, now);

        var stale = await _repository.GetStaleOrMissingMediaItemIdsAsync(_library.Id);
        Assert.Single(stale);
        Assert.Equal(item2.Id, stale[0]);

        // If item1's mtime changes, it should become stale
        var updatedMtime = now.AddMinutes(5);
        await _mediaItems.RecordObservationAsync(item1.Id, 100, updatedMtime, MediaItemStatus.Present);

        stale = await _repository.GetStaleOrMissingMediaItemIdsAsync(_library.Id);
        Assert.Equal(2, stale.Count);
        Assert.Contains(item1.Id, stale);
        Assert.Contains(item2.Id, stale);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
