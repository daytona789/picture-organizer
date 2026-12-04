using System.IO;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

public sealed class SqliteMediaMetadataRepositoryTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly Library _library;
    private readonly MediaItem _item;

    public SqliteMediaMetadataRepositoryTests()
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
            FileSizeBytes: 1234,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present)).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Upsert_inserts_then_updates_the_same_row()
    {
        var repository = new SqliteMediaMetadataRepository(_database);
        var mtime = DateTimeOffset.UtcNow;

        await repository.UpsertAsync(MakeMetadata(mtime));
        var stored = await repository.FindForItemAsync(_item.Id);
        Assert.NotNull(stored);
        Assert.Equal("TestCam", stored.CameraMake);
        Assert.Equal(800, stored.WidthPx);
        Assert.Equal(600, stored.HeightPx);
        Assert.Equal(6, stored.Orientation);
        Assert.Equal(41.9, stored.GpsLatitude);
        Assert.Equal(12.5, stored.GpsLongitude);

        // Second upsert overwrites every column (no duplicate row possible).
        await repository.UpsertAsync(MakeMetadata(mtime) with
        {
            CameraMake = null,
            CameraModel = null,
            WidthPx = 1024,
            HeightPx = 768,
            Orientation = 1,
            GpsLatitude = null,
            GpsLongitude = null,
        });

        var updated = await repository.FindForItemAsync(_item.Id);
        Assert.Null(updated?.CameraMake);
        Assert.Equal(1024, updated?.WidthPx);
        Assert.Equal(1, updated?.Orientation);
        Assert.Null(updated?.GpsLatitude);
    }

    [Fact]
    public async Task FindForItem_returns_null_when_no_row_exists()
    {
        var repository = new SqliteMediaMetadataRepository(_database);
        Assert.Null(await repository.FindForItemAsync(_item.Id));
    }

    [Fact]
    public async Task RecoverDatesFromFilenames_restores_dates_from_camera_filenames_while_preserving_exif()
    {
        var repository = new SqliteMediaMetadataRepository(_database);
        var mediaItems = new SqliteMediaItemRepository(_database);

        var downloadTimestamp = new DateTimeOffset(2026, 10, 6, 11, 53, 15, TimeSpan.Zero);

        // Item 1: Takeout photo without EXIF; dateTaken matched download mtime (2026). Filename has 2022 date.
        var item1 = await mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: CatalogPaths.Normalize(Path.Combine(_library.RootPath, "IMG_20220815_143022.jpg")),
            DisplayPath: Path.Combine(_library.RootPath, "IMG_20220815_143022.jpg"),
            DirectoryPath: _library.RootPath,
            FileName: "IMG_20220815_143022.jpg",
            Extension: ".jpg",
            FileSizeBytes: 5000,
            LastWriteTimeUtc: downloadTimestamp,
            DateAddedUtc: downloadTimestamp,
            Status: MediaItemStatus.Present));

        await repository.UpsertAsync(new MediaMetadata(
            MediaItemId: item1.Id,
            SourceFileSizeBytes: 5000,
            SourceLastWriteTimeUtc: downloadTimestamp,
            CameraMake: null,
            CameraModel: null,
            DateTakenUtc: downloadTimestamp, // Defaulted to mtime
            WidthPx: 1920,
            HeightPx: 1080,
            Orientation: 1,
            GpsLatitude: null,
            GpsLongitude: null));

        // Item 2: Genuine EXIF photo with genuine 2021 date, file written in 2026
        var genuineExifDate = new DateTimeOffset(2021, 5, 10, 8, 30, 0, TimeSpan.Zero);
        var item2 = await mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: CatalogPaths.Normalize(Path.Combine(_library.RootPath, "IMG_20210510_083000.jpg")),
            DisplayPath: Path.Combine(_library.RootPath, "IMG_20210510_083000.jpg"),
            DirectoryPath: _library.RootPath,
            FileName: "IMG_20210510_083000.jpg",
            Extension: ".jpg",
            FileSizeBytes: 5000,
            LastWriteTimeUtc: downloadTimestamp,
            DateAddedUtc: downloadTimestamp,
            Status: MediaItemStatus.Present));

        await repository.UpsertAsync(new MediaMetadata(
            MediaItemId: item2.Id,
            SourceFileSizeBytes: 5000,
            SourceLastWriteTimeUtc: downloadTimestamp,
            CameraMake: "Nikon",
            CameraModel: "D850",
            DateTakenUtc: genuineExifDate, // Real EXIF date != mtime
            WidthPx: 1920,
            HeightPx: 1080,
            Orientation: 1,
            GpsLatitude: null,
            GpsLongitude: null));

        // Item 3: File without dates in name
        var item3 = await mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: CatalogPaths.Normalize(Path.Combine(_library.RootPath, "custom_logo.jpg")),
            DisplayPath: Path.Combine(_library.RootPath, "custom_logo.jpg"),
            DirectoryPath: _library.RootPath,
            FileName: "custom_logo.jpg",
            Extension: ".jpg",
            FileSizeBytes: 2000,
            LastWriteTimeUtc: downloadTimestamp,
            DateAddedUtc: downloadTimestamp,
            Status: MediaItemStatus.Present));

        await repository.UpsertAsync(new MediaMetadata(
            MediaItemId: item3.Id,
            SourceFileSizeBytes: 2000,
            SourceLastWriteTimeUtc: downloadTimestamp,
            CameraMake: null,
            CameraModel: null,
            DateTakenUtc: downloadTimestamp,
            WidthPx: 200,
            HeightPx: 200,
            Orientation: 1,
            GpsLatitude: null,
            GpsLongitude: null));

        // Act
        var updatedCount = await repository.RecoverDatesFromFilenamesAsync(_library.Id);

        // Assert: Only item 1 was recovered
        Assert.Equal(1, updatedCount);

        var meta1 = await repository.FindForItemAsync(item1.Id);
        Assert.NotNull(meta1);
        Assert.Equal(new DateTimeOffset(2022, 8, 15, 14, 30, 22, TimeSpan.Zero), meta1.DateTakenUtc);

        var meta2 = await repository.FindForItemAsync(item2.Id);
        Assert.NotNull(meta2);
        Assert.Equal(genuineExifDate, meta2.DateTakenUtc); // Untouched

        var meta3 = await repository.FindForItemAsync(item3.Id);
        Assert.NotNull(meta3);
        Assert.Equal(downloadTimestamp, meta3.DateTakenUtc); // Untouched
    }

    [Fact]
    public async Task GetFileStampsForLibraryAsync_returns_bulk_dictionary()
    {
        var repository = new SqliteMediaMetadataRepository(_database);
        var mtime = DateTimeOffset.UtcNow;
        await repository.UpsertAsync(MakeMetadata(mtime));

        var stamps = await repository.GetFileStampsForLibraryAsync(_library.Id);

        Assert.Single(stamps);
        Assert.True(stamps.ContainsKey(_item.Id));
        Assert.Equal(1234, stamps[_item.Id].SizeBytes);
        Assert.Equal(mtime.ToUniversalTime(), stamps[_item.Id].LastWriteTimeUtc);
    }

    [Fact]
    public async Task UpsertAsync_persists_and_reads_video_duration()
    {
        var repository = new SqliteMediaMetadataRepository(_database);
        var mtime = DateTimeOffset.UtcNow;

        var metadata = new MediaMetadata(
            MediaItemId: _item.Id,
            SourceFileSizeBytes: 12345,
            SourceLastWriteTimeUtc: mtime,
            CameraMake: "Sony",
            CameraModel: "FX3",
            DateTakenUtc: mtime,
            WidthPx: 3840,
            HeightPx: 2160,
            Orientation: 1,
            GpsLatitude: null,
            GpsLongitude: null,
            DurationSeconds: 142.5);

        await repository.UpsertAsync(metadata);

        var retrieved = await repository.FindForItemAsync(_item.Id);
        Assert.NotNull(retrieved);
        Assert.Equal(142.5, retrieved.DurationSeconds);
        Assert.Equal("Sony", retrieved.CameraMake);
        Assert.Equal(3840, retrieved.WidthPx);
        Assert.Equal(2160, retrieved.HeightPx);
    }

    private MediaMetadata MakeMetadata(DateTimeOffset mtime) => new(
        MediaItemId: _item.Id,
        SourceFileSizeBytes: 1234,
        SourceLastWriteTimeUtc: mtime,
        CameraMake: "TestCam",
        CameraModel: "Model X",
        DateTakenUtc: mtime,
        WidthPx: 800,
        HeightPx: 600,
        Orientation: 6,
        GpsLatitude: 41.9,
        GpsLongitude: 12.5);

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
