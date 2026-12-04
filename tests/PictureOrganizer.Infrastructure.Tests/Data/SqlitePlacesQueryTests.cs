using System.IO;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using PictureOrganizer.Infrastructure.Places;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class SqlitePlacesQueryTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteMediaPlaceRepository _placeRepo;
    private readonly SqlitePlacesQuery _placesQuery;
    private readonly Library _library;

    public SqlitePlacesQueryTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();

        var geocoder = new OfflineReverseGeocoder();
        _placeRepo = new SqliteMediaPlaceRepository(_database, geocoder);
        _placesQuery = new SqlitePlacesQuery(_database, _placeRepo);

        var libraries = new SqliteLibraryRepository(_database);
        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "photos"));
        _library = libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Vacation",
            RootPath: root.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(root.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task SyncUnindexedPlacesAsync_indexes_items_with_gps_metadata()
    {
        var mediaItems = new SqliteMediaItemRepository(_database);
        var metaRepo = new SqliteMediaMetadataRepository(_database);

        var parisItem = await mediaItems.AddAsync(CreateItem("paris.jpg"));
        var tokyoItem = await mediaItems.AddAsync(CreateItem("tokyo.jpg"));
        var noGpsItem = await mediaItems.AddAsync(CreateItem("nogps.jpg"));

        // Paris GPS
        await metaRepo.UpsertAsync(new MediaMetadata(
            parisItem.Id, parisItem.FileSizeBytes, parisItem.LastWriteTimeUtc,
            "Apple", "iPhone", DateTimeOffset.UtcNow, 4000, 3000, 1,
            48.8566, 2.3522));

        // Tokyo GPS
        await metaRepo.UpsertAsync(new MediaMetadata(
            tokyoItem.Id, tokyoItem.FileSizeBytes, tokyoItem.LastWriteTimeUtc,
            "Sony", "A7", DateTimeOffset.UtcNow, 6000, 4000, 1,
            35.6762, 139.6503));

        // No GPS
        await metaRepo.UpsertAsync(new MediaMetadata(
            noGpsItem.Id, noGpsItem.FileSizeBytes, noGpsItem.LastWriteTimeUtc,
            "Canon", "EOS", DateTimeOffset.UtcNow, 5000, 3000, 1,
            null, null));

        var synced = await _placeRepo.SyncUnindexedPlacesAsync();
        Assert.Equal(2, synced);

        // Subsequent sync is no-op
        var secondSync = await _placeRepo.SyncUnindexedPlacesAsync();
        Assert.Equal(0, secondSync);

        var parisPlace = await _placeRepo.FindByMediaItemIdAsync(parisItem.Id);
        Assert.NotNull(parisPlace);
        Assert.Equal("France", parisPlace.CountryName);
        Assert.Equal("Paris", parisPlace.CityName);

        var tokyoPlace = await _placeRepo.FindByMediaItemIdAsync(tokyoItem.Id);
        Assert.NotNull(tokyoPlace);
        Assert.Equal("Japan", tokyoPlace.CountryName);
        Assert.Equal("Tokyo", tokyoPlace.CityName);
    }

    [Fact]
    public async Task PlacesQuery_aggregates_countries_cities_and_paged_photos()
    {
        var mediaItems = new SqliteMediaItemRepository(_database);
        var metaRepo = new SqliteMediaMetadataRepository(_database);

        var item1 = await mediaItems.AddAsync(CreateItem("eiffel.jpg"));
        var item2 = await mediaItems.AddAsync(CreateItem("louvre.jpg"));
        var item3 = await mediaItems.AddAsync(CreateItem("shibuya.jpg"));

        await metaRepo.UpsertAsync(new MediaMetadata(
            item1.Id, item1.FileSizeBytes, item1.LastWriteTimeUtc, null, null, DateTimeOffset.UtcNow, 100, 100, 1,
            48.8584, 2.2945)); // Paris
        await metaRepo.UpsertAsync(new MediaMetadata(
            item2.Id, item2.FileSizeBytes, item2.LastWriteTimeUtc, null, null, DateTimeOffset.UtcNow, 100, 100, 1,
            48.8606, 2.3376)); // Paris
        await metaRepo.UpsertAsync(new MediaMetadata(
            item3.Id, item3.FileSizeBytes, item3.LastWriteTimeUtc, null, null, DateTimeOffset.UtcNow, 100, 100, 1,
            35.6595, 139.7005)); // Tokyo

        var geotaggedTotal = await _placesQuery.GetGeotaggedCountAsync(_library.Id);
        Assert.Equal(3, geotaggedTotal);

        var countries = await _placesQuery.GetCountriesAsync(_library.Id);
        Assert.Equal(2, countries.Count);
        Assert.Equal("France", countries[0].CountryName);
        Assert.Equal(2, countries[0].PhotoCount);
        Assert.Equal("Japan", countries[1].CountryName);
        Assert.Equal(1, countries[1].PhotoCount);

        var frenchCities = await _placesQuery.GetCitiesAsync(_library.Id, "France");
        Assert.Single(frenchCities);
        Assert.Equal("Paris", frenchCities[0].CityName);
        Assert.Equal(2, frenchCities[0].PhotoCount);

        var parisPhotos = await _placesQuery.QueryPlacePhotosAsync(_library.Id, "France", "Paris", 10, 0);
        Assert.Equal(2, parisPhotos.TotalCount);
        Assert.Equal(2, parisPhotos.Entries.Count);

        var hierarchy = await _placesQuery.GetPlacesHierarchyAsync(_library.Id);
        Assert.Equal(2, hierarchy.Count);
        var franceGroup = hierarchy.First(h => h.CountryName == "France");
        Assert.Equal(2, franceGroup.TotalPhotos);
        Assert.Single(franceGroup.Cities);
    }

    private MediaItem CreateItem(string fileName) => new(
        Id: 0,
        LibraryId: _library.Id,
        NormalizedPath: CatalogPaths.Normalize(Path.Combine(_library.RootPath, fileName)),
        DisplayPath: Path.Combine(_library.RootPath, fileName),
        DirectoryPath: _library.RootPath,
        FileName: fileName,
        Extension: Path.GetExtension(fileName),
        FileSizeBytes: 1024,
        LastWriteTimeUtc: DateTimeOffset.UtcNow,
        DateAddedUtc: DateTimeOffset.UtcNow,
        Status: MediaItemStatus.Present);

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-places-tests-" + Guid.NewGuid().ToString("N"));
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
