using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class SqliteLibraryRepositoryTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteLibraryRepository _repository;

    public SqliteLibraryRepositoryTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();
        _repository = new SqliteLibraryRepository(_database);
    }

    [Fact]
    public async Task Create_assigns_an_id_and_the_row_roundtrips()
    {
        var library = await _repository.CreateAsync(MakeLibrary("Pictures", @"C:\Users\demo\Pictures"));

        Assert.True(library.Id > 0);

        var loaded = await _repository.FindByIdAsync(library.Id);
        Assert.NotNull(loaded);
        Assert.Equal("Pictures", loaded.Name);
        Assert.Equal(@"C:\Users\demo\Pictures", loaded.RootPath);
        Assert.Equal(@"C:\Users\demo\Pictures", loaded.NormalizedRootPath);
        Assert.Equal(library.CreatedAtUtc.ToUniversalTime(), loaded.CreatedAtUtc);
    }

    [Fact]
    public async Task Lookup_by_root_path_is_case_and_slash_insensitive()
    {
        await _repository.CreateAsync(MakeLibrary("Photos", "C:/photos/"));

        var found = await _repository.FindByNormalizedRootPathAsync(@"c:\PHOTOS");
        Assert.NotNull(found);
        Assert.Equal(@"C:\photos", found.NormalizedRootPath);
    }

    [Fact]
    public async Task Creating_two_libraries_with_equivalent_roots_is_rejected()
    {
        await _repository.CreateAsync(MakeLibrary("First", @"C:\shared\library"));

        await Assert.ThrowsAsync<DuplicateEntityException>(
            () => _repository.CreateAsync(MakeLibrary("Second", "c:/shared/library/")));
    }

    [Fact]
    public async Task GetAll_returns_all_libraries()
    {
        await _repository.CreateAsync(MakeLibrary("Zoo", @"C:\zoo"));
        await _repository.CreateAsync(MakeLibrary("Alpha", @"C:\alpha"));

        var all = await _repository.GetAllAsync();

        Assert.Equal(2, all.Count);
        Assert.Equal("Alpha", all[0].Name); // ORDER BY name
    }

    [Fact]
    public async Task Delete_removes_library_from_catalog()
    {
        var library = await _repository.CreateAsync(MakeLibrary("Removable", @"C:\removable"));

        await _repository.DeleteAsync(library.Id);

        Assert.Null(await _repository.FindByIdAsync(library.Id));
        var all = await _repository.GetAllAsync();
        Assert.Empty(all);
    }

    [Fact]
    public async Task Delete_is_a_noop_for_nonexistent_id()
    {
        // Should not throw.
        await _repository.DeleteAsync(9999);
    }

    [Fact]
    public async Task UpdateRootPath_updates_path_and_normalized_path()
    {
        var lib = await _repository.CreateAsync(MakeLibrary("Photos", @"C:\old\path"));

        await _repository.UpdateRootPathAsync(lib.Id, "C:/new/path/");

        var updated = await _repository.FindByIdAsync(lib.Id);
        Assert.NotNull(updated);
        Assert.Equal("C:/new/path/", updated.RootPath);
        Assert.Equal(@"C:\new\path", updated.NormalizedRootPath);
    }

    [Fact]
    public async Task UpdateRootPath_rejects_duplicate_path()
    {
        await _repository.CreateAsync(MakeLibrary("First", @"C:\shared\lib1"));
        var second = await _repository.CreateAsync(MakeLibrary("Second", @"C:\shared\lib2"));

        await Assert.ThrowsAsync<DuplicateEntityException>(
            () => _repository.UpdateRootPathAsync(second.Id, @"C:\shared\lib1"));
    }

    [Fact]
    public async Task Delete_only_removes_the_specified_library()
    {
        var a = await _repository.CreateAsync(MakeLibrary("A", @"C:\a"));
        var b = await _repository.CreateAsync(MakeLibrary("B", @"C:\b"));

        await _repository.DeleteAsync(a.Id);

        Assert.Null(await _repository.FindByIdAsync(a.Id));
        Assert.NotNull(await _repository.FindByIdAsync(b.Id));
    }

    [Fact]
    public async Task Delete_cascades_all_catalog_entries_for_populated_library()
    {
        var mediaItems = new SqliteMediaItemRepository(_database);
        var metadataRepo = new SqliteMediaMetadataRepository(_database);
        var thumbRepo = new SqliteThumbnailRepository(_database);
        var generations = new SqliteScanGenerationRepository(_database);
        var jobs = new SqliteBackgroundJobRepository(_database);

        var libA = await _repository.CreateAsync(MakeLibrary("LibA", @"C:\libA"));
        var libB = await _repository.CreateAsync(MakeLibrary("LibB", @"C:\libB"));

        var itemA = await mediaItems.AddAsync(new MediaItem(
            0, libA.Id, @"C:\libA\pic1.jpg", @"C:\libA\pic1.jpg", @"C:\libA", "pic1.jpg", ".jpg", 1000, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, MediaItemStatus.Present));
        var itemB = await mediaItems.AddAsync(new MediaItem(
            0, libB.Id, @"C:\libB\pic2.jpg", @"C:\libB\pic2.jpg", @"C:\libB", "pic2.jpg", ".jpg", 2000, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, MediaItemStatus.Present));

        await metadataRepo.UpsertAsync(new MediaMetadata(itemA.Id, 1000, DateTimeOffset.UtcNow, "Canon", "EOS", DateTimeOffset.UtcNow, 800, 600, 1, 51.0, 4.0));
        await thumbRepo.UpsertAsync(new Thumbnail(itemA.Id, ThumbnailVariant.Grid, "01/1-v1-grid.jpg", "JPEG", 200, 200, 1000, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));

        var gen = await generations.AddAsync(new ScanGeneration(
            0, libA.Id, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, ScanOutcome.Completed, 1, 1, 0, 0, 0, 0));
        var job = await jobs.AddAsync(new BackgroundJob(
            0, libA.Id, BackgroundJobKind.Scan, BackgroundJobStatus.Queued, DateTimeOffset.UtcNow, null, null, 0, 0, gen.Id, null));

        // Delete library A
        await _repository.DeleteAsync(libA.Id);

        // Verify LibA is gone along with all child catalog entries
        Assert.Null(await _repository.FindByIdAsync(libA.Id));
        Assert.Null(await mediaItems.FindByIdAsync(itemA.Id));
        Assert.Null(await metadataRepo.FindForItemAsync(itemA.Id));
        Assert.Null(await thumbRepo.FindForItemAsync(itemA.Id, ThumbnailVariant.Grid));
        Assert.Null(await generations.GetLatestForLibraryAsync(libA.Id));
        Assert.Null(await jobs.FindByIdAsync(job.Id));

        // Verify LibB is completely intact
        Assert.NotNull(await _repository.FindByIdAsync(libB.Id));
        Assert.NotNull(await mediaItems.FindByIdAsync(itemB.Id));
    }

    private static Library MakeLibrary(string name, string rootPath) => new(
        Id: 0,
        Name: name,
        RootPath: rootPath,
        NormalizedRootPath: Core.Catalog.CatalogPaths.Normalize(rootPath),
        CreatedAtUtc: DateTimeOffset.UtcNow);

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
