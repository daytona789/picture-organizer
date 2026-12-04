using System.IO;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class SqliteThumbnailRepositoryTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly Library _library;
    private readonly MediaItem _item;

    public SqliteThumbnailRepositoryTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();
        var libraries = new SqliteLibraryRepository(_database);
        var mediaItems = new SqliteMediaItemRepository(_database);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "photos"));
        _library = libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Photos",
            RootPath: root.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(root.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();

        _item = mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: CatalogPaths.Normalize(Path.Combine(root.FullName, "a.jpg")),
            DisplayPath: Path.Combine(root.FullName, "a.jpg"),
            DirectoryPath: root.FullName,
            FileName: "a.jpg",
            Extension: ".jpg",
            FileSizeBytes: 10,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present)).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Variants_are_stored_independently_and_upsert_overwrites()
    {
        var repository = new SqliteThumbnailRepository(_database);
        var generated = DateTimeOffset.UtcNow;

        await repository.UpsertAsync(MakeThumbnail(ThumbnailVariant.Grid, "12/v1-grid.jpg", 256, 192, generated));
        await repository.UpsertAsync(MakeThumbnail(ThumbnailVariant.Preview, "12/v1-preview.jpg", 768, 576, generated));

        var grid = await repository.FindForItemAsync(_item.Id, ThumbnailVariant.Grid);
        var preview = await repository.FindForItemAsync(_item.Id, ThumbnailVariant.Preview);
        Assert.Equal("12/v1-grid.jpg", grid?.RelativePath);
        Assert.Equal(256, grid?.WidthPx);
        Assert.Equal("12/v1-preview.jpg", preview?.RelativePath);
        Assert.Equal(768, preview?.WidthPx);

        // Regeneration replaces the row for that variant only.
        await repository.UpsertAsync(
            MakeThumbnail(ThumbnailVariant.Grid, "12/v2-grid.jpg", 256, 192, generated.AddMinutes(1)));
        grid = await repository.FindForItemAsync(_item.Id, ThumbnailVariant.Grid);
        Assert.Equal("12/v2-grid.jpg", grid?.RelativePath);
        Assert.Equal("12/v1-preview.jpg", (await repository.FindForItemAsync(_item.Id, ThumbnailVariant.Preview))?.RelativePath);
    }

    [Fact]
    public async Task FindForItem_returns_null_for_unknown_combinations()
    {
        var repository = new SqliteThumbnailRepository(_database);
        Assert.Null(await repository.FindForItemAsync(_item.Id, ThumbnailVariant.Grid));
    }

    [Fact]
    public async Task GetFileStampsForLibraryAsync_returns_bulk_dictionary()
    {
        var repository = new SqliteThumbnailRepository(_database);
        var generated = DateTimeOffset.UtcNow;
        await repository.UpsertAsync(MakeThumbnail(ThumbnailVariant.Grid, "12/v1-grid.jpg", 256, 192, generated));
        await repository.UpsertAsync(MakeThumbnail(ThumbnailVariant.Preview, "12/v1-preview.jpg", 768, 576, generated));

        var stamps = await repository.GetFileStampsForLibraryAsync(_library.Id);

        Assert.Equal(2, stamps.Count);
        Assert.True(stamps.ContainsKey((_item.Id, ThumbnailVariant.Grid)));
        Assert.True(stamps.ContainsKey((_item.Id, ThumbnailVariant.Preview)));
        Assert.Equal(_item.FileSizeBytes, stamps[(_item.Id, ThumbnailVariant.Grid)].SizeBytes);
    }

    private Thumbnail MakeThumbnail(ThumbnailVariant variant, string relativePath, int width, int height, DateTimeOffset generatedAt) => new(
        MediaItemId: _item.Id,
        Variant: variant,
        RelativePath: relativePath,
        Format: "JPEG",
        WidthPx: width,
        HeightPx: height,
        SourceFileSizeBytes: _item.FileSizeBytes,
        SourceLastWriteTimeUtc: _item.LastWriteTimeUtc,
        GeneratedAtUtc: generatedAt);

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
        }
    }
}
