using System.IO;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class SqliteVisionSuggestionRepositoryTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly Library _library;
    private readonly MediaItem _itemA;
    private readonly MediaItem _itemB;
    private readonly SqliteVisionSuggestionRepository _repository;

    public SqliteVisionSuggestionRepositoryTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();
        var libraries = new SqliteLibraryRepository(_database);
        var mediaItems = new SqliteMediaItemRepository(_database);
        _repository = new SqliteVisionSuggestionRepository(_database);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "photos"));
        _library = libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Photos",
            RootPath: root.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(root.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();

        _itemA = AddItem(mediaItems, _library.Id, "a.jpg");
        _itemB = AddItem(mediaItems, _library.Id, "b.jpg");
    }

    [Fact]
    public async Task Replace_pending_stores_caption_and_deduplicated_tags()
    {
        await _repository.ReplacePendingAsync(_itemA.Id, "A sunny beach", ["Sea", "sand", "sea"], "test-model");

        var rows = await _repository.GetForMediaItemAsync(_itemA.Id);

        Assert.Equal(3, rows.Count); // 1 caption + 2 unique tags ("sea" duplicate ignored).
        Assert.Equal(VisionSuggestionKind.Caption, rows[0].Kind);
        Assert.Equal("A sunny beach", rows[0].Content);
        Assert.Equal(VisionSuggestionStatus.Pending, rows[0].Status);
        Assert.Equal("test-model", rows[0].ModelId);
        Assert.Null(rows[0].DecidedAtUtc);
        Assert.All(rows.Skip(1), row => Assert.Equal(VisionSuggestionKind.Tag, row.Kind));
    }

    [Fact]
    public async Task Replace_pending_removes_old_pendings_but_keeps_decisions()
    {
        await _repository.ReplacePendingAsync(_itemA.Id, null, ["old-tag"], "m1");
        var firstPass = await _repository.GetForMediaItemAsync(_itemA.Id);
        await _repository.DecideAsync(firstPass[0].Id, VisionSuggestionStatus.Rejected);

        await _repository.ReplacePendingAsync(_itemA.Id, "new caption", ["new-tag"], "m2");
        var rows = await _repository.GetForMediaItemAsync(_itemA.Id);

        // The rejected decision survives; only pendings were replaced.
        Assert.Equal(3, rows.Count);
        Assert.Contains(rows, row => row.Status == VisionSuggestionStatus.Pending && row.Content == "new caption");
        Assert.Contains(rows, row => row.Status == VisionSuggestionStatus.Pending && row.Content == "new-tag");
        Assert.Contains(rows, row => row.Status == VisionSuggestionStatus.Rejected && row.Content == "old-tag");
    }

    [Fact]
    public async Task Only_one_pending_caption_can_exist_per_picture()
    {
        await _repository.ReplacePendingAsync(_itemA.Id, "first", [], "m");

        // Direct second pending insert would violate the partial unique index;
        // the repository path deletes first, so simulate a rogue insert instead.
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(async () =>
        {
            await using var connection = _database.OpenConnection();
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO vision_suggestion (media_item_id, kind, content, status, model_id, created_at_utc)
                VALUES ($item, 'Caption', 'rogue', 'Pending', 'm', '2026-01-01T00:00:00.0000000+00:00');
                """;
            command.Parameters.AddWithValue("$item", _itemA.Id);
            await command.ExecuteNonQueryAsync();
        });
    }

    [Fact]
    public async Task Decide_sets_status_and_timestamp()
    {
        await _repository.ReplacePendingAsync(_itemA.Id, "caption", ["tag"], "m");
        var rows = await _repository.GetForMediaItemAsync(_itemA.Id);

        var accepted = await _repository.DecideAsync(
            rows.Single(row => row.Kind == VisionSuggestionKind.Caption).Id, VisionSuggestionStatus.Accepted);
        var rejected = await _repository.DecideAsync(
            rows.Single(row => row.Kind == VisionSuggestionKind.Tag).Id, VisionSuggestionStatus.Rejected);

        Assert.Equal(VisionSuggestionStatus.Accepted, accepted.Status);
        Assert.NotNull(accepted.DecidedAtUtc);
        Assert.Equal(VisionSuggestionStatus.Rejected, rejected.Status);
        Assert.NotNull(rejected.DecidedAtUtc);
    }

    [Fact]
    public async Task Decide_on_unknown_id_throws()
    {
        await Assert.ThrowsAsync<DuplicateEntityException>(
            () => _repository.DecideAsync(9999, VisionSuggestionStatus.Accepted));
    }

    [Fact]
    public async Task Accepted_caption_is_returned_newest_decision_first()
    {
        await _repository.ReplacePendingAsync(_itemA.Id, "older caption", [], "m");
        var rows = await _repository.GetForMediaItemAsync(_itemA.Id);
        await _repository.DecideAsync(rows[0].Id, VisionSuggestionStatus.Accepted);

        await _repository.ReplacePendingAsync(_itemA.Id, "newer caption", [], "m");
        var newerRows = await _repository.GetForMediaItemAsync(_itemA.Id);
        await _repository.DecideAsync(newerRows[0].Id, VisionSuggestionStatus.Accepted);

        var caption = await _repository.GetAcceptedCaptionAsync(_itemA.Id);

        Assert.Equal("newer caption", caption);
    }

    [Fact]
    public async Task Pending_items_are_listed_before_decided_ones()
    {
        await _repository.ReplacePendingAsync(_itemA.Id, null, ["kept"], "m");
        var rows = await _repository.GetForMediaItemAsync(_itemA.Id);
        await _repository.DecideAsync(rows[0].Id, VisionSuggestionStatus.Accepted);
        await _repository.ReplacePendingAsync(_itemA.Id, null, ["fresh-1", "fresh-2"], "m");

        var ordered = await _repository.GetForMediaItemAsync(_itemA.Id);

        Assert.Equal([VisionSuggestionStatus.Pending, VisionSuggestionStatus.Pending, VisionSuggestionStatus.Accepted],
            ordered.Select(row => row.Status));
    }

    [Fact]
    public async Task Suggestions_cascade_away_with_their_media_item()
    {
        await _repository.ReplacePendingAsync(_itemB.Id, "caption", ["tag"], "m");

        await using (var connection = _database.OpenConnection())
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA foreign_keys=ON; DELETE FROM media_item WHERE id = $id;";
            command.Parameters.AddWithValue("$id", _itemB.Id);
            command.ExecuteNonQuery();
        }

        Assert.Empty(await _repository.GetForMediaItemAsync(_itemB.Id));
    }

    [Fact]
    public async Task Suggestions_are_scoped_per_media_item()
    {
        await _repository.ReplacePendingAsync(_itemA.Id, "caption A", [], "m");
        await _repository.ReplacePendingAsync(_itemB.Id, null, ["tag B"], "m");

        var forA = await _repository.GetForMediaItemAsync(_itemA.Id);
        var forB = await _repository.GetForMediaItemAsync(_itemB.Id);

        Assert.Equal(["caption A"], forA.Select(row => row.Content));
        Assert.Equal(["tag B"], forB.Select(row => row.Content));
    }

    private static MediaItem AddItem(SqliteMediaItemRepository mediaItems, long libraryId, string fileName)
    {
        return mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: libraryId,
            NormalizedPath: CatalogPaths.Normalize(Path.Combine(Path.GetTempPath(), fileName)),
            DisplayPath: Path.Combine(Path.GetTempPath(), fileName),
            DirectoryPath: Path.GetTempPath(),
            FileName: fileName,
            Extension: ".jpg",
            FileSizeBytes: 100,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present)).GetAwaiter().GetResult();
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-vision-suggestion-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
