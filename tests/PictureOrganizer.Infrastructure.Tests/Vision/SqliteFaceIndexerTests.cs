using System.IO;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Infrastructure.Data;
using PictureOrganizer.Infrastructure.Vision;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Vision;

public sealed class SqliteFaceIndexerTests : IDisposable
{
    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly Library _library;
    private readonly MediaItem _itemA;
    private readonly MediaItem _itemB;
    private readonly SqlitePersonRepository _personRepository;

    public SqliteFaceIndexerTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog.db"));
        _database.Initialize();
        var libraries = new SqliteLibraryRepository(_database);
        var mediaItems = new SqliteMediaItemRepository(_database);
        _personRepository = new SqlitePersonRepository(_database);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "photos"));
        _library = libraries.CreateAsync(new Library(
            Id: 0,
            Name: "Photos",
            RootPath: root.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(root.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow)).GetAwaiter().GetResult();

        var pathA = Path.Combine(root.FullName, "a.jpg");
        var pathB = Path.Combine(root.FullName, "b.jpg");
        File.WriteAllBytes(pathA, [1, 2, 3]);
        File.WriteAllBytes(pathB, [4, 5, 6]);

        _itemA = mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: CatalogPaths.Normalize(pathA),
            DisplayPath: pathA,
            DirectoryPath: root.FullName,
            FileName: "a.jpg",
            Extension: ".jpg",
            FileSizeBytes: new FileInfo(pathA).Length,
            LastWriteTimeUtc: new FileInfo(pathA).LastWriteTimeUtc,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present)).GetAwaiter().GetResult();

        _itemB = mediaItems.AddAsync(new MediaItem(
            Id: 0,
            LibraryId: _library.Id,
            NormalizedPath: CatalogPaths.Normalize(pathB),
            DisplayPath: pathB,
            DirectoryPath: root.FullName,
            FileName: "b.jpg",
            Extension: ".jpg",
            FileSizeBytes: new FileInfo(pathB).Length,
            LastWriteTimeUtc: new FileInfo(pathB).LastWriteTimeUtc,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present)).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task IndexAllAsync_returns_unavailable_when_model_pack_is_missing()
    {
        var stubAnalyzer = new StubFaceAnalyzer(FaceModelInfo.Missing("dir", "models missing"), null);
        var indexer = new SqliteFaceIndexer(_database, stubAnalyzer, _personRepository);

        var result = await indexer.IndexAllAsync();

        Assert.False(result.ModelAvailable);
        Assert.Equal("models missing", result.ModelUnavailableReason);
    }

    [Fact]
    public async Task IndexLibraryAsync_detects_faces_and_clusters_people()
    {
        var vec1 = new float[128];
        vec1[0] = 1f;
        var vec2 = new float[128];
        vec2[0] = 0.99f;
        vec2[1] = 0.05f;

        var detectedA = new[] { new DetectedFace(10, 10, 50, 50, 0.95f, vec1) };
        var detectedB = new[] { new DetectedFace(20, 20, 50, 50, 0.92f, vec2) };

        var stubAnalyzer = new StubFaceAnalyzer(
            new FaceModelInfo(true, "dir", "ok", null),
            path => path.EndsWith("a.jpg") ? detectedA : detectedB);

        var indexer = new SqliteFaceIndexer(_database, stubAnalyzer, _personRepository);

        var result = await indexer.IndexLibraryAsync(_library.Id, clusterThreshold: 0.363);

        Assert.True(result.ModelAvailable);
        Assert.Equal(2, result.FilesIndexed);
        Assert.Equal(0, result.FilesReused);
        Assert.Equal(2, result.FacesFound);
        Assert.Equal(1, result.ClustersFormed); // Because vec1 and vec2 have cosine similarity > 0.99, they cluster into 1 person!

        var people = await _personRepository.GetAllSummariesAsync();
        Assert.Single(people);
        Assert.Equal(2, people[0].FaceCount);
        Assert.Equal(2, people[0].PhotoCount);

        // Second run reuses fresh faces.
        var secondResult = await indexer.IndexLibraryAsync(_library.Id);
        Assert.Equal(0, secondResult.FilesIndexed);
        Assert.Equal(2, secondResult.FilesReused);
        Assert.Equal(2, secondResult.FacesFound);
        Assert.Equal(0, secondResult.ClustersFormed);
    }

    [Fact]
    public async Task IndexLibraryAsync_handles_cancellation_gracefully_without_throwing()
    {
        var vec1 = new float[128];
        vec1[0] = 1.0f;

        using var cts = new CancellationTokenSource();
        var analyzer = new StubFaceAnalyzer(
            new FaceModelInfo(true, @"C:\models", "stub", null),
            path =>
            {
                cts.Cancel();
                return [new DetectedFace(10, 10, 50, 50, 0.95f, vec1)];
            });

        var indexer = new SqliteFaceIndexer(_database, analyzer, _personRepository);

        var result = await indexer.IndexLibraryAsync(_library.Id, cancellationToken: cts.Token);

        Assert.True(result.IsCanceled);
    }

    [Fact]
    public async Task Photos_with_zero_faces_are_remembered_and_reused_on_subsequent_runs()
    {
        var analyzeCount = 0;
        var analyzer = new StubFaceAnalyzer(
            new FaceModelInfo(true, @"C:\models", "stub", null),
            path =>
            {
                analyzeCount++;
                return []; // Zero faces found in these photos!
            });

        var indexer = new SqliteFaceIndexer(_database, analyzer, _personRepository);

        // First run analyzes 2 photos (both have 0 faces).
        var firstResult = await indexer.IndexLibraryAsync(_library.Id);
        Assert.Equal(2, firstResult.FilesIndexed);
        Assert.Equal(0, firstResult.FilesReused);
        Assert.Equal(0, firstResult.FacesFound);
        Assert.Equal(2, analyzeCount);

        // Second run must reuse both photos with 0 faces without re-analyzing!
        var secondResult = await indexer.IndexLibraryAsync(_library.Id);
        Assert.Equal(0, secondResult.FilesIndexed);
        Assert.Equal(2, secondResult.FilesReused);
        Assert.Equal(0, secondResult.FacesFound);
        Assert.Equal(2, analyzeCount); // analyzeCount did NOT increase!
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-indexer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class StubFaceAnalyzer(FaceModelInfo info, Func<string, IReadOnlyList<DetectedFace>>? faceProvider) : IFaceAnalyzer
    {
        public FaceModelInfo Describe() => info;

        public Task<FaceAnalysisResult> AnalyzeAsync(string imagePath, CancellationToken cancellationToken = default)
        {
            if (faceProvider is null)
            {
                return Task.FromResult(FaceAnalysisResult.Fail("no model"));
            }

            var faces = faceProvider(imagePath);
            return Task.FromResult(FaceAnalysisResult.Ok(faces, 10));
        }
    }
}
