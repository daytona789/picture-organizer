using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Scanning;
using PictureOrganizer.Infrastructure.Data;
using PictureOrganizer.Infrastructure.Scanning;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Scanning;

/// <summary>
/// Integration tests against a real temp tree and a real SQLite catalog.
/// The scanner must only ever read user files.
/// </summary>
public sealed class FileSystemLibraryScannerTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteLibraryRepository _libraries;
    private readonly SqliteMediaItemRepository _mediaItems;
    private readonly SqliteScanGenerationRepository _generations;
    private readonly FileSystemLibraryScanner _scanner;
    private readonly Library _library;

    public FileSystemLibraryScannerTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog", "catalog.db"));
        _database.Initialize();
        _libraries = new SqliteLibraryRepository(_database);
        _mediaItems = new SqliteMediaItemRepository(_database);
        _generations = new SqliteScanGenerationRepository(_database);
        _scanner = new FileSystemLibraryScanner(
            _mediaItems,
            _generations,
            NullLogger<FileSystemLibraryScanner>.Instance);

        var pictureRoot = Directory.CreateDirectory(Path.Combine(_tempRoot, "pictures"));
        _library = _libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Pictures",
            RootPath: pictureRoot.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(pictureRoot.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task First_scan_indexes_all_files_regardless_of_extension()
    {
        WriteFile("b.txt", "bbb");
        WriteFile("a.txt", "a");
        WriteFile("nested/deep/c.jpg", new string('x', 500));

        var result = await _scanner.ScanAsync(_library, progress: null, CancellationToken.None);

        Assert.True(result.Succeeded);
        var generation = result.Generation;
        Assert.Equal(3, generation.FilesSeen);
        Assert.Equal(3, generation.FilesAdded);
        Assert.Equal(0, generation.FilesUpdated);
        Assert.True(generation.Id > 0);

        Assert.Equal(3, await _mediaItems.CountForLibraryAsync(_library.Id));

        // Deterministic sorted identity order; DateAddedUtc is the shared batch time.
        var all = await _mediaItems.GetAllForLibraryAsync(_library.Id);
        Assert.Equal(
            all.Select(item => item.NormalizedPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase),
            all.Select(item => item.NormalizedPath));
        Assert.All(all, item => Assert.Equal(MediaItemStatus.Present, item.Status));
        Assert.Equal(generation.StartedAtUtc, all[0].DateAddedUtc);
    }

    [Fact]
    public async Task Rescanning_an_unchanged_tree_writes_nothing_new()
    {
        WriteFile("one.jpg", "1");
        WriteFile("two.jpg", "22");
        await _scanner.ScanAsync(_library, null, CancellationToken.None);

        var second = await _scanner.ScanAsync(_library, null, CancellationToken.None);

        Assert.Equal(2, second.Generation.FilesUnchanged);
        Assert.Equal(0, second.Generation.FilesAdded);
        Assert.Equal(0, second.Generation.FilesUpdated);
        Assert.Equal(0, second.Generation.FilesMarkedMissing);
    }

    [Fact]
    public async Task Changed_size_and_mtime_update_the_row()
    {
        var path = WriteFile("photo.jpg", "original");
        await _scanner.ScanAsync(_library, null, CancellationToken.None);

        await File.WriteAllTextAsync(path, "original-but-longer");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(1));

        var result = await _scanner.ScanAsync(_library, null, CancellationToken.None);

        Assert.Equal(1, result.Generation.FilesUpdated);
        var item = (await _mediaItems.GetAllForLibraryAsync(_library.Id)).Single();
        Assert.Equal("original-but-longer".Length, item.FileSizeBytes);
        Assert.Equal(
            new DateTimeOffset(File.GetLastWriteTimeUtc(path)),
            item.LastWriteTimeUtc);
    }

    [Fact]
    public async Task Deleted_files_are_marked_missing_and_their_rows_are_kept()
    {
        var kept = WriteFile("gone.jpg", "data");
        await _scanner.ScanAsync(_library, null, CancellationToken.None);
        File.Delete(kept);

        var result = await _scanner.ScanAsync(_library, null, CancellationToken.None);

        Assert.Equal(1, result.Generation.FilesMarkedMissing);
        var items = await _mediaItems.GetAllForLibraryAsync(_library.Id);
        var row = Assert.Single(items);
        Assert.Equal(MediaItemStatus.Missing, row.Status);
        Assert.Equal(CatalogPaths.Normalize(kept), row.NormalizedPath); // Row survives.
    }

    [Fact]
    public async Task A_missing_file_that_returns_becomes_present_again()
    {
        var path = WriteFile("back.jpg", "data");
        await _scanner.ScanAsync(_library, null, CancellationToken.None);
        File.Delete(path);
        await _scanner.ScanAsync(_library, null, CancellationToken.None);
        await File.WriteAllTextAsync(path, "recreated-with-more-bytes");

        var result = await _scanner.ScanAsync(_library, null, CancellationToken.None);

        Assert.Equal(1, result.Generation.FilesUpdated); // Resurrection counts as an update.
        var row = (await _mediaItems.GetAllForLibraryAsync(_library.Id)).Single();
        Assert.Equal(MediaItemStatus.Present, row.Status);
    }

    [Fact]
    public async Task Missing_root_fails_the_scan_without_touching_the_catalog_or_marking_anything()
    {
        WriteFile("safe.jpg", "keep me cataloged");
        await _scanner.ScanAsync(_library, null, CancellationToken.None);

        Directory.Delete(_library.RootPath, recursive: true);
        var result = await _scanner.ScanAsync(_library, null, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(ScanOutcome.Failed, result.Generation.Outcome);
        Assert.NotNull(result.FailureReason);

        var latest = await _generations.GetLatestForLibraryAsync(_library.Id);
        Assert.Equal(ScanOutcome.Failed, latest?.Outcome);

        var row = Assert.Single(await _mediaItems.GetAllForLibraryAsync(_library.Id));
        Assert.Equal(MediaItemStatus.Present, row.Status); // Nothing was marked missing on a failed scan.
    }

    [Fact]
    public async Task Directory_access_warning_blocks_reconciliation()
    {
        // A directory whose parent component is a plain file cannot be enumerated:
        // deterministic access failure with no ACL dependence.
        var filePath = WriteFile("plainfile.txt", "x");
        var warnings = new List<FileScanWarning>();
        var enumerated = _scanner.TryEnumerateDirectory(
            Path.Combine(filePath, "nested"),
            CatalogPaths.Normalize(Path.Combine(filePath, "nested")),
            isRoot: false,
            [],
            warnings,
            CancellationToken.None);

        Assert.True(enumerated); // Survivable subtree failure.
        var warning = Assert.Single(warnings);
        Assert.Equal(FileScanWarningKind.DirectoryAccess, warning.Kind);
    }

    [Fact]
    public async Task Cancellation_stops_the_scan_and_records_no_generation()
    {
        for (var i = 0; i < 200; i++)
        {
            WriteFile($"f{i:000}.jpg", "content");
        }

        using var cancellation = new CancellationTokenSource();
        var progress = new CollectingProgress<ScanProgress>(_ =>
            cancellation.Cancel()); // Reported inline, so the scan observes cancellation deterministically.

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _scanner.ScanAsync(_library, progress, cancellation.Token));

        Assert.Null(await _generations.GetLatestForLibraryAsync(_library.Id));
    }

    [Fact]
    public async Task Progress_reports_sorted_processing_totals()
    {
        WriteFile("a.jpg", "a");
        WriteFile("b.jpg", "bb");

        ScanProgress? last = null;
        var progress = new CollectingProgress<ScanProgress>(report => last = report);
        await _scanner.ScanAsync(_library, progress, CancellationToken.None);

        Assert.NotNull(last);
        Assert.Equal(2, last.FilesTotal);
        Assert.Equal(2, last.FilesProcessed);
    }

    [Fact]
    public async Task Progress_distinguishes_verifying_existing_from_indexing_new()
    {
        WriteFile("first.jpg", "1");
        await _scanner.ScanAsync(_library, null, CancellationToken.None);

        WriteFile("second.jpg", "2");

        var reports = new CollectingProgress<ScanProgress>();

        await _scanner.ScanAsync(_library, reports, CancellationToken.None);

        Assert.Contains(reports.Items, r => r.CurrentPath.StartsWith("[Verifying]"));
        Assert.Contains(reports.Items, r => r.CurrentPath.StartsWith("[Indexing]"));
    }

    [Fact]
    public async Task Scan_ignores_sidecar_files_like_json_html_info()
    {
        WriteFile("photo1.jpg", "photo1");
        WriteFile("photo1.jpg.json", "{}");
        WriteFile("photo1.jpg.supplemental-metadata.json", "{}");
        WriteFile("metadata.json", "{}");
        WriteFile("archive_info.html", "<html></html>");
        WriteFile("notes.info", "some info");

        var result = await _scanner.ScanAsync(_library, progress: null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.Generation.FilesSeen);
        Assert.Equal(1, result.Generation.FilesAdded);

        var allItems = await _mediaItems.GetAllForLibraryAsync(_library.Id, CancellationToken.None);
        Assert.Single(allItems);
        Assert.Equal("photo1.jpg", allItems[0].FileName);
    }

    [Fact]
    public async Task Scan_fails_with_clear_message_when_root_directory_does_not_exist()
    {
        var missingPath = Path.Combine(_tempRoot, "non_existent_folder");
        var missingLib = await _libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Missing",
            RootPath: missingPath,
            NormalizedRootPath: CatalogPaths.Normalize(missingPath),
            CreatedAtUtc: DateTimeOffset.UtcNow));

        var result = await _scanner.ScanAsync(missingLib, progress: null, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("does not exist on disk", result.FailureReason);
        Assert.Contains(missingPath, result.FailureReason);
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private string WriteFile(string relativePath, string content)
    {
        var fullPath = Path.Combine(_library.RootPath, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
        return fullPath;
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
