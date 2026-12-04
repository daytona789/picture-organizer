using System.IO;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Search;

public sealed class SqliteOcrSearchTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteOcrRepository _ocrRepository;
    private readonly SqliteMediaItemRepository _mediaItems;
    private readonly SqliteSearchQuery _searchQuery;
    private readonly Library _library;

    public SqliteOcrSearchTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "po-ocr-search-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();

        _ocrRepository = new SqliteOcrRepository(_database);
        _mediaItems = new SqliteMediaItemRepository(_database);
        _searchQuery = new SqliteSearchQuery(_database);
        var libraries = new SqliteLibraryRepository(_database);

        _library = libraries.CreateAsync(new Library(
            0, "Photos", _tempRoot, CatalogPaths.Normalize(_tempRoot), DateTimeOffset.UtcNow)).GetAwaiter().GetResult();
    }

    private async Task<MediaItem> AddImageAsync(string fileName)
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
            1000,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            MediaItemStatus.Present);

        return await _mediaItems.AddAsync(item);
    }

    [Fact]
    public async Task Search_matches_text_extracted_by_ocr_even_when_filename_differs()
    {
        // Image has generic camera filename but receipt text inside photo
        var receipt = await AddImageAsync("DSC_0042.JPG");
        var landscape = await AddImageAsync("DSC_0043.JPG");

        await _ocrRepository.StoreAsync(
            receipt.Id,
            "Espresso House Cappuccino Receipt 55 SEK",
            2,
            6,
            1000,
            receipt.LastWriteTimeUtc);

        var request = new SearchRequest(
            _library.Id,
            "Cappuccino",
            FavoritesOnly: false,
            MinRating: null,
            TagId: null,
            Offset: 0,
            Limit: 20);

        var results = await _searchQuery.SearchAsync(request);

        Assert.Single(results.Entries);
        Assert.Equal(receipt.Id, results.Entries[0].MediaItemId);
    }

    [Fact]
    public async Task Search_combines_filename_and_ocr_matches_without_duplicates()
    {
        var photo1 = await AddImageAsync("Cappuccino-photo.JPG");
        var photo2 = await AddImageAsync("IMG_9999.JPG");

        await _ocrRepository.StoreAsync(
            photo1.Id,
            "Cappuccino Latte Coffee",
            1,
            3,
            1000,
            photo1.LastWriteTimeUtc);

        await _ocrRepository.StoreAsync(
            photo2.Id,
            "Cappuccino cup on table",
            1,
            4,
            1000,
            photo2.LastWriteTimeUtc);

        var request = new SearchRequest(
            _library.Id,
            "Cappuccino",
            FavoritesOnly: false,
            MinRating: null,
            TagId: null,
            Offset: 0,
            Limit: 20);

        var results = await _searchQuery.SearchAsync(request);

        Assert.Equal(2, results.Entries.Count);
        var ids = results.Entries.Select(e => e.MediaItemId).ToList();
        Assert.Contains(photo1.Id, ids);
        Assert.Contains(photo2.Id, ids);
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
