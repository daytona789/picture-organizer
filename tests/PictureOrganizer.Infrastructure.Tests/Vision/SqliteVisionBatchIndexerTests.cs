using System.IO;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using PictureOrganizer.Infrastructure.Vision;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Vision;

public sealed class SqliteVisionBatchIndexerTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteLibraryRepository _libraries;
    private readonly SqliteMediaItemRepository _mediaItems;
    private readonly SqliteVisionSuggestionRepository _suggestions;
    private readonly Library _library;

    public SqliteVisionBatchIndexerTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();
        _libraries = new SqliteLibraryRepository(_database);
        _mediaItems = new SqliteMediaItemRepository(_database);
        _suggestions = new SqliteVisionSuggestionRepository(_database);

        var libFolder = Directory.CreateDirectory(Path.Combine(_tempRoot, "photos"));
        _library = _libraries.CreateAsync(new Library(0, "Photos", libFolder.FullName, libFolder.FullName, DateTimeOffset.UtcNow))
            .GetAwaiter().GetResult();
    }

    [Fact]
    public async Task ProcessLibraryAsync_when_model_unavailable_returns_soft_failure()
    {
        var stub = new StubVisionAssistant(available: false, reason: "Server offline");
        var indexer = new SqliteVisionBatchIndexer(_database, stub, _suggestions);

        var result = await indexer.ProcessLibraryAsync(_library.Id);

        Assert.False(result.ModelAvailable);
        Assert.Equal("Server offline", result.ModelUnavailableReason);
        Assert.Equal(0, stub.AnalyzeCallCount);
    }

    [Fact]
    public async Task ProcessLibraryAsync_analyzes_candidates_and_saves_pending_suggestions()
    {
        var file1 = Path.Combine(_library.RootPath, "test1.jpg");
        var file2 = Path.Combine(_library.RootPath, "test2.png");
        await File.WriteAllBytesAsync(file1, [1, 2, 3]);
        await File.WriteAllBytesAsync(file2, [4, 5, 6]);

        var item1 = await AddItemAsync("test1.jpg", file1);
        var item2 = await AddItemAsync("test2.png", file2);

        var stub = new StubVisionAssistant(available: true);
        var indexer = new SqliteVisionBatchIndexer(_database, stub, _suggestions);

        var progress = new CollectingProgress<VisionBatchProgress>();

        var result = await indexer.ProcessLibraryAsync(_library.Id, progress);

        Assert.True(result.ModelAvailable);
        Assert.Equal(2, result.FilesIndexed);
        Assert.Equal(0, result.FilesReused);
        Assert.Equal(4, result.SuggestionsCreated); // 1 caption + 1 tag per item = 2 * 2 = 4
        Assert.Equal(2, stub.AnalyzeCallCount);

        var suggestions1 = await _suggestions.GetForMediaItemAsync(item1.Id);
        Assert.Contains(suggestions1, s => s.Kind == VisionSuggestionKind.Tag && s.Content == "landscape" && s.Status == VisionSuggestionStatus.Pending);
        Assert.Contains(suggestions1, s => s.Kind == VisionSuggestionKind.Caption && s.Content == "A sunny day" && s.Status == VisionSuggestionStatus.Pending);
    }

    [Fact]
    public async Task ProcessLibraryAsync_skips_already_analyzed_items_as_reused()
    {
        var file1 = Path.Combine(_library.RootPath, "already_tagged.jpg");
        var file2 = Path.Combine(_library.RootPath, "needs_tagging.jpg");
        await File.WriteAllBytesAsync(file1, [1, 2, 3]);
        await File.WriteAllBytesAsync(file2, [4, 5, 6]);

        var item1 = await AddItemAsync("already_tagged.jpg", file1);
        var item2 = await AddItemAsync("needs_tagging.jpg", file2);

        // Pre-populate item1 with a suggestion
        await _suggestions.ReplacePendingAsync(item1.Id, "Old caption", ["mountain"], "test-model");

        var stub = new StubVisionAssistant(available: true);
        var indexer = new SqliteVisionBatchIndexer(_database, stub, _suggestions);

        var result = await indexer.ProcessLibraryAsync(_library.Id);

        Assert.Equal(1, result.FilesIndexed);
        Assert.Equal(1, result.FilesReused);
        Assert.Equal(2, result.SuggestionsCreated); // only for item2
        Assert.Equal(1, stub.AnalyzeCallCount);
    }

    [Fact]
    public async Task ProcessLibraryAsync_honors_cancellation_token()
    {
        var file1 = Path.Combine(_library.RootPath, "cancel.jpg");
        await File.WriteAllBytesAsync(file1, [1, 2, 3]);
        await AddItemAsync("cancel.jpg", file1);

        var stub = new StubVisionAssistant(available: true);
        var indexer = new SqliteVisionBatchIndexer(_database, stub, _suggestions);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            indexer.ProcessLibraryAsync(_library.Id, cancellationToken: cts.Token));
    }

    private async Task<MediaItem> AddItemAsync(string fileName, string fullPath)
    {
        var fi = new FileInfo(fullPath);
        var normalized = CatalogPaths.Normalize(fullPath);
        var dir = CatalogPaths.Normalize(Path.GetDirectoryName(fullPath)!);
        return await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: normalized,
            DisplayPath: fullPath,
            DirectoryPath: dir,
            FileName: fileName,
            Extension: Path.GetExtension(fileName),
            FileSizeBytes: fi.Length,
            LastWriteTimeUtc: fi.LastWriteTimeUtc,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Best effort cleanup.
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-vision-batch-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class StubVisionAssistant(bool available, string? reason = null) : ILocalVisionAssistant
    {
        public int AnalyzeCallCount { get; private set; }

        public VisionServiceInfo Describe() => available
            ? new VisionServiceInfo(true, "http://127.0.0.1:1234", ["qwen-test"], "qwen-test", null)
            : VisionServiceInfo.Missing("http://127.0.0.1:1234", reason ?? "Unavailable");

        public void SelectModel(string modelId) { }

        public Task<VisionAnalysisResult> AnalyzeImageAsync(string imagePath, CancellationToken cancellationToken = default)
        {
            AnalyzeCallCount++;
            return Task.FromResult(VisionAnalysisResult.Ok("A sunny day", ["landscape"], 50.0));
        }
    }
}
