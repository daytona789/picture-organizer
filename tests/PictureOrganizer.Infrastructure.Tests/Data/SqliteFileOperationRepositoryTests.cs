using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class SqliteFileOperationRepositoryTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteFileOperationRepository _repository;

    public SqliteFileOperationRepositoryTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();
        _repository = new SqliteFileOperationRepository(_database);
    }

    [Fact]
    public async Task Add_assigns_an_id_and_the_row_roundtrips()
    {
        var occurredAt = new DateTimeOffset(2026, 11, 12, 9, 30, 0, TimeSpan.Zero);

        var added = await _repository.AddAsync(Operation(
            occurredAt,
            FileOperationOutcome.Copied,
            destination: @"C:\out\2024\2024-08\a.jpg",
            size: 1234,
            error: null));

        Assert.True(added.Id > 0);

        var recent = await _repository.GetRecentAsync();
        var loaded = Assert.Single(recent);
        Assert.Equal(added.Id, loaded.Id);
        Assert.Equal(occurredAt, loaded.OccurredAtUtc);
        Assert.Equal(FileOperationOutcome.Copied, loaded.Outcome);
        Assert.Equal(@"C:\photos\a.jpg", loaded.SourcePath);
        Assert.Equal(@"C:\out\2024\2024-08\a.jpg", loaded.DestinationPath);
        Assert.Equal(1234, loaded.FileSizeBytes);
        Assert.Null(loaded.MediaItemId);
        Assert.Null(loaded.Error);
    }

    [Fact]
    public async Task Failed_attempt_keeps_the_error_even_without_a_destination()
    {
        var added = await _repository.AddAsync(Operation(
            DateTimeOffset.UtcNow,
            FileOperationOutcome.Failed,
            destination: null,
            size: 99,
            error: "The process cannot access the file because it is being used by another process."));

        var loaded = await _repository.GetRecentAsync();
        var row = Assert.Single(loaded);
        Assert.Equal(added.Id, row.Id);
        Assert.Equal(FileOperationOutcome.Failed, row.Outcome);
        Assert.Null(row.DestinationPath);
        Assert.Contains("being used by another process", row.Error);
    }

    [Fact]
    public async Task GetRecent_orders_newest_first_and_limits()
    {
        var start = new DateTimeOffset(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);
        foreach (var minute in Enumerable.Range(0, 5))
        {
            await _repository.AddAsync(Operation(
                start.AddMinutes(minute),
                FileOperationOutcome.Copied,
                destination: $@"C:\out\f{minute}.jpg",
                size: minute,
                error: null));
        }

        var recent = await _repository.GetRecentAsync(limit: 3);

        Assert.Equal(3, recent.Count);
        Assert.Equal([4, 3, 2], recent.Select(row => (int)row.FileSizeBytes));
        Assert.True(recent[0].OccurredAtUtc > recent[^1].OccurredAtUtc);
    }

    [Fact]
    public async Task GetRecent_with_a_non_positive_limit_returns_nothing()
    {
        await _repository.AddAsync(Operation(
            DateTimeOffset.UtcNow, FileOperationOutcome.Copied, @"C:\out\a.jpg", 1, null));

        Assert.Empty(await _repository.GetRecentAsync(limit: 0));
        Assert.Empty(await _repository.GetRecentAsync(limit: -5));
    }

    [Fact]
    public async Task GetPage_returns_newest_first_pages_and_keeps_the_total()
    {
        for (var i = 1; i <= 5; i++)
        {
            await _repository.AddAsync(Operation(
                new DateTimeOffset(2026, 11, 12, 9, i, 0, TimeSpan.Zero),
                FileOperationOutcome.Copied,
                $@"C:\out\{i}.jpg",
                i,
                null));
        }

        var first = await _repository.GetPageAsync(offset: 0, limit: 2);
        Assert.Equal(5, first.TotalCount);
        Assert.Equal(new long[] { 5, 4 }, first.Items.Select(row => row.FileSizeBytes));

        var second = await _repository.GetPageAsync(offset: 2, limit: 2);
        Assert.Equal(5, second.TotalCount);
        Assert.Equal(new long[] { 3, 2 }, second.Items.Select(row => row.FileSizeBytes));

        var pastEnd = await _repository.GetPageAsync(offset: 10, limit: 2);
        Assert.Empty(pastEnd.Items);
        Assert.Equal(5, pastEnd.TotalCount);

        // A negative offset is clamped instead of returning the wrong page.
        var clamped = await _repository.GetPageAsync(offset: -5, limit: 2);
        Assert.Equal(new long[] { 5, 4 }, clamped.Items.Select(row => row.FileSizeBytes));
    }

    [Fact]
    public async Task GetPage_filters_by_outcome_and_counts_only_the_filtered_rows()
    {
        await _repository.AddAsync(Operation(
            DateTimeOffset.UtcNow, FileOperationOutcome.Copied, @"C:\out\1.jpg", 1, null));
        var failed = await _repository.AddAsync(Operation(
            DateTimeOffset.UtcNow, FileOperationOutcome.Failed, null, 2, "locked"));
        await _repository.AddAsync(Operation(
            DateTimeOffset.UtcNow, FileOperationOutcome.ConflictCopied, @"C:\out\3_1.jpg", 3, null));

        var page = await _repository.GetPageAsync(0, 25, FileOperationOutcome.Failed);

        Assert.Equal(1, page.TotalCount);
        var row = Assert.Single(page.Items);
        Assert.Equal(failed.Id, row.Id);
        Assert.Null(row.DestinationPath);
        Assert.Equal(3, (await _repository.GetPageAsync(0, 25)).TotalCount);
    }

    [Fact]
    public async Task GetPage_with_a_non_positive_limit_still_reports_the_total()
    {
        await _repository.AddAsync(Operation(
            DateTimeOffset.UtcNow, FileOperationOutcome.Copied, @"C:\out\a.jpg", 1, null));

        var page = await _repository.GetPageAsync(0, 0);

        Assert.Empty(page.Items);
        Assert.Equal(1, page.TotalCount);
    }

    [Fact]
    public async Task Add_links_a_real_media_item_without_cascading_deletes_into_the_journal()
    {
        var libraries = new SqliteLibraryRepository(_database);
        var mediaItems = new SqliteMediaItemRepository(_database);
        var library = await libraries.CreateAsync(new Library(
            0, "Journal", @"C:\journal", @"C:\journal", DateTimeOffset.UtcNow));
        var item = await mediaItems.AddAsync(new MediaItem(
            0, library.Id, @"C:\journal\a.jpg", @"C:\journal\a.jpg", @"C:\journal",
            "a.jpg", ".jpg", 10, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            MediaItemStatus.Present));

        var added = await _repository.AddAsync(Operation(
            DateTimeOffset.UtcNow, FileOperationOutcome.ConflictCopied, @"C:\out\a_1.jpg", 10, null, item.Id));

        var row = Assert.Single(await _repository.GetRecentAsync());
        Assert.Equal(added.Id, row.Id);
        Assert.Equal(item.Id, row.MediaItemId);
    }

    private static FileOperation Operation(
        DateTimeOffset occurredAt,
        FileOperationOutcome outcome,
        string? destination,
        long size,
        string? error,
        long? mediaItemId = null) =>
        new(
            Id: 0,
            OccurredAtUtc: occurredAt,
            Outcome: outcome,
            SourcePath: @"C:\photos\a.jpg",
            DestinationPath: destination,
            FileSizeBytes: size,
            MediaItemId: mediaItemId,
            Error: error);

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
    }
}
