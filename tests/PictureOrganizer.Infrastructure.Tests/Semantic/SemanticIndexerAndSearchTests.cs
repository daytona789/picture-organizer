using System.IO;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Semantic;

/// <summary>
/// Semantic indexing + meaning-based ranking (ADR 0017) with deterministic fake
/// embeddings: unit vectors along axes let cosine expectations be exact without a model.
/// </summary>
public sealed class SemanticIndexerAndSearchTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly Library _library;
    private readonly SqliteMediaItemRepository _mediaItems;
    private readonly FakeEmbedder _embedder;
    private readonly SqliteSemanticIndexer _indexer;
    private readonly SqliteSearchQuery _searchQuery;

    public SemanticIndexerAndSearchTests()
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

        _embedder = new FakeEmbedder();
        _indexer = new SqliteSemanticIndexer(_database, _embedder);
        _searchQuery = new SqliteSearchQuery(_database, _embedder);
    }

    [Fact]
    public async Task Missing_model_reports_unavailability_and_does_nothing()
    {
        await AddImageAsync("a.jpg");
        _embedder.Available = false;

        var result = await _indexer.IndexAsync(_library.Id, progress: null);

        Assert.False(result.ModelAvailable);
        Assert.Equal(0, result.Indexed);
        Assert.Contains("not installed", result.ModelUnavailableReason);
        Assert.Equal(0, _embedder.EmbedCalls);
    }

    [Fact]
    public async Task Indexing_stores_vectors_then_reuses_them_until_change()
    {
        _embedder.VectorFor = _ => new float[] { 1f, 0f, 0f };
        await AddImageAsync("one.jpg");
        await AddImageAsync("two.jpg");

        var first = await IndexAsync();
        Assert.True(first.ModelAvailable);
        Assert.Equal(2, first.Indexed);
        Assert.Equal(2, _embedder.EmbedCalls);

        // Second run: everything fresh → no embedding calls at all.
        var second = await IndexAsync();
        Assert.Equal(0, second.Indexed);
        Assert.Equal(2, second.Reused);
        Assert.Equal(2, _embedder.EmbedCalls);

        // Rewriting one file (same length) invalidates only that row.
        await File.WriteAllTextAsync(FullPath("one.jpg"), new string('x', FileBytes("two.jpg").Length));
        Touch(FullPath("one.jpg"));
        var third = await IndexAsync();
        Assert.Equal(1, third.Indexed);
        Assert.Equal(1, third.Reused);
        Assert.Equal(3, _embedder.EmbedCalls); // Only one re-embed.
    }

    [Fact]
    public async Task Undecodable_files_are_skipped_without_failing()
    {
        await AddRawFileAsync("junk.jpg", "not an image");
        await AddImageAsync("good.jpg");
        _embedder.VectorFor = fileName => fileName == "junk.jpg"
            ? null! // Simulates decode failure for this one file.
            : new float[] { 1f, 0f, 0f };

        var result = await IndexAsync();

        Assert.Equal(1, result.Skipped);
        Assert.Equal(1, result.Indexed);
    }

    [Fact]
    public async Task Semantic_search_ranks_by_cosine_to_the_query_vector()
    {
        var beach = await AddImageAsync("beach.jpg");
        var dog = await AddImageAsync("dog.jpg");
        var city = await AddImageAsync("city.jpg");

        // Deterministic axis vectors per file name.
        _embedder.VectorFor = fileName => fileName switch
        {
            "beach.jpg" => [1f, 0f, 0f],
            "dog.jpg" => [0.9f, 0.1f, 0f],   // Close to the query direction.
            _ => [0f, 0f, 1f],
        };
        _embedder.QueryVector = [0.95f, 0.05f, 0f]; // Points at "dog-like".

        await IndexAsync();

        var request = new SearchRequest(
            _library.Id,
            Query: string.Empty,
            FavoritesOnly: false,
            MinRating: null,
            TagId: null,
            Offset: 0,
            Limit: 10,
            SemanticText: "a dog on a beach");
        var result = await _searchQuery.SearchAsync(request);

        // The orthogonal city vector falls below the similarity floor and drops out.
        // Exact math: query [0.95, 0.05, 0]; beach cos ≈ 0.9986 > dog cos ≈ 0.9984.
        Assert.True(result.TotalCount == 2,
            $"expected 2 matches, got {result.TotalCount}: [{string.Join(", ", result.Entries.Select(e => e.FileName))}]");
        Assert.Equal("beach.jpg", result.Entries[0].FileName);   // Highest cosine first.
        Assert.Equal("dog.jpg", result.Entries[1].FileName);
    }

    [Fact]
    public async Task Structured_filters_combine_with_semantic_ranking()
    {
        var favorite = await AddImageAsync("fav-dog.jpg");
        await AddImageAsync("plain-dog.jpg");
        await _mediaItems.SetFavoriteAsync(favorite.Id, true);

        _embedder.VectorFor = _ => [1f, 0f, 0f];
        _embedder.QueryVector = [1f, 0f, 0f];
        await IndexAsync();

        var request = new SearchRequest(
            _library.Id,
            Query: string.Empty,
            FavoritesOnly: true,
            MinRating: null,
            TagId: null,
            Offset: 0,
            Limit: 10,
            SemanticText: "dogs");
        var result = await _searchQuery.SearchAsync(request);

        var entry = Assert.Single(result.Entries);
        Assert.Equal(favorite.Id, entry.MediaItemId);
        Assert.Equal(1, result.TotalCount);
    }

    [Fact]
    public async Task Empty_index_yields_empty_result_not_failure()
    {
        await AddImageAsync("never-indexed.jpg");

        var request = new SearchRequest(
            _library.Id, string.Empty, false, null, null, 0, 10,
            SemanticText: "anything");
        var result = await _searchQuery.SearchAsync(request);

        Assert.Equal(0, result.TotalCount);
        Assert.Empty(result.Entries);
    }

    private Task<SemanticIndexResult> IndexAsync() => _indexer.IndexAsync(_library.Id, progress: null);

    private long FileLength(string relative) => new FileInfo(FullPath(relative)).Length;

    private byte[] FileBytes(string relative) => File.ReadAllBytes(FullPath(relative));

    private async Task<MediaItem> AddImageAsync(string relative)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("fake image bytes for " + relative);
        return await AddRawBytesAsync(relative, bytes);
    }

    private async Task<MediaItem> AddRawFileAsync(string relative, string content)
    {
        return await AddRawBytesAsync(relative, System.Text.Encoding.UTF8.GetBytes(content));
    }

    private async Task<MediaItem> AddRawBytesAsync(string relative, byte[] bytes)
    {
        var fullPath = FullPath(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await File.WriteAllBytesAsync(fullPath, bytes);
        var info = new FileInfo(fullPath);
        return await _mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: CatalogPaths.Normalize(fullPath),
            DisplayPath: fullPath,
            DirectoryPath: CatalogPaths.Normalize(Path.GetDirectoryName(fullPath)!),
            FileName: Path.GetFileName(fullPath),
            Extension: Path.GetExtension(fullPath),
            FileSizeBytes: info.Length,
            LastWriteTimeUtc: info.LastWriteTimeUtc,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present));
    }

    private static void Touch(string path) =>
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(2));

    private sealed class FakeEmbedder : IImageTextEmbedder
    {
        public bool Available { get; set; } = true;

        public int EmbedCalls { get; private set; }

        public Func<string, float[]>? VectorFor { get; set; }

        public float[]? QueryVector { get; set; }

        public EmbeddingModelInfo Describe() => Available
            ? new EmbeddingModelInfo(true, @"C:\models", "Fake CLIP", 3, null)
            : EmbeddingModelInfo.Missing(@"C:\models", "model pack not installed");

        public Task<ImageTextEmbeddingResult> EmbedImageAsync(string imagePath, CancellationToken cancellationToken = default)
        {
            EmbedCalls++;
            if (!Available || VectorFor is null)
            {
                return Task.FromResult(ImageTextEmbeddingResult.Fail("unavailable"));
            }

            var vector = VectorFor(Path.GetFileName(imagePath));
            return vector is null
                ? Task.FromResult(ImageTextEmbeddingResult.Fail("image could not be decoded"))
                : Task.FromResult(ImageTextEmbeddingResult.Ok(new EmbeddingVector(vector)));
        }

        public Task<ImageTextEmbeddingResult> EmbedTextAsync(string text, CancellationToken cancellationToken = default) =>
            !Available || QueryVector is null
                ? Task.FromResult(ImageTextEmbeddingResult.Fail("unavailable"))
                : Task.FromResult(ImageTextEmbeddingResult.Ok(new EmbeddingVector(QueryVector)));
    }

    private string FullPath(string relative) => Path.Combine(_library.RootPath, relative.Replace('\\', '/'));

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

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-semantic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
