using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Media;
using PictureOrganizer.Infrastructure.Data;
using PictureOrganizer.Infrastructure.Jobs;
using PictureOrganizer.Infrastructure.Metadata;
using PictureOrganizer.Infrastructure.Thumbnails;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Metadata;

public sealed class GooglePhotosSidecarReaderTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly GooglePhotosSidecarReader _reader;

    public GooglePhotosSidecarReaderTests()
    {
        _reader = new GooglePhotosSidecarReader(NullLogger<GooglePhotosSidecarReader>.Instance);
    }

    [Fact]
    public void Locates_primary_supplemental_metadata_sidecar()
    {
        var photoPath = Path.Combine(_tempRoot, "DSC03024.JPG");
        File.WriteAllText(photoPath, "photo-content");

        var sidecarPath = Path.Combine(_tempRoot, "DSC03024.JPG.supplemental-metadata.json");
        File.WriteAllText(sidecarPath, "{}");

        var resolved = _reader.TryFindSidecarPath(photoPath);
        Assert.Equal(sidecarPath, resolved);
    }

    [Fact]
    public void Locates_secondary_json_sidecar()
    {
        var photoPath = Path.Combine(_tempRoot, "IMG_1234.png");
        File.WriteAllText(photoPath, "photo-content");

        var sidecarPath = Path.Combine(_tempRoot, "IMG_1234.png.json");
        File.WriteAllText(sidecarPath, "{}");

        var resolved = _reader.TryFindSidecarPath(photoPath);
        Assert.Equal(sidecarPath, resolved);
    }

    [Fact]
    public void Locates_name_without_extension_json_sidecar()
    {
        var photoPath = Path.Combine(_tempRoot, "IMG_5678.jpg");
        File.WriteAllText(photoPath, "photo-content");

        var sidecarPath = Path.Combine(_tempRoot, "IMG_5678.json");
        File.WriteAllText(sidecarPath, "{}");

        var resolved = _reader.TryFindSidecarPath(photoPath);
        Assert.Equal(sidecarPath, resolved);
    }

    [Fact]
    public void Locates_numbered_duplicate_sidecars()
    {
        // Google Takeout often exports photo(1).jpg with sidecar photo.jpg(1).json
        var photoPath = Path.Combine(_tempRoot, "Vacation(1).jpg");
        File.WriteAllText(photoPath, "photo-content");

        var sidecarPath = Path.Combine(_tempRoot, "Vacation.jpg(1).json");
        File.WriteAllText(sidecarPath, "{}");

        var resolved = _reader.TryFindSidecarPath(photoPath);
        Assert.Equal(sidecarPath, resolved);
    }

    [Fact]
    public void Locates_truncated_filename_sidecars()
    {
        var longBase = "this_is_a_very_long_filename_that_google_photos_takeout_truncates_at_fifty_chars";
        var photoPath = Path.Combine(_tempRoot, longBase + ".jpg");
        File.WriteAllText(photoPath, "photo-content");

        // Takeout truncates to ~47 chars and appends .json
        var truncatedName = longBase[..45] + ".json";
        var sidecarPath = Path.Combine(_tempRoot, truncatedName);
        File.WriteAllText(sidecarPath, "{}");

        var resolved = _reader.TryFindSidecarPath(photoPath);
        Assert.Equal(sidecarPath, resolved);
    }

    [Fact]
    public void Parses_full_takeout_metadata_successfully()
    {
        var sidecarPath = Path.Combine(_tempRoot, "sample.json");
        var json = """
            {
              "title": "sample.jpg",
              "description": "Fun day at the park",
              "imageViews": "12",
              "creationTime": {
                "timestamp": "1620000000",
                "formatted": "May 3, 2021, 12:00:00 AM UTC"
              },
              "photoTakenTime": {
                "timestamp": "1619999000",
                "formatted": "May 2, 2021, 11:43:20 PM UTC"
              },
              "geoData": {
                "latitude": 51.2194,
                "longitude": 4.4025,
                "altitude": 15.5,
                "latitudeSpan": 0.0,
                "longitudeSpan": 0.0
              },
              "people": [
                { "name": "Dafne Deltombe" },
                { "name": "Laia Deltombe" }
              ],
              "favorited": true
            }
            """;
        File.WriteAllText(sidecarPath, json);

        var meta = _reader.ReadSidecar(sidecarPath);
        Assert.NotNull(meta);
        Assert.Equal("sample.jpg", meta.Title);
        Assert.Equal("Fun day at the park", meta.Description);
        Assert.True(meta.IsFavorite);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1619999000), meta.PhotoTakenTimeUtc);
        Assert.NotNull(meta.GpsLatitude);
        Assert.Equal(51.2194, meta.GpsLatitude.Value, precision: 4);
        Assert.NotNull(meta.GpsLongitude);
        Assert.Equal(4.4025, meta.GpsLongitude.Value, precision: 4);
        Assert.NotNull(meta.GpsAltitude);
        Assert.Equal(15.5, meta.GpsAltitude.Value, precision: 1);
        Assert.Equal(["Dafne Deltombe", "Laia Deltombe"], meta.People);
    }

    [Fact]
    public void Ignores_zero_coordinates_in_geoData()
    {
        var sidecarPath = Path.Combine(_tempRoot, "zero_coords.json");
        var json = """
            {
              "geoData": {
                "latitude": 0.0,
                "longitude": 0.0,
                "altitude": 0.0
              }
            }
            """;
        File.WriteAllText(sidecarPath, json);

        var meta = _reader.ReadSidecar(sidecarPath);
        Assert.NotNull(meta);
        Assert.Null(meta.GpsLatitude);
        Assert.Null(meta.GpsLongitude);
        Assert.Null(meta.GpsAltitude);
    }

    [Fact]
    public void Reads_album_metadata_json_correctly()
    {
        var albumDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "Amsterdam Trip"));
        var metadataPath = Path.Combine(albumDir.FullName, "metadata.json");
        var json = """
            {
              "title": "Amsterdam Trip 2022",
              "description": "Weekend in Amsterdam with family",
              "date": {
                "timestamp": "1650000000",
                "formatted": "Apr 15, 2022, 4:00:00 AM UTC"
              }
            }
            """;
        File.WriteAllText(metadataPath, json);

        var album = _reader.ReadAlbumMetadata(albumDir.FullName);
        Assert.NotNull(album);
        Assert.Equal("Amsterdam Trip 2022", album.Title);
        Assert.Equal("Weekend in Amsterdam with family", album.Description);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1650000000), album.DateUtc);
    }

    [Fact]
    public void Excludes_chronological_and_system_folders_from_album_metadata()
    {
        var yearDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "Photos from 2018"));
        File.WriteAllText(Path.Combine(yearDir.FullName, "metadata.json"), "{\"title\":\"Photos from 2018\"}");

        var trashDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "Trash"));
        File.WriteAllText(Path.Combine(trashDir.FullName, "metadata.json"), "{\"title\":\"Trash\"}");

        Assert.Null(_reader.ReadAlbumMetadata(yearDir.FullName));
        Assert.Null(_reader.ReadAlbumMetadata(trashDir.FullName));
    }

    [Fact]
    public void Detects_takeout_directory_accurately()
    {
        var takeoutRoot = Directory.CreateDirectory(Path.Combine(_tempRoot, "Google Photos"));
        var albumSub = Directory.CreateDirectory(Path.Combine(takeoutRoot.FullName, "Vacation"));
        File.WriteAllText(Path.Combine(albumSub.FullName, "metadata.json"), "{\"title\":\"Vacation\"}");

        Assert.True(GooglePhotosSidecarReader.IsTakeoutDirectory(takeoutRoot.FullName));

        var plainDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "Regular Photos"));
        Assert.False(GooglePhotosSidecarReader.IsTakeoutDirectory(plainDir.FullName));
    }

    [Fact]
    public async Task MediaProcessingService_enriches_item_with_sidecar_and_album_data()
    {
        var dbPath = Path.Combine(_tempRoot, "test_catalog.db");
        var db = new SqliteCatalogDatabase(dbPath);
        db.Initialize();

        var libraries = new SqliteLibraryRepository(db);
        var mediaItems = new SqliteMediaItemRepository(db);
        var metadataRepo = new SqliteMediaMetadataRepository(db);
        var thumbRepo = new SqliteThumbnailRepository(db);
        var albums = new SqliteAlbumRepository(db);
        var persons = new SqlitePersonRepository(db);
        var tags = new SqliteTagRepository(db);

        var albumDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "Takeout", "Ardennen"));
        File.WriteAllText(Path.Combine(albumDir.FullName, "metadata.json"), "{\"title\":\"Ardennen Trip\"}");

        var photoPath = Path.Combine(albumDir.FullName, "IMG_001.png");
        // Write a minimal valid 1x1 PNG
        byte[] pngBytes = [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
            0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
            0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
            0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
            0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00,
            0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
            0x42, 0x60, 0x82
        ];
        File.WriteAllBytes(photoPath, pngBytes);

        var sidecarPath = Path.Combine(albumDir.FullName, "IMG_001.png.supplemental-metadata.json");
        var sidecarJson = """
            {
              "photoTakenTime": {
                "timestamp": "1500000000"
              },
              "geoData": {
                "latitude": 50.412,
                "longitude": 5.867,
                "altitude": 400.0
              },
              "people": [
                { "name": "Raquel Pinales" }
              ],
              "favorited": true
            }
            """;
        File.WriteAllText(sidecarPath, sidecarJson);

        var lib = await libraries.CreateAsync(new Library(
            0,
            "Takeout",
            Path.Combine(_tempRoot, "Takeout"),
            CatalogPaths.Normalize(Path.Combine(_tempRoot, "Takeout")),
            DateTimeOffset.UtcNow));

        var fi = new FileInfo(photoPath);
        var item = await mediaItems.AddAsync(new MediaItem(
            0,
            lib.Id,
            CatalogPaths.Normalize(photoPath),
            photoPath,
            albumDir.FullName,
            "IMG_001.png",
            ".png",
            fi.Length,
            fi.LastWriteTimeUtc,
            DateTimeOffset.UtcNow,
            MediaItemStatus.Present));

        var cacheDir = Path.Combine(_tempRoot, "cache");
        var paths = new FakePaths(cacheDir);

        var processingService = new MediaProcessingService(
            mediaItems,
            metadataRepo,
            thumbRepo,
            new ExifMetadataReader(NullLogger<ExifMetadataReader>.Instance),
            new MagickThumbnailGenerator(),
            paths,
            NullLogger<MediaProcessingService>.Instance,
            _reader,
            albums,
            persons,
            tags);

        var result = await processingService.ProcessLibraryAsync(lib.Id, null, CancellationToken.None);
        Assert.True(result.Succeeded);
        Assert.Equal(1, result.ProcessedCount);

        // 1. Verify DateTaken and GPS populated from sidecar
        var metadata = await metadataRepo.FindForItemAsync(item.Id, CancellationToken.None);
        Assert.NotNull(metadata);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1500000000), metadata.DateTakenUtc);
        Assert.NotNull(metadata.GpsLatitude);
        Assert.Equal(50.412, metadata.GpsLatitude.Value, precision: 3);
        Assert.NotNull(metadata.GpsLongitude);
        Assert.Equal(5.867, metadata.GpsLongitude.Value, precision: 3);

        // 2. Verify Favorite flag populated
        var updatedItem = await mediaItems.FindByIdAsync(item.Id, CancellationToken.None);
        Assert.NotNull(updatedItem);
        Assert.True(updatedItem.IsFavorite);

        // 3. Verify Person created and Tag assigned
        var personList = await persons.GetAllSummariesAsync(CancellationToken.None);
        Assert.Contains(personList, p => p.Name == "Raquel Pinales");

        var itemTags = await tags.GetForMediaItemAsync(item.Id, CancellationToken.None);
        Assert.Contains(itemTags, t => t.Name == "Raquel Pinales");

        // 4. Verify Album created and membership added
        var albumSummaries = await albums.GetAllSummariesAsync(CancellationToken.None);
        var ardennenAlbum = Assert.Single(albumSummaries, a => a.Name == "Ardennen Trip");
        Assert.Equal(1, ardennenAlbum.ItemCount);
    }

    [Fact]
    public async Task MediaProcessingService_creates_album_from_folder_name_when_metadata_json_is_absent()
    {
        var dbPath = Path.Combine(_tempRoot, "test_catalog_no_meta.db");
        var db = new SqliteCatalogDatabase(dbPath);
        db.Initialize();

        var libraries = new SqliteLibraryRepository(db);
        var mediaItems = new SqliteMediaItemRepository(db);
        var metadataRepo = new SqliteMediaMetadataRepository(db);
        var thumbRepo = new SqliteThumbnailRepository(db);
        var albums = new SqliteAlbumRepository(db);

        var takeoutRoot = Directory.CreateDirectory(Path.Combine(_tempRoot, "TakeoutSplit"));
        var albumDir = Directory.CreateDirectory(Path.Combine(takeoutRoot.FullName, "Summer in Barcelona"));
        var chronoDir = Directory.CreateDirectory(Path.Combine(takeoutRoot.FullName, "Photos from 2021"));

        byte[] pngBytes = [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
            0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
            0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
            0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
            0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00,
            0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
            0x42, 0x60, 0x82
        ];

        var albumPhotoPath = Path.Combine(albumDir.FullName, "IMG_100.png");
        File.WriteAllBytes(albumPhotoPath, pngBytes);

        var chronoPhotoPath = Path.Combine(chronoDir.FullName, "IMG_200.png");
        File.WriteAllBytes(chronoPhotoPath, pngBytes);

        var lib = await libraries.CreateAsync(new Library(
            0, "TakeoutSplit", takeoutRoot.FullName, CatalogPaths.Normalize(takeoutRoot.FullName), DateTimeOffset.UtcNow));

        var fi1 = new FileInfo(albumPhotoPath);
        await mediaItems.AddAsync(new MediaItem(
            0, lib.Id, CatalogPaths.Normalize(albumPhotoPath), albumPhotoPath, albumDir.FullName,
            "IMG_100.png", ".png", fi1.Length, fi1.LastWriteTimeUtc, DateTimeOffset.UtcNow, MediaItemStatus.Present));

        var fi2 = new FileInfo(chronoPhotoPath);
        await mediaItems.AddAsync(new MediaItem(
            0, lib.Id, CatalogPaths.Normalize(chronoPhotoPath), chronoPhotoPath, chronoDir.FullName,
            "IMG_200.png", ".png", fi2.Length, fi2.LastWriteTimeUtc, DateTimeOffset.UtcNow, MediaItemStatus.Present));

        var processingService = new MediaProcessingService(
            mediaItems,
            metadataRepo,
            thumbRepo,
            new ExifMetadataReader(NullLogger<ExifMetadataReader>.Instance),
            new MagickThumbnailGenerator(),
            new FakePaths(Path.Combine(_tempRoot, "cache_split")),
            NullLogger<MediaProcessingService>.Instance,
            _reader,
            albums,
            libraryRepository: libraries);

        var result = await processingService.ProcessLibraryAsync(lib.Id, null, CancellationToken.None);
        Assert.True(result.Succeeded);
        Assert.Equal(2, result.ProcessedCount);

        var summaries = await albums.GetAllSummariesAsync();
        var barcelona = Assert.Single(summaries);
        Assert.Equal("Summer in Barcelona", barcelona.Name);
        Assert.Equal(1, barcelona.ItemCount);
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best effort cleanup in tests
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-takeout-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class FakePaths(string cache) : IApplicationPaths
    {
        public string RootDirectory => cache;
        public string DataDirectory => cache;
        public string CacheDirectory => cache;
        public string LogsDirectory => Path.Combine(cache, "logs");
        public string ThumbnailCacheDirectory => Path.Combine(cache, "thumbs");
        public string CatalogDatabasePath => Path.Combine(cache, "catalog.db");
        public string ModelsDirectory => Path.Combine(cache, "models");
        public string BackupsDirectory => Path.Combine(cache, "backups");
        public string ExportsDirectory => Path.Combine(cache, "exports");
    }
}
