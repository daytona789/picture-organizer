using System.IO;
using ImageMagick;
using Microsoft.Extensions.Logging.Abstractions;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Media;
using PictureOrganizer.Core.Scanning;
using PictureOrganizer.Infrastructure.Data;
using PictureOrganizer.Infrastructure.Jobs;
using PictureOrganizer.Infrastructure.Metadata;
using PictureOrganizer.Infrastructure.Thumbnails;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Jobs;

/// <summary>
/// Integration tests: real SQLite, real EXIF reader, real Magick.NET decoder — only the
/// images themselves are synthesized fixtures. Originals are treated read-only throughout.
/// </summary>
public sealed class MediaProcessingServiceTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteLibraryRepository _libraries;
    private readonly SqliteMediaItemRepository _mediaItems;
    private readonly FakePaths _paths;
    private readonly Library _library;

    public MediaProcessingServiceTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog", "catalog.db"));
        _database.Initialize();
        _libraries = new SqliteLibraryRepository(_database);
        _mediaItems = new SqliteMediaItemRepository(_database);
        _paths = new FakePaths(Path.Combine(_tempRoot, "cache"));

        var pictureRoot = Directory.CreateDirectory(Path.Combine(_tempRoot, "pictures"));
        _library = _libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Pictures",
            RootPath: pictureRoot.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(pictureRoot.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Processes_images_into_metadata_and_both_thumbnail_variants()
    {
        await CreateImageAsync("camera.jpg", 800, 600, MagickFormat.Jpeg, make: "TestCam");
        await CreateImageAsync("plain.png", 300, 200, MagickFormat.Png);
        CreateFile("notes.txt", "not an image");

        var service = CreateService();

        // Cache directory missing entirely must be handled by the service itself.
        Directory.Delete(_paths.ThumbnailCacheDirectory, recursive: true);

        var result = await service.ProcessLibraryAsync(_library.Id, progress: null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.ProcessedCount);
        Assert.Equal(0, result.UpToDateCount);
        Assert.Equal(0, result.WarningCount);

        var repository = new SqliteMediaMetadataRepository(_database);
        var allItems = await _mediaItems.GetAllForLibraryAsync(_library.Id);

        // The EXIF-bearing file reports its camera facts and capture date.
        var jpegItem = allItems.Single(i => i.Extension == ".jpg");
        var jpegMetadata = await repository.FindForItemAsync(jpegItem.Id);
        Assert.NotNull(jpegMetadata);
        Assert.Equal("TestCam", jpegMetadata.CameraMake);
        Assert.Equal(800, jpegMetadata.WidthPx);
        Assert.Equal(600, jpegMetadata.HeightPx);
        Assert.Null(jpegMetadata.GpsLatitude); // Fixture carries no GPS.
        Assert.Equal(new DateTimeOffset(2026, 8, 24, 12, 0, 0, TimeSpan.Zero), jpegMetadata.DateTakenUtc);

        // Without EXIF, the capture date falls back to the file's last-write time.
        var pngItem = allItems.Single(i => i.Extension == ".png");
        var pngMetadata = await repository.FindForItemAsync(pngItem.Id);
        Assert.NotNull(pngMetadata);
        Assert.Null(pngMetadata.CameraMake);
        Assert.Equal(pngItem.LastWriteTimeUtc, pngMetadata.DateTakenUtc);

        var thumbnails = new SqliteThumbnailRepository(_database);
        await AssertVariantAsync(thumbnails, jpegItem, ThumbnailVariant.Grid, maxLongEdge: 256, _paths.ThumbnailCacheDirectory);
        await AssertVariantAsync(thumbnails, jpegItem, ThumbnailVariant.Preview, maxLongEdge: 768, _paths.ThumbnailCacheDirectory);
        await AssertVariantAsync(thumbnails, pngItem, ThumbnailVariant.Grid, maxLongEdge: 256, _paths.ThumbnailCacheDirectory);

        // Non-image files stay untouched by processing.
        var textItem = allItems.Single(i => i.Extension == ".txt");
        Assert.Null(await repository.FindForItemAsync(textItem.Id));
    }

    [Fact]
    public async Task Second_run_reports_everything_up_to_date()
    {
        await CreateImageAsync("a.jpg", 640, 480, MagickFormat.Jpeg);
        await CreateImageAsync("b.webp", 300, 200, MagickFormat.WebP);
        var service = CreateService();

        var first = await service.ProcessLibraryAsync(_library.Id, null, CancellationToken.None);
        Assert.Equal(2, first.ProcessedCount);

        var second = await service.ProcessLibraryAsync(_library.Id, null, CancellationToken.None);

        Assert.True(second.Succeeded);
        Assert.Equal(0, second.ProcessedCount);
        Assert.Equal(2, second.UpToDateCount);
    }

    [Fact]
    public async Task ProcessLibraryAsync_reports_immediate_resumption_progress_when_already_up_to_date()
    {
        await CreateImageAsync("res1.jpg", 400, 300, MagickFormat.Jpeg);
        await CreateImageAsync("res2.png", 200, 200, MagickFormat.Png);
        var service = CreateService();

        await service.ProcessLibraryAsync(_library.Id, null, CancellationToken.None);

        var reported = new CollectingProgress<ScanProgress>();

        var result = await service.ProcessLibraryAsync(_library.Id, reported, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.UpToDateCount);
        Assert.NotEmpty(reported.Items);
        Assert.Contains(reported.Items, r => r.CurrentPath.Contains("Resuming") && r.FilesProcessed == 2);
    }

    [Fact]
    public async Task Changed_sources_become_stale_and_are_reprocessed()
    {
        var imagePath = await CreateImageAsync("changing.jpg", 500, 400, MagickFormat.Jpeg);
        var service = CreateService();
        await service.ProcessLibraryAsync(_library.Id, null, CancellationToken.None);

        // Replace with a DIFFERENT valid image (like an edited photo would be) and record
        // the observation exactly like a scan would after detecting size/mtime changes.
        using (var replacement = new MagickImage(MagickColors.Orange, 640, 480))
        {
            await replacement.WriteAsync(imagePath, MagickFormat.Jpeg);
        }

        var info = new FileInfo(imagePath);
        var item = (await _mediaItems.GetAllForLibraryAsync(_library.Id)).Single();
        await _mediaItems.RecordObservationAsync(
            item.Id, info.Length, info.LastWriteTimeUtc, MediaItemStatus.Present);

        var rerun = await service.ProcessLibraryAsync(_library.Id, null, CancellationToken.None);

        Assert.Equal(1, rerun.ProcessedCount);
        Assert.Equal(0, rerun.UpToDateCount);

        // Metadata reflects the replacement image's dimensions and stamps.
        var metadata = await new SqliteMediaMetadataRepository(_database)
            .FindForItemAsync(item.Id);
        Assert.Equal(640, metadata?.WidthPx);
        Assert.Equal(info.Length, metadata?.SourceFileSizeBytes);
    }

    [Fact]
    public async Task Corrupt_image_is_one_warning_and_the_run_still_succeeds()
    {
        CreateFile("broken.jpg", new string('\xFF', 256));
        await CreateImageAsync("good.png", 200, 150, MagickFormat.Png);
        var service = CreateService();

        var result = await service.ProcessLibraryAsync(_library.Id, null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.WarningCount);
        Assert.Equal(1, result.ProcessedCount);

        var corruptItem = (await _mediaItems.GetAllForLibraryAsync(_library.Id))
            .Single(item => item.FileName == "broken.jpg");
        Assert.Null(await new SqliteMediaMetadataRepository(_database).FindForItemAsync(corruptItem.Id));
    }

    [Fact]
    public async Task Avif_files_are_decoded_read_only()
    {
        await CreateImageAsync("modern.avif", 320, 240, MagickFormat.Avif);
        var service = CreateService();

        var result = await service.ProcessLibraryAsync(_library.Id, null, CancellationToken.None);

        Assert.True(result.Succeeded);
        var item = (await _mediaItems.GetAllForLibraryAsync(_library.Id)).Single();
        var thumbnails = new SqliteThumbnailRepository(_database);
        var grid = await thumbnails.FindForItemAsync(item.Id, ThumbnailVariant.Grid);
        Assert.NotNull(grid);
        Assert.True(File.Exists(Path.Combine(_paths.ThumbnailCacheDirectory, grid.RelativePath)));
    }

    [Fact]
    public async Task Processes_image_without_exif_extracts_date_from_filename()
    {
        await CreateImageAsync("IMG_20220815_143022.jpg", 400, 300, MagickFormat.Jpeg); // No EXIF make/datetime
        var service = CreateService();

        var result = await service.ProcessLibraryAsync(_library.Id, null, CancellationToken.None);

        Assert.True(result.Succeeded);
        var item = (await _mediaItems.GetAllForLibraryAsync(_library.Id))
            .Single(i => i.FileName == "IMG_20220815_143022.jpg");
        var metadata = await new SqliteMediaMetadataRepository(_database).FindForItemAsync(item.Id);
        Assert.NotNull(metadata);
        Assert.Equal(new DateTimeOffset(2022, 8, 15, 14, 30, 22, TimeSpan.Zero), metadata.DateTakenUtc);
    }

    [Fact]
    public async Task Cancellation_between_items_surfaces_as_OperationCanceledException()
    {
        await CreateImageAsync("one.jpg", 100, 100, MagickFormat.Jpeg);
        await CreateImageAsync("two.jpg", 100, 100, MagickFormat.Jpeg);
        using var gate = new BlockingMetadataReader();
        var service = CreateServiceWith(gate);

        var runTask = service.ProcessLibraryAsync(_library.Id, null, gate.CancellationToken);
        await gate.WaitFirstCallAsync(); // Deterministic stop point inside item #1.

        // Unblock the worker FIRST, otherwise awaiting the task below would deadlock.
        gate.Cancel();
        gate.Release();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runTask);
    }

    [Fact]
    public async Task Pause_wait_is_invoked_before_processing_each_item()
    {
        await CreateImageAsync("one.jpg", 100, 100, MagickFormat.Jpeg);
        await CreateImageAsync("two.jpg", 100, 100, MagickFormat.Jpeg);
        var service = CreateService();

        int pauseWaitCalls = 0;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runTask = service.ProcessLibraryAsync(
            _library.Id,
            progress: null,
            cancellationToken: CancellationToken.None,
            pauseWait: async token =>
            {
                Interlocked.Increment(ref pauseWaitCalls);
                await tcs.Task.WaitAsync(token);
            });

        // First item triggers pauseWait and waits
        while (Volatile.Read(ref pauseWaitCalls) == 0)
        {
            await Task.Yield();
        }

        Assert.False(runTask.IsCompleted);

        // Resume by releasing TCS
        tcs.SetResult();
        var result = await runTask;

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.ProcessedCount);
        Assert.Equal(2, pauseWaitCalls);
    }

    [Fact]
    public async Task Processes_multiple_images_concurrently_across_worker_threads()
    {
        for (var i = 1; i <= 8; i++)
        {
            await CreateImageAsync($"parallel_{i:00}.jpg", 320, 240, MagickFormat.Jpeg, make: "ParallelCam");
        }

        var service = new MediaProcessingService(
            _mediaItems,
            new SqliteMediaMetadataRepository(_database),
            new SqliteThumbnailRepository(_database),
            new ExifMetadataReader(NullLogger<ExifMetadataReader>.Instance),
            new MagickThumbnailGenerator(),
            _paths,
            NullLogger<MediaProcessingService>.Instance)
        {
            MaxDegreeOfParallelism = 4
        };

        var result = await service.ProcessLibraryAsync(_library.Id, progress: null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(8, result.ProcessedCount);
        Assert.Equal(0, result.WarningCount);

        var thumbnails = new SqliteThumbnailRepository(_database);
        var items = await _mediaItems.GetAllForLibraryAsync(_library.Id);
        Assert.Equal(8, items.Count);
        foreach (var item in items)
        {
            Assert.NotNull(await thumbnails.FindForItemAsync(item.Id, ThumbnailVariant.Grid));
            Assert.NotNull(await thumbnails.FindForItemAsync(item.Id, ThumbnailVariant.Preview));
        }
    }

    private MediaProcessingService CreateService() =>
        CreateServiceWith(new ExifMetadataReader(NullLogger<ExifMetadataReader>.Instance));

    private MediaProcessingService CreateServiceWith(IMetadataReader reader) => new(
        _mediaItems,
        new SqliteMediaMetadataRepository(_database),
        new SqliteThumbnailRepository(_database),
        reader,
        new MagickThumbnailGenerator(),
        _paths,
        NullLogger<MediaProcessingService>.Instance);

    /// <summary>Creates a real image file in the library root and seeds its catalog row.</summary>
    private async Task<string> CreateImageAsync(
        string name,
        uint width,
        uint height,
        MagickFormat format,
        string? make = null)
    {
        var fullPath = Path.Combine(_library.RootPath, name);
        using var image = new MagickImage(MagickColors.SkyBlue, width, height);
        if (make is not null)
        {
            // Verified against Magick.NET 14.16: ExifProfile fields survive JPEG writes;
            // SetAttribute-based EXIF and orientation tags do not (see ADR 0009).
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Make, make);
            exif.SetValue(ExifTag.Model, "Model Z");
            exif.SetValue(ExifTag.DateTime, "2026:08:24 12:00:00");
            image.SetProfile(exif);
        }

        await image.WriteAsync(fullPath, format);

        var info = new FileInfo(fullPath);
        await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: CatalogPaths.Normalize(fullPath),
            DisplayPath: fullPath,
            DirectoryPath: Path.GetDirectoryName(fullPath)!,
            FileName: name,
            Extension: Path.GetExtension(name),
            FileSizeBytes: info.Length,
            LastWriteTimeUtc: info.LastWriteTimeUtc,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present));
        return fullPath;
    }

    private void CreateFile(string name, string content)
    {
        var fullPath = Path.Combine(_library.RootPath, name);
        File.WriteAllText(fullPath, content);
        var info = new FileInfo(fullPath);
        _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: CatalogPaths.Normalize(fullPath),
            DisplayPath: fullPath,
            DirectoryPath: Path.GetDirectoryName(fullPath)!,
            FileName: name,
            Extension: Path.GetExtension(name),
            FileSizeBytes: info.Length,
            LastWriteTimeUtc: info.LastWriteTimeUtc,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present)).GetAwaiter().GetResult();
    }

    private static async Task AssertVariantAsync(
        SqliteThumbnailRepository repository,
        MediaItem item,
        ThumbnailVariant variant,
        int maxLongEdge,
        string thumbnailCacheDirectory)
    {
        var thumbnail = await repository.FindForItemAsync(item.Id, variant);
        Assert.NotNull(thumbnail);
        Assert.Equal("JPEG", thumbnail.Format);
        Assert.Equal(item.FileSizeBytes, thumbnail.SourceFileSizeBytes);

        // The stored relative path must be safe and resolve under the cache directory.
        Assert.DoesNotContain("..", thumbnail.RelativePath);
        Assert.StartsWith((item.Id % 100).ToString("00") + "/", thumbnail.RelativePath);

        // The rendered file exists and decodes within the long-edge budget.
        var renderedPath = Path.Combine(thumbnailCacheDirectory, thumbnail.RelativePath);
        Assert.True(File.Exists(renderedPath), $"Expected thumbnail at {renderedPath}");
        using var decoded = new MagickImage();
        await decoded.ReadAsync(renderedPath);
        Assert.True(Math.Max(decoded.Width, decoded.Height) <= maxLongEdge);
        Assert.Equal(thumbnail.WidthPx, (int)decoded.Width);
        Assert.Equal(thumbnail.HeightPx, (int)decoded.Height);
    }

    /// <summary>Minimal IApplicationPaths pointing only at what processing touches.</summary>
    private sealed class FakePaths : Core.Abstractions.IApplicationPaths
    {
        public FakePaths(string thumbnailCacheDirectory)
        {
            ThumbnailCacheDirectory = thumbnailCacheDirectory;
            Directory.CreateDirectory(thumbnailCacheDirectory);
        }

        public string RootDirectory => throw new NotSupportedException();

        public string DataDirectory => throw new NotSupportedException();

        public string CacheDirectory => throw new NotSupportedException();

        public string ThumbnailCacheDirectory { get; }

        public string LogsDirectory => throw new NotSupportedException();

        public string ModelsDirectory => throw new NotSupportedException();

        public string BackupsDirectory => throw new NotSupportedException();

        public string ExportsDirectory => throw new NotSupportedException();

        public string CatalogDatabasePath => throw new NotSupportedException();
    }

    /// <summary>Gates the first metadata read so cancellation lands mid-run deterministically.</summary>
    private sealed class BlockingMetadataReader : IMetadataReader, IDisposable
    {
        private readonly TaskCompletionSource _firstCall = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _canceller = new();
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public CancellationToken CancellationToken => _canceller.Token;

        public async Task<ImageFacts?> ReadAsync(string filePath, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                _firstCall.TrySetResult();
                await _release.Task; // Hold the pipeline inside item #1.
                _canceller.Token.ThrowIfCancellationRequested();
            }

            return ImageFacts.Empty;
        }

        public Task WaitFirstCallAsync() => _firstCall.Task.WaitAsync(TimeSpan.FromSeconds(5));

        public void Cancel() => _canceller.Cancel();

        public void Release() => _release.TrySetResult();

        public void Dispose() => _canceller.Dispose();
    }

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
