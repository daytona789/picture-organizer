using System.IO;
using System.Text.Json;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using PictureOrganizer.Infrastructure.Maintenance;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Maintenance;

public sealed class SqliteCatalogMaintenanceServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly TestPaths _paths;
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteLibraryRepository _libraries;
    private readonly SqliteMediaItemRepository _mediaItems;
    private readonly SqliteTagRepository _tags;
    private readonly SqliteOcrRepository _ocr;
    private readonly SqliteCatalogMaintenanceService _service;

    public SqliteCatalogMaintenanceServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "po-maint-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);

        _paths = new TestPaths(_tempRoot);
        _database = new SqliteCatalogDatabase(_paths.CatalogDatabasePath);
        _database.Initialize();

        _libraries = new SqliteLibraryRepository(_database);
        _mediaItems = new SqliteMediaItemRepository(_database);
        _tags = new SqliteTagRepository(_database);
        _ocr = new SqliteOcrRepository(_database);
        _service = new SqliteCatalogMaintenanceService(_database, _paths);
    }

    [Fact]
    public async Task CheckIntegrityAsync_returns_healthy_for_initialized_database()
    {
        var result = await _service.CheckIntegrityAsync();

        Assert.True(result.IsHealthy);
        Assert.Single(result.Messages);
        Assert.Equal("ok", result.Messages[0]);
    }

    [Fact]
    public async Task VacuumAndOptimizeAsync_completes_and_returns_timing()
    {
        var result = await _service.VacuumAndOptimizeAsync();

        Assert.True(result.BytesAfter > 0);
        Assert.True(result.DurationMs >= 0);
    }

    [Fact]
    public async Task CreateBackupAsync_creates_valid_sqlite_backup_preserving_records()
    {
        var library = await _libraries.CreateAsync(new Library(0, "Photos", @"C:\photos", @"C:\photos", DateTimeOffset.UtcNow));
        var item = await _mediaItems.AddAsync(new MediaItem(
            0, library.Id, @"C:\photos\pic.jpg", @"C:\photos\pic.jpg", @"C:\photos", "pic.jpg", ".jpg",
            1024, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, MediaItemStatus.Present));

        var backupResult = await _service.CreateBackupAsync();

        Assert.True(backupResult.Succeeded);
        Assert.NotNull(backupResult.Backup);
        Assert.True(File.Exists(backupResult.Backup.FilePath));
        Assert.True(backupResult.Backup.FileSizeBytes > 0);

        // Verify the backup file is a valid independent SQLite database containing our data
        var backupDb = new SqliteCatalogDatabase(backupResult.Backup.FilePath);
        using var conn = backupDb.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM media_item;";
        var count = (long)cmd.ExecuteScalar()!;
        Assert.Equal(1L, count);
    }

    [Fact]
    public async Task GetBackupsAsync_returns_discovered_backup_files()
    {
        await _service.CreateBackupAsync();
        await Task.Delay(100); // offset for timestamp ordering
        await _service.CreateBackupAsync();

        var list = await _service.GetBackupsAsync();

        Assert.True(list.Count >= 2);
        Assert.True(File.Exists(list[0].FilePath));
    }

    [Fact]
    public async Task ExportMetadataAsync_generates_json_with_libraries_tags_and_ocr()
    {
        var library = await _libraries.CreateAsync(new Library(0, "Trip", @"C:\trip", @"C:\trip", DateTimeOffset.UtcNow));
        var item = await _mediaItems.AddAsync(new MediaItem(
            0, library.Id, @"C:\trip\sign.jpg", @"C:\trip\sign.jpg", @"C:\trip", "sign.jpg", ".jpg",
            2048, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, MediaItemStatus.Present));

        var tag = await _tags.CreateAsync("Vacation");
        await _tags.AssignToMediaItemAsync(item.Id, tag.Id);
        await _ocr.StoreAsync(item.Id, "WELCOME TO PARIS", 1, 3, 2048, DateTimeOffset.UtcNow);

        var exportResult = await _service.ExportMetadataAsync();

        Assert.True(exportResult.Succeeded);
        Assert.NotNull(exportResult.FilePath);
        Assert.True(File.Exists(exportResult.FilePath));
        Assert.Equal(1, exportResult.ItemCount);

        var json = await File.ReadAllTextAsync(exportResult.FilePath);
        var doc = JsonSerializer.Deserialize<CatalogExportData>(json);

        Assert.NotNull(doc);
        Assert.Single(doc.Libraries);
        Assert.Equal("Trip", doc.Libraries[0].Name);
        Assert.Single(doc.Items);
        Assert.Equal("sign.jpg", doc.Items[0].FileName);
        Assert.Contains("Vacation", doc.Items[0].Tags);
        Assert.Equal("WELCOME TO PARIS", doc.Items[0].OcrText);
    }

    [Fact]
    public async Task CreateBackupAsync_honours_a_new_custom_destination()
    {
        var customPath = Path.Combine(_tempRoot, "external", "drive", "my-backup.db");

        var result = await _service.CreateBackupAsync(customPath);

        Assert.True(result.Succeeded, result.Error);
        Assert.NotNull(result.Backup);
        Assert.Equal(Path.GetFullPath(customPath), result.Backup.FilePath);
        Assert.True(File.Exists(customPath));
    }

    [Fact]
    public async Task CreateBackupAsync_never_deletes_an_existing_custom_destination()
    {
        var customPath = Path.Combine(_tempRoot, "existing-backup.db");
        var sentinel = new byte[] { 9, 8, 7, 6 };
        await File.WriteAllBytesAsync(customPath, sentinel);

        var result = await _service.CreateBackupAsync(customPath);

        Assert.False(result.Succeeded);
        Assert.Contains("already exists", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(sentinel, await File.ReadAllBytesAsync(customPath));
    }

    [Fact]
    public async Task ExportMetadataAsync_honours_a_new_custom_destination()
    {
        var customPath = Path.Combine(_tempRoot, "external", "share", "catalog.json");

        var result = await _service.ExportMetadataAsync(customPath);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(Path.GetFullPath(customPath), result.FilePath);
        Assert.True(File.Exists(customPath));
    }

    [Fact]
    public async Task ExportMetadataAsync_never_truncates_an_existing_custom_destination()
    {
        var customPath = Path.Combine(_tempRoot, "existing-export.json");
        const string sentinel = "{\"note\":\"pre-existing file\"}";
        await File.WriteAllTextAsync(customPath, sentinel);

        var result = await _service.ExportMetadataAsync(customPath);

        Assert.False(result.Succeeded);
        Assert.Contains("already exists", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(sentinel, await File.ReadAllTextAsync(customPath));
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
            // Best effort
        }
    }

    private sealed class TestPaths : IApplicationPaths
    {
        public TestPaths(string root)
        {
            RootDirectory = root;
            DataDirectory = Path.Combine(root, "data");
            CacheDirectory = Path.Combine(root, "cache");
            ThumbnailCacheDirectory = Path.Combine(CacheDirectory, "thumbnails");
            LogsDirectory = Path.Combine(root, "logs");
            ModelsDirectory = Path.Combine(root, "models");
            BackupsDirectory = Path.Combine(root, "backups");
            ExportsDirectory = Path.Combine(root, "exports");
            CatalogDatabasePath = Path.Combine(DataDirectory, "catalog.db");

            Directory.CreateDirectory(DataDirectory);
            Directory.CreateDirectory(BackupsDirectory);
            Directory.CreateDirectory(ExportsDirectory);
        }

        public string RootDirectory { get; }
        public string DataDirectory { get; }
        public string CacheDirectory { get; }
        public string ThumbnailCacheDirectory { get; }
        public string LogsDirectory { get; }
        public string ModelsDirectory { get; }
        public string BackupsDirectory { get; }
        public string ExportsDirectory { get; }
        public string CatalogDatabasePath { get; }
    }
}
