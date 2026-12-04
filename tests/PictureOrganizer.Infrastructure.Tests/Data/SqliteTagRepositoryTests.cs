using System.IO;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class SqliteTagRepositoryTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly Library _library;
    private readonly MediaItem _item;
    private readonly SqliteMediaItemRepository _items;
    private readonly SqliteTagRepository _repository;

    public SqliteTagRepositoryTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();
        var libraries = new SqliteLibraryRepository(_database);
        _items = new SqliteMediaItemRepository(_database);
        _repository = new SqliteTagRepository(_database);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "photos"));
        _library = libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Photos",
            RootPath: root.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(root.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();

        _item = _items.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: CatalogPaths.Normalize(Path.Combine(root.FullName, "a.jpg")),
            DisplayPath: Path.Combine(root.FullName, "a.jpg"),
            DirectoryPath: root.FullName,
            FileName: "a.jpg",
            Extension: ".jpg",
            FileSizeBytes: 100,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present)).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Create_persists_and_lists_case_insensitively_sorted()
    {
        await _repository.CreateAsync("Sunset");
        await _repository.CreateAsync("beach");

        var all = await _repository.GetAllAsync();

        Assert.Equal(["beach", "Sunset"], all.Select(tag => tag.Name)); // NOCASE ordering.
    }

    [Fact]
    public async Task Duplicate_name_is_rejected_case_insensitively()
    {
        await _repository.CreateAsync("Family");

        await Assert.ThrowsAsync<DuplicateEntityException>(() => _repository.CreateAsync("FAMILY"));
    }

    [Fact]
    public async Task Assignment_round_trips_and_duplicates_are_rejected()
    {
        var tag = await _repository.CreateAsync("Travel");

        await _repository.AssignToMediaItemAsync(_item.Id, tag.Id);
        Assert.Equal(["Travel"], (await _repository.GetForMediaItemAsync(_item.Id)).Select(t => t.Name));

        await Assert.ThrowsAsync<DuplicateEntityException>(
            () => _repository.AssignToMediaItemAsync(_item.Id, tag.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _repository.RemoveFromMediaItemAsync(_item.Id, 99999));

        await _repository.RemoveFromMediaItemAsync(_item.Id, tag.Id);
        Assert.Empty(await _repository.GetForMediaItemAsync(_item.Id));
    }

    [Fact]
    public async Task Deleting_tag_cascades_its_assignments()
    {
        var other = await _repository.CreateAsync("Keeper");
        var doomed = await _repository.CreateAsync("Doomed");
        await _repository.AssignToMediaItemAsync(_item.Id, doomed.Id);
        await _repository.AssignToMediaItemAsync(_item.Id, other.Id);

        await _repository.DeleteAsync(doomed.Id);

        var remaining = await _repository.GetForMediaItemAsync(_item.Id);
        Assert.Equal(["Keeper"], remaining.Select(tag => tag.Name));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.DeleteAsync(doomed.Id));
    }

    [Fact]
    public async Task AssignToMediaItemsAsync_assigns_tag_to_multiple_items_and_ignores_duplicates()
    {
        var item2 = await _items.AddAsync(new MediaItem(
            0, _library.Id, @"C:\photos\two.jpg", @"C:\photos\two.jpg", @"C:\photos", "two.jpg", ".jpg", 100, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, MediaItemStatus.Present));

        var tag = await _repository.CreateAsync("Landscape");

        // Pre-assign to item 1
        await _repository.AssignToMediaItemAsync(_item.Id, tag.Id);

        // Batch assign to item 1 and item 2 (item 1 should be ignored without error)
        var result = await _repository.AssignToMediaItemsAsync([_item.Id, item2.Id], tag.Id);

        // The write reports the per-id outcome, not just a total (ADR 0051).
        Assert.Equal([item2.Id], result.ChangedIds);
        Assert.Equal([_item.Id], result.SkippedIds);

        var tags1 = await _repository.GetForMediaItemAsync(_item.Id);
        var tags2 = await _repository.GetForMediaItemAsync(item2.Id);

        Assert.Contains(tags1, t => t.Name == "Landscape");
        Assert.Contains(tags2, t => t.Name == "Landscape");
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

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-tags-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
