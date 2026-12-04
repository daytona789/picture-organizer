using System.IO;
using ImageMagick;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Data;

/// <summary>
/// Visual-similarity detection over real image files in a temp library (ADR 0014).
/// Synthetic gradient images give deterministic hashes: solid fills would all share
/// one trivial dHash. Hashing reads originals read-only; nothing is ever deleted.
/// </summary>
public sealed class SqliteSimilarityScannerTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly Library _library;
    private readonly SqliteMediaItemRepository _mediaItems;

    private readonly SqliteMediaMetadataRepository _metadata;

    private readonly SqliteSimilarityScanner _scanner;

    public SqliteSimilarityScannerTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();
        var libraries = new SqliteLibraryRepository(_database);
        _mediaItems = new SqliteMediaItemRepository(_database);
        _metadata = new SqliteMediaMetadataRepository(_database);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "photos"));
        _library = libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Photos",
            RootPath: root.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(root.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();

        _scanner = new SqliteSimilarityScanner(_database);
    }

    [Fact]
    public async Task Resized_copies_cluster_and_distinct_images_stay_out()
    {
        // One picture saved at two sizes: same content, different bytes and dimensions.
        await AddGradientImageAsync("big.jpg", 400, 300, diagonal: true);
        await AddGradientImageAsync("small.jpg", 200, 150, diagonal: true);
        // Inverse ramp is maximally unlike the others.
        await AddGradientImageAsync("other.jpg", 300, 300, diagonal: false);

        await SeedDimensionsAsync("big.jpg", 400, 300);
        await SeedDimensionsAsync("small.jpg", 200, 150);
        await SeedDimensionsAsync("other.jpg", 300, 300);

        var result = await ScanAsync(SimilarityThreshold.Balanced);

        var group = Assert.Single(result.Groups);
        Assert.Equal(2, group.Items.Count);
        Assert.Equal(["big.jpg", "small.jpg"], group.Items.Select(item => item.FileName));
        // All three candidates are hashed on the first run.
        Assert.Equal(3, result.FilesHashed);
        Assert.Equal(0, result.FilesSkipped);
        // Redundant bytes = total minus largest member.
        Assert.Equal(group.Items.Min(item => item.FileSizeBytes), group.RedundantBytes);
        // Members arrive best-first: the larger copy leads (via seeded metadata).
        Assert.True(group.Items[0].PixelCount > group.Items[1].PixelCount!);
    }

    [Fact]
    public async Task Tight_threshold_still_catches_resaves_of_the_same_picture()
    {
        await AddGradientImageAsync("a.jpg", 320, 240, diagonal: true);
        await AddGradientImageAsync("b.jpg", 160, 120, diagonal: true);

        var result = await ScanAsync(SimilarityThreshold.Tight);

        Assert.Single(result.Groups);
    }

    [Fact]
    public async Task Cached_hashes_are_reused_until_content_or_version_changes()
    {
        await AddGradientImageAsync("one.jpg", 256, 256, diagonal: true);
        await AddGradientImageAsync("two.jpg", 256, 256, diagonal: true);

        var first = await ScanAsync(SimilarityThreshold.Balanced);
        Assert.Equal(2, first.FilesHashed);

        var second = await ScanAsync(SimilarityThreshold.Balanced);
        Assert.Equal(0, second.FilesHashed);
        Assert.Equal(2, second.FilesReused);

        // Rewrite one file with a DIFFERENT pattern of identical length → rehash it.
        await WriteInverseDiagonalAsync(FullPath("one.jpg"), 256, 256);
        TouchLastWriteTime(FullPath("one.jpg"));
        var third = await ScanAsync(SimilarityThreshold.Balanced);
        Assert.Equal(1, third.FilesHashed);
        Assert.Equal(1, third.FilesReused);

        // A changed algorithm definition invalidates every row at once.
        await using (var connection = _database.OpenConnection())
        {
            using var update = connection.CreateCommand();
            update.CommandText = "UPDATE perceptual_hash SET algo_version = 'dhash-64-v0';";
            await update.ExecuteNonQueryAsync();
        }

        var fourth = await ScanAsync(SimilarityThreshold.Balanced);
        Assert.Equal(2, fourth.FilesHashed);
        Assert.Equal(0, fourth.FilesReused);
    }

    [Fact]
    public async Task Undecodable_files_are_skipped_without_failing_the_scan()
    {
        await AddGradientImageAsync("good1.jpg", 128, 128, diagonal: true);
        var junk = FullPath("junk.jpg");
        await File.WriteAllTextAsync(junk, "this is not an image");

        await AddCatalogRowForExistingFile("junk.jpg");
        await AddGradientImageAsync("good2.jpg", 128, 128, diagonal: true);

        var result = await ScanAsync(SimilarityThreshold.Balanced);

        Assert.Equal(1, result.FilesSkipped);
        Assert.Single(result.Groups); // The two good gradients still cluster.
    }

    [Fact]
    public async Task Missing_rows_and_non_processable_extensions_are_ignored()
    {
        await AddGradientImageAsync("gone.jpg", 100, 100, diagonal: true, status: MediaItemStatus.Missing);
        var textPath = Path.Combine(_library.RootPath, "notes.txt");
        await File.WriteAllTextAsync(textPath, "plain text");
        await AddCatalogRowForExistingFile("notes.txt");

        var result = await ScanAsync(SimilarityThreshold.Loose);

        Assert.Empty(result.Groups);
        Assert.Equal(0, result.FilesHashed);
    }

    [Fact]
    public async Task Pre_cancelled_token_cancels_promptly()
    {
        await AddGradientImageAsync("c1.jpg", 64, 64, diagonal: true);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _scanner.ScanAsync(_library.Id, SimilarityThreshold.Balanced, progress: null, cts.Token));
    }

    [Fact]
    public async Task Progress_reports_cumulative_examination()
    {
        await AddGradientImageAsync("p1.jpg", 64, 64, diagonal: true);
        await AddGradientImageAsync("p2.jpg", 64, 64, diagonal: true);

        var reports = new CollectingProgress<SimilarityScanProgress>();
        await _scanner.ScanAsync(_library.Id, SimilarityThreshold.Balanced, reports);

        Assert.NotEmpty(reports.Items);
        Assert.Equal(2, reports.Items.Max(report => report.FilesToExamine));
        Assert.Equal(2, reports.Items.Max(report => report.FilesExamined));
    }

    private Task<SimilarityScanResult> ScanAsync(SimilarityThreshold threshold) =>
        _scanner.ScanAsync(_library.Id, threshold, progress: null);

    private string FullPath(string relative) => Path.Combine(_library.RootPath, relative.Replace('\\', '/'));

    private static void TouchLastWriteTime(string path) =>
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(2));

    private async Task<MediaItem> AddGradientImageAsync(
        string relative,
        uint width,
        uint height,
        bool diagonal,
        MediaItemStatus status = MediaItemStatus.Present)
    {
        var fullPath = FullPath(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        if (diagonal)
        {
            await WriteDiagonalGradientAsync(fullPath, width, height);
        }
        else
        {
            await WriteInverseDiagonalAsync(fullPath, width, height);
        }

        return await CatalogAsync(relative, fullPath, status);
    }

    /// <summary>Ramp from black at top-left to white at bottom-right.</summary>
    private static async Task WriteDiagonalGradientAsync(string fullPath, uint width, uint height)
    {
        using var image = new MagickImage(MagickColors.Black, width, height);
        FillRamp(image, width, height, invert: false);
        await image.WriteAsync(fullPath, MagickFormat.Jpeg);
    }

    /// <summary>Ramp from white at top-left to black at bottom-right (maximal contrast).</summary>
    private static async Task WriteInverseDiagonalAsync(string fullPath, uint width, uint height)
    {
        using var image = new MagickImage(MagickColors.White, width, height);
        FillRamp(image, width, height, invert: true);
        await image.WriteAsync(fullPath, MagickFormat.Jpeg);
    }

    private static void FillRamp(MagickImage image, uint width, uint height, bool invert)
    {
        var pixels = image.GetPixels()!;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var raw = (uint)(x + y) * byte.MaxValue / Math.Max(1U, width + height - 2);
                var value = invert ? (byte)(byte.MaxValue - raw) : (byte)raw;
                pixels.SetPixel(x, y, new byte[] { value, value, value });
            }
        }
    }

    private async Task<MediaItem> AddCatalogRowForExistingFile(string relative)
    {
        return await CatalogAsync(relative, FullPath(relative), MediaItemStatus.Present);
    }

    private async Task<MediaItem> CatalogAsync(string relative, string fullPath, MediaItemStatus status)
    {
        var info = new FileInfo(fullPath);
        return await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: CatalogPaths.Normalize(fullPath),
            DisplayPath: fullPath,
            DirectoryPath: CatalogPaths.Normalize(Path.GetDirectoryName(fullPath)!),
            FileName: Path.GetFileName(fullPath),
            Extension: Path.GetExtension(fullPath),
            FileSizeBytes: info.Exists ? info.Length : 10,
            LastWriteTimeUtc: info.Exists ? info.LastWriteTimeUtc : DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: status));
    }

    /// <summary>Mimics Milestone-4 metadata extraction so member ordering has real dimensions.</summary>
    private async Task SeedDimensionsAsync(string relative, int width, int height)
    {
        var item = await _mediaItems.FindByNormalizedPathAsync(_library.Id, CatalogPaths.Normalize(FullPath(relative)));
        Assert.NotNull(item);
        await _metadata.UpsertAsync(new MediaMetadata(
            item.Id,
            SourceFileSizeBytes: item.FileSizeBytes,
            SourceLastWriteTimeUtc: item.LastWriteTimeUtc,
            CameraMake: null,
            CameraModel: null,
            DateTakenUtc: null,
            WidthPx: width,
            HeightPx: height,
            Orientation: 1,
            GpsLatitude: null,
            GpsLongitude: null));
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
        var path = Path.Combine(Path.GetTempPath(), "po-similar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
