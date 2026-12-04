using System.Diagnostics;
using System.IO;
using Microsoft.Data.Sqlite;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Gallery;
using PictureOrganizer.Infrastructure.Data;
using PictureOrganizer.Infrastructure.Maintenance;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Performance;

public sealed class CatalogPerformanceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _dbPath;
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteLibraryRepository _libraries;
    private readonly SqliteGalleryQuery _gallery;
    private readonly SqliteSearchQuery _search;
    private readonly SqliteCatalogMaintenanceService _maintenance;

    public CatalogPerformanceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "po-perf-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _dbPath = Path.Combine(_tempRoot, "catalog.db");
        _database = new SqliteCatalogDatabase(_dbPath);
        _database.Initialize();

        _libraries = new SqliteLibraryRepository(_database);
        _gallery = new SqliteGalleryQuery(_database);
        _search = new SqliteSearchQuery(_database);

        var paths = new TestPaths(_tempRoot, _dbPath);
        _maintenance = new SqliteCatalogMaintenanceService(_database, paths);
    }

    [Fact]
    public async Task Bulk_ingestion_and_query_scalability_benchmark()
    {
        // 1. Setup Library
        var lib = await _libraries.CreateAsync(new Library(0, "BenchmarkLib", @"C:\Photos", @"C:\Photos", DateTimeOffset.UtcNow));

        // 2. Bulk Ingestion: 10,000 items in chunks with transaction
        const int totalItems = 10_000;
        var sw = Stopwatch.StartNew();

        await using (var connection = _database.OpenConnection())
        await using (var transaction = connection.BeginTransaction())
        {
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = """
                INSERT INTO media_item (
                    library_id, normalized_path, display_path, directory_path,
                    file_name, extension, file_size_bytes,
                    last_write_time_utc, date_added_utc, status)
                VALUES (
                    $libraryId, $normalizedPath, $displayPath, $directoryPath,
                    $fileName, $extension, $fileSizeBytes,
                    $lastWriteTimeUtc, $dateAddedUtc, 'Present');
                """;

            var pLibId = cmd.Parameters.Add("$libraryId", SqliteType.Integer);
            var pNorm = cmd.Parameters.Add("$normalizedPath", SqliteType.Text);
            var pDisp = cmd.Parameters.Add("$displayPath", SqliteType.Text);
            var pDir = cmd.Parameters.Add("$directoryPath", SqliteType.Text);
            var pName = cmd.Parameters.Add("$fileName", SqliteType.Text);
            var pExt = cmd.Parameters.Add("$extension", SqliteType.Text);
            var pSize = cmd.Parameters.Add("$fileSizeBytes", SqliteType.Integer);
            var pWriteTime = cmd.Parameters.Add("$lastWriteTimeUtc", SqliteType.Text);
            var pAddedTime = cmd.Parameters.Add("$dateAddedUtc", SqliteType.Text);

            pLibId.Value = lib.Id;
            pExt.Value = ".jpg";
            pSize.Value = 2_048_000;

            var baseDate = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

            for (var i = 1; i <= totalItems; i++)
            {
                var relPath = $@"C:\Photos\Sub_{(i % 50):D2}\photo_{i:D6}.jpg";
                var date = baseDate.AddMinutes(i * 15).ToString("O");

                pNorm.Value = relPath.ToUpperInvariant();
                pDisp.Value = relPath;
                pDir.Value = Path.GetDirectoryName(relPath)!;
                pName.Value = $"photo_{i:D6}.jpg";
                pWriteTime.Value = date;
                pAddedTime.Value = date;

                await cmd.ExecuteNonQueryAsync();
            }

            await transaction.CommitAsync();
        }

        sw.Stop();
        var insertMs = sw.ElapsedMilliseconds;

        // Ingestion benchmark assertion: 10,000 items should insert in under 15,000 ms on any standard test runner
        Assert.True(insertMs < 15000, $"Bulk insert of 10,000 items took {insertMs} ms (expected < 15000 ms)");

        // 3. Paging & Virtualization Query Benchmark (50 items per page)
        // Measure first page, middle page, and near-end page
        var pageReqFirst = new GalleryPageRequest(Offset: 0, Limit: 50);
        var pageReqMid = new GalleryPageRequest(Offset: 5000, Limit: 50);
        var pageReqEnd = new GalleryPageRequest(Offset: 9950, Limit: 50);

        sw.Restart();
        var page1 = await _gallery.QueryPageAsync(lib.Id, pageReqFirst);
        var page1Ms = sw.ElapsedMilliseconds;

        sw.Restart();
        var page2 = await _gallery.QueryPageAsync(lib.Id, pageReqMid);
        var page2Ms = sw.ElapsedMilliseconds;

        sw.Restart();
        var page3 = await _gallery.QueryPageAsync(lib.Id, pageReqEnd);
        var page3Ms = sw.ElapsedMilliseconds;

        Assert.Equal(50, page1.Entries.Count);
        Assert.Equal(50, page2.Entries.Count);
        Assert.Equal(50, page3.Entries.Count);
        Assert.Equal(totalItems, page1.TotalCount);

        // Sub-500ms per paginated query even on unindexed offsets under heavy test parallelization load
        Assert.True(page1Ms < 500, $"Page 1 query took {page1Ms} ms (expected < 500 ms)");
        Assert.True(page2Ms < 500, $"Page mid query took {page2Ms} ms (expected < 500 ms)");
        Assert.True(page3Ms < 500, $"Page end query took {page3Ms} ms (expected < 500 ms)");

        // 4. Large Page / Timeline Chunk Query Benchmark (200 items per page)
        sw.Restart();
        var timelineChunk = await _gallery.QueryPageAsync(lib.Id, new GalleryPageRequest(Offset: 0, Limit: 200));
        sw.Stop();
        var timelineMs = sw.ElapsedMilliseconds;

        Assert.Equal(200, timelineChunk.Entries.Count);
        Assert.True(timelineMs < 200, $"Timeline 200-item page took {timelineMs} ms (expected < 200 ms)");

        // 5. Full-Text Search Benchmark
        sw.Restart();
        var searchResult = await _search.SearchAsync(new SearchRequest(lib.Id, "photo_005", false, null, null, 0, 50));
        sw.Stop();
        var searchMs = sw.ElapsedMilliseconds;

        Assert.True(searchResult.TotalCount > 0);
        Assert.True(searchMs < 100, $"FTS search took {searchMs} ms (expected < 100 ms)");

        // 6. Integrity & Vacuum Benchmark on 10,000-Item Catalog
        sw.Restart();
        var integrity = await _maintenance.CheckIntegrityAsync();
        sw.Stop();
        var integrityMs = sw.ElapsedMilliseconds;

        Assert.True(integrity.IsHealthy);
        Assert.True(integrityMs < 1000, $"Integrity check took {integrityMs} ms (expected < 1000 ms)");

        var vacuumResult = await _maintenance.VacuumAndOptimizeAsync();
        Assert.True(vacuumResult.BytesAfter > 0);
        Assert.True(vacuumResult.DurationMs < 5000, $"Vacuum took {vacuumResult.DurationMs} ms (expected < 5000 ms)");
    }

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private sealed class TestPaths(string root, string dbPath) : IApplicationPaths
    {
        public string RootDirectory { get; } = root;
        public string DataDirectory { get; } = Path.Combine(root, "data");
        public string CacheDirectory { get; } = Path.Combine(root, "cache");
        public string ThumbnailCacheDirectory { get; } = Path.Combine(root, "cache", "thumbnails");
        public string LogsDirectory { get; } = Path.Combine(root, "logs");
        public string ModelsDirectory { get; } = Path.Combine(root, "models");
        public string BackupsDirectory { get; } = Path.Combine(root, "backups");
        public string ExportsDirectory { get; } = Path.Combine(root, "exports");
        public string CatalogDatabasePath { get; } = dbPath;
    }
}
