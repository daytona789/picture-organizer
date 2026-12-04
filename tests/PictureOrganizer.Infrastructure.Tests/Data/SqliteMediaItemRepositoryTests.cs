using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class SqliteMediaItemRepositoryTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteLibraryRepository _libraries;
    private readonly SqliteMediaItemRepository _repository;
    private readonly Library _library;

    public SqliteMediaItemRepositoryTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();
        _libraries = new SqliteLibraryRepository(_database);
        _repository = new SqliteMediaItemRepository(_database);
        _library = _libraries.CreateAsync(MakeLibrary("Test", @"C:\photos")).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Add_assigns_an_id_and_every_field_roundtrips()
    {
        var item = await _repository.AddAsync(MakeItem("IMG_0001.JPG"));

        Assert.True(item.Id > 0);

        var loaded = await _repository.FindByIdAsync(item.Id);
        Assert.NotNull(loaded);
        Assert.Equal(_library.Id, loaded.LibraryId);
        Assert.Equal(item.NormalizedPath, loaded.NormalizedPath);
        Assert.Equal(item.DisplayPath, loaded.DisplayPath);
        Assert.Equal(item.DirectoryPath, loaded.DirectoryPath);
        Assert.Equal(item.FileName, loaded.FileName);
        Assert.Equal(".JPG", loaded.Extension);
        Assert.Equal(12_345, loaded.FileSizeBytes);
        Assert.Equal(item.LastWriteTimeUtc, loaded.LastWriteTimeUtc);
        Assert.Equal(item.DateAddedUtc, loaded.DateAddedUtc);
        Assert.Equal(MediaItemStatus.Present, loaded.Status);
    }

    [Fact]
    public async Task Lookup_by_path_is_case_and_slash_insensitive()
    {
        await _repository.AddAsync(MakeItem("Beach/Sunset.JPG"));

        var found = await _repository.FindByNormalizedPathAsync(
            _library.Id,
            @"c:\photos\beach\sunset.jpg");

        Assert.NotNull(found);
        Assert.Equal("Sunset.JPG", found.FileName);
    }

    [Fact]
    public async Task Duplicate_path_within_one_library_is_rejected()
    {
        await _repository.AddAsync(MakeItem("dup.jpg"));

        await Assert.ThrowsAsync<DuplicateEntityException>(() => _repository.AddAsync(MakeItem("DUP.JPG")));
    }

    [Fact]
    public async Task Same_path_in_different_libraries_is_allowed()
    {
        var otherLibrary = await _libraries.CreateAsync(MakeLibrary("Archive", @"D:\archive"));
        await _repository.AddAsync(MakeItem("shot.jpg"));

        var added = await _repository.AddAsync(MakeItem("shot.jpg", otherLibrary));

        Assert.NotEqual(_library.Id, added.LibraryId);
        Assert.Equal(1, await _repository.CountForLibraryAsync(_library.Id));
        Assert.Equal(1, await _repository.CountForLibraryAsync(otherLibrary.Id));
    }

    [Fact]
    public async Task Foreign_keys_are_enforced_for_unknown_libraries()
    {
        var orphan = MakeItem("orphan.jpg") with { LibraryId = long.MaxValue };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.AddAsync(orphan));
    }

    [Fact]
    public async Task SetStatus_marks_an_item_missing_and_persists()
    {
        var item = await _repository.AddAsync(MakeItem("gone.jpg"));

        await _repository.SetStatusAsync(item.Id, MediaItemStatus.Missing);

        var missing = await _repository.FindByIdAsync(item.Id);
        Assert.Equal(MediaItemStatus.Missing, missing?.Status);

        await _repository.SetStatusAsync(item.Id, MediaItemStatus.Present);
        var present = await _repository.FindByIdAsync(item.Id);
        Assert.Equal(MediaItemStatus.Present, present?.Status);
    }

    [Fact]
    public async Task AddRange_persists_a_batch_atomically_with_new_ids()
    {
        var items = new[]
        {
            MakeItem("batch1.jpg"),
            MakeItem("batch2.jpg"),
            MakeItem("Beach\\Sunset.jpg"),
        };

        await _repository.AddRangeAsync(items);

        Assert.Equal(3, await _repository.CountForLibraryAsync(_library.Id));
        var loaded = (await _repository.GetAllForLibraryAsync(_library.Id)).ToDictionary(entry => entry.FileName);
        Assert.True(loaded["batch1.jpg"].Id > 0);
        Assert.Equal(MediaItemStatus.Present, loaded["batch2.jpg"].Status);
        Assert.Equal("Sunset.jpg", loaded["Sunset.jpg"].FileName);
    }

    [Fact]
    public async Task AddRange_with_a_duplicate_path_rejects_the_whole_batch()
    {
        await _repository.AddAsync(MakeItem("existing.jpg"));

        await Assert.ThrowsAnyAsync<Exception>(
            () => _repository.AddRangeAsync([MakeItem("fresh.jpg"), MakeItem("EXISTING.JPG")]));

        // The fresh item must not have leaked through partial application.
        Assert.Equal(1, await _repository.CountForLibraryAsync(_library.Id));
        Assert.Null(await _repository.FindByNormalizedPathAsync(_library.Id, @"C:\photos\fresh.jpg"));
    }

    [Fact]
    public async Task RecordObservations_updates_a_batch_in_one_go()
    {
        var first = await _repository.AddAsync(MakeItem("observed1.jpg"));
        var second = await _repository.AddAsync(MakeItem("observed2.jpg"));

        var mtime = new DateTimeOffset(2030, 2, 3, 4, 5, 6, TimeSpan.Zero);
        await _repository.RecordObservationsAsync(
        [
            new MediaObservation(first.Id, 111, mtime, MediaItemStatus.Present),
            new MediaObservation(second.Id, 222, mtime, MediaItemStatus.Present),
        ]);

        Assert.Equal(111, (await _repository.FindByIdAsync(first.Id))!.FileSizeBytes);
        Assert.Equal(222, (await _repository.FindByIdAsync(second.Id))!.FileSizeBytes);
        Assert.Equal(mtime, (await _repository.FindByIdAsync(second.Id))!.LastWriteTimeUtc);
    }

    [Fact]
    public async Task RecordObservations_with_an_unknown_id_throws_and_applies_nothing()
    {
        var item = await _repository.AddAsync(MakeItem("rollback.jpg"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _repository.RecordObservationsAsync(
            [
                new MediaObservation(item.Id, 999, item.LastWriteTimeUtc, MediaItemStatus.Present),
                new MediaObservation(long.MaxValue, 999, item.LastWriteTimeUtc, MediaItemStatus.Present),
            ]));

        var loaded = await _repository.FindByIdAsync(item.Id);
        Assert.Equal(item.FileSizeBytes, loaded!.FileSizeBytes);
    }

    [Fact]
    public async Task SetStatuses_marks_a_batch_missing_after_reconciliation()
    {
        var first = await _repository.AddAsync(MakeItem("missing1.jpg"));
        var second = await _repository.AddAsync(MakeItem("missing2.jpg"));

        await _repository.SetStatusesAsync([first.Id, second.Id], MediaItemStatus.Missing);

        Assert.Equal(MediaItemStatus.Missing, (await _repository.FindByIdAsync(first.Id))?.Status);
        Assert.Equal(MediaItemStatus.Missing, (await _repository.FindByIdAsync(second.Id))?.Status);
    }

    [Fact]
    public async Task SetStatuses_with_an_unknown_id_throws_and_applies_nothing()
    {
        var item = await _repository.AddAsync(MakeItem("survivor.jpg"));

        await Assert.ThrowsAnyAsync<Exception>(
            () => _repository.SetStatusesAsync([item.Id, long.MaxValue], MediaItemStatus.Missing));

        Assert.Equal(MediaItemStatus.Present, (await _repository.FindByIdAsync(item.Id))?.Status);
    }

    [Fact]
    public async Task CountForLibrary_only_counts_that_library()
    {
        await _repository.AddAsync(MakeItem("a.jpg"));
        await _repository.AddAsync(MakeItem("b.jpg"));

        Assert.Equal(2, await _repository.CountForLibraryAsync(_library.Id));
    }

    [Fact]
    public async Task GetAllForLibrary_returns_rows_in_identity_order()
    {
        await _repository.AddAsync(MakeItem("z.jpg"));
        await _repository.AddAsync(MakeItem("a.jpg"));

        var all = await _repository.GetAllForLibraryAsync(_library.Id);

        Assert.Equal(2, all.Count);
        Assert.True(
            string.Compare(all[0].NormalizedPath, all[1].NormalizedPath, StringComparison.OrdinalIgnoreCase) < 0);
    }

    [Fact]
    public async Task RecordObservation_updates_attributes_and_status()
    {
        var item = await _repository.AddAsync(MakeItem("watched.jpg"));
        var observedAt = DateTimeOffset.UtcNow;

        await _repository.RecordObservationAsync(item.Id, 999, observedAt, MediaItemStatus.Present);

        var loaded = (await _repository.FindByIdAsync(item.Id))!;
        Assert.Equal(999, loaded.FileSizeBytes);
        Assert.Equal(observedAt.ToUniversalTime(), loaded.LastWriteTimeUtc);
        Assert.Equal(MediaItemStatus.Present, loaded.Status);
    }

    [Fact]
    public async Task RecordObservation_for_unknown_id_throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _repository.RecordObservationAsync(long.MaxValue, 1, DateTimeOffset.UtcNow, MediaItemStatus.Present));
    }

    private static Library MakeLibrary(string name, string rootPath) => new(
        Id: 0,
        Name: name,
        RootPath: rootPath,
        NormalizedRootPath: CatalogPaths.Normalize(rootPath),
        CreatedAtUtc: DateTimeOffset.UtcNow);

    private MediaItem MakeItem(string relativePath, Library? library = null)
    {
        var targetLibrary = library ?? _library;
        var fullPath = Path.Combine(targetLibrary.RootPath, relativePath);
        return new MediaItem(
            Id: 0,
            LibraryId: targetLibrary.Id,
            NormalizedPath: CatalogPaths.Normalize(fullPath),
            DisplayPath: fullPath,
            DirectoryPath: CatalogPaths.Normalize(Path.GetDirectoryName(fullPath)!),
            FileName: Path.GetFileName(fullPath),
            Extension: Path.GetExtension(fullPath),
            FileSizeBytes: 12_345,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present);
    }

    [Fact]
    public async Task Favorite_flag_round_trips()
    {
        var item = await _repository.AddAsync(MakeItem("a.jpg"));

        Assert.False(item.IsFavorite);
        await _repository.SetFavoriteAsync(item.Id, true);

        Assert.True((await _repository.FindByIdAsync(item.Id))?.IsFavorite);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.SetFavoriteAsync(-5, true));
    }

    [Fact]
    public async Task Rating_round_trips_and_enforces_range()
    {
        var item = await _repository.AddAsync(MakeItem("a.jpg"));

        Assert.Null(item.Rating);
        await _repository.SetRatingAsync(item.Id, 4);
        Assert.Equal(4, (await _repository.FindByIdAsync(item.Id))?.Rating);

        await _repository.SetRatingAsync(item.Id, null); // Clearing is legal.
        Assert.Null((await _repository.FindByIdAsync(item.Id))?.Rating);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _repository.SetRatingAsync(item.Id, 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _repository.SetRatingAsync(item.Id, 6));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _repository.SetRatingAsync(-5, 3));
    }

    [Fact]
    public async Task Scan_observations_never_touch_favorite_or_rating()
    {
        var item = await _repository.AddAsync(MakeItem("a.jpg"));
        await _repository.SetFavoriteAsync(item.Id, true);
        await _repository.SetRatingAsync(item.Id, 5);

        // A scan re-observing the same file updates size/mtime/status only.
        var observedAt = DateTimeOffset.UtcNow;
        await _repository.RecordObservationAsync(item.Id, 9999, observedAt, MediaItemStatus.Present);

        var stored = await _repository.FindByIdAsync(item.Id);
        Assert.True(stored?.IsFavorite);
        Assert.Equal(5, stored?.Rating);
        Assert.Equal(9999, stored?.FileSizeBytes);
    }

    [Fact]
    public async Task SetFavoritesAsync_and_SetRatingsAsync_batch_update_multiple_items_atomically()
    {
        var item1 = await _repository.AddAsync(MakeItem("batch1.jpg"));
        var item2 = await _repository.AddAsync(MakeItem("batch2.jpg"));
        var item3 = await _repository.AddAsync(MakeItem("batch3.jpg"));

        long[] ids = [item1.Id, item2.Id, item3.Id];

        // Batch set favorite
        var favoriteResult = await _repository.SetFavoritesAsync(ids, true);

        // Every existing row is reported as changed; an unknown id is reported as skipped.
        Assert.Equal(ids, favoriteResult.ChangedIds);
        Assert.Empty(favoriteResult.SkippedIds);

        Assert.True((await _repository.FindByIdAsync(item1.Id))?.IsFavorite);
        Assert.True((await _repository.FindByIdAsync(item2.Id))?.IsFavorite);
        Assert.True((await _repository.FindByIdAsync(item3.Id))?.IsFavorite);

        var missingId = item3.Id + 1000;
        var withMissingResult = await _repository.SetFavoritesAsync([item1.Id, missingId], true);
        Assert.Equal([item1.Id], withMissingResult.ChangedIds);
        Assert.Equal([missingId], withMissingResult.SkippedIds);

        // Batch set rating
        var ratingResult = await _repository.SetRatingsAsync(ids, 4);
        Assert.Equal(3, ratingResult.ChangedCount);
        Assert.Equal(0, ratingResult.SkippedCount);
        Assert.Equal(4, (await _repository.FindByIdAsync(item1.Id))?.Rating);
        Assert.Equal(4, (await _repository.FindByIdAsync(item2.Id))?.Rating);
        Assert.Equal(4, (await _repository.FindByIdAsync(item3.Id))?.Rating);

        // Batch clear rating
        await _repository.SetRatingsAsync(ids, null);
        Assert.Null((await _repository.FindByIdAsync(item1.Id))?.Rating);
        Assert.Null((await _repository.FindByIdAsync(item2.Id))?.Rating);
        Assert.Null((await _repository.FindByIdAsync(item3.Id))?.Rating);
    }

    [Fact]
    public async Task Cancelled_batch_update_rolls_back_every_row()
    {
        var item1 = await _repository.AddAsync(MakeItem("cancel1.jpg"));
        var item2 = await _repository.AddAsync(MakeItem("cancel2.jpg"));

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _repository.SetFavoritesAsync([item1.Id, item2.Id], true, cts.Token));

        // The bulk UPDATE is one transaction: cancelling it leaves every row untouched.
        Assert.False((await _repository.FindByIdAsync(item1.Id))?.IsFavorite);
        Assert.False((await _repository.FindByIdAsync(item2.Id))?.IsFavorite);
    }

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
