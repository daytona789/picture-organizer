using System.IO;
using System.Security.Cryptography;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

/// <summary>
/// Duplicate detection over real files in a temp library (ADR 0013): hashing reads the
/// originals read-only; cached hashes skip unchanged files; groups are review data only.
/// </summary>
public sealed class SqliteDuplicateScannerTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly Library _library;
    private readonly SqliteMediaItemRepository _mediaItems;
    private readonly SqliteDuplicateScanner _scanner;

    public SqliteDuplicateScannerTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();
        var libraries = new SqliteLibraryRepository(_database);
        _mediaItems = new SqliteMediaItemRepository(_database);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "photos"));
        _library = libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Photos",
            RootPath: root.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(root.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();

        _scanner = new SqliteDuplicateScanner(_database);
    }

    [Fact]
    public async Task Identical_files_group_and_unique_files_stay_out()
    {
        var payload = RandomBytes(2048);
        await AddImageWithFileAsync("a\\copy1.jpg", payload);
        await AddImageWithFileAsync("b\\copy2.jpg", payload);
        await AddImageWithFileAsync("unique.jpg", RandomBytes(2048)); // Same size, different bytes.

        var result = await ScanAsync();

        var group = Assert.Single(result.Groups);
        Assert.Equal(2, group.Items.Count);
        Assert.Equal(2048, group.FileSizeBytes);
        Assert.Equal(2048, group.WastedBytes); // One redundant copy.
        Assert.Equal(["copy1.jpg", "copy2.jpg"], group.Items.Select(item => item.FileName));
        // All three files share a size class, so all three get hashed on the first run.
        Assert.Equal(3, result.FilesHashed);
        Assert.Equal(0, result.FilesSkipped);
    }

    [Fact]
    public async Task Two_distinct_pairs_of_same_size_form_two_groups()
    {
        var first = RandomBytes(1024);
        var second = RandomBytes(1024);
        await AddImageWithFileAsync("p1-a.jpg", first);
        await AddImageWithFileAsync("p1-b.jpg", first);
        await AddImageWithFileAsync("p2-a.jpg", second);
        await AddImageWithFileAsync("p2-b.jpg", second);

        var result = await ScanAsync();

        Assert.Equal(2, result.Groups.Count);
        // Largest-waste-first ordering is stable by size then hash; both pairs are 1024B.
        Assert.All(result.Groups, group => Assert.Equal(2, group.Items.Count));
    }

    [Fact]
    public async Task Cached_hashes_are_reused_until_content_changes()
    {
        var payload = RandomBytes(4096);
        await AddImageWithFileAsync("keep1.jpg", payload);
        await AddImageWithFileAsync("keep2.jpg", payload);

        var first = await ScanAsync();
        Assert.Equal(2, first.FilesHashed);

        // Unchanged file + mtime → cache hit, no re-read.
        var second = await ScanAsync();
        Assert.Equal(0, second.FilesHashed);
        Assert.Equal(2, second.FilesReused);
        Assert.Single(second.Groups);

        // Rewrite with DIFFERENT content of the SAME length: size matches, hash must not.
        var changed = RandomBytes(4096);
        await File.WriteAllBytesAsync(FullPath("keep1.jpg"), changed);
        var third = await ScanAsync();

        Assert.Equal(1, third.FilesHashed);   // Only keep1 re-hashed.
        Assert.Equal(1, third.FilesReused);   // keep2 still fresh.
        Assert.Empty(third.Groups);           // No longer duplicates.
    }

    [Fact]
    public async Task Unreadable_candidate_is_skipped_without_failing_the_scan()
    {
        var payload = RandomBytes(512);
        await AddImageWithFileAsync("ghost.jpg", payload);
        await AddImageWithFileAsync("real.jpg", payload);

        File.Delete(FullPath("ghost.jpg")); // Removed outside the app after indexing.

        var result = await ScanAsync();

        Assert.Equal(1, result.FilesSkipped);
        Assert.Empty(result.Groups); // A single readable copy cannot form a group.
    }

    [Fact]
    public async Task Missing_rows_and_non_processable_extensions_are_ignored()
    {
        var payload = RandomBytes(256);
        await AddImageWithFileAsync("missing.jpg", payload, MediaItemStatus.Missing);
        await AddImageWithFileAsync("notes.txt", payload);

        var result = await ScanAsync();

        Assert.Empty(result.Groups);
        Assert.Equal(0, result.FilesHashed);
    }

    [Fact]
    public async Task Pre_cancelled_token_cancels_promptly()
    {
        var payload = RandomBytes(128);
        await AddImageWithFileAsync("c1.jpg", payload);
        await AddImageWithFileAsync("c2.jpg", payload);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _scanner.ScanAsync(_library.Id, progress: null, cts.Token));
    }

    [Fact]
    public async Task Progress_reports_cumulative_examination()
    {
        var payload = RandomBytes(300);
        await AddImageWithFileAsync("g1.jpg", payload);
        await AddImageWithFileAsync("g2.jpg", payload);
        await AddImageWithFileAsync("g3.jpg", RandomBytes(300));

        var reports = new CollectingProgress<DuplicateScanProgress>();
        await _scanner.ScanAsync(_library.Id, reports);

        Assert.NotEmpty(reports.Items);
        Assert.Equal(3, reports.Items.Max(report => report.FilesToExamine));
        Assert.Equal(3, reports.Items.Max(report => report.FilesExamined));
    }

    private Task<DuplicateScanResult> ScanAsync() =>
        _scanner.ScanAsync(_library.Id, progress: null);

    private string FullPath(string relative) => Path.Combine(_library.RootPath, relative.Replace('\\', '/'));

    private static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        Random.Shared.NextBytes(bytes);
        return bytes;
    }

    private async Task<MediaItem> AddImageWithFileAsync(string relative, byte[] content, MediaItemStatus status = MediaItemStatus.Present)
    {
        var fullPath = FullPath(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await File.WriteAllBytesAsync(fullPath, content);

        return await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: CatalogPaths.Normalize(fullPath),
            DisplayPath: fullPath,
            DirectoryPath: CatalogPaths.Normalize(Path.GetDirectoryName(fullPath)!),
            FileName: Path.GetFileName(fullPath),
            Extension: Path.GetExtension(fullPath),
            FileSizeBytes: content.Length,
            LastWriteTimeUtc: File.GetLastWriteTimeUtc(fullPath),
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: status));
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
            // Best-effort cleanup on Windows file locking.
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-dups-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
