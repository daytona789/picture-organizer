using System.IO;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Infrastructure.Semantic;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Semantic;

/// <summary>Embedding math and the graceful no-model path (ADR 0015).</summary>
public sealed class EmbeddingBasicsTests
{
    [Fact]
    public void Cosine_similarity_matches_direction_intuition()
    {
        var east = new EmbeddingVector([1, 0, 0]);
        var northEast = new EmbeddingVector([1, 1, 0]);
        var west = new EmbeddingVector([-2, 0, 0]);

        Assert.Equal(1.0, new EmbeddingVector([3, 4, 0]).CosineSimilarity(new EmbeddingVector([6, 8, 0])), 6);
        Assert.Equal(0.0, east.CosineSimilarity(new EmbeddingVector([0, 5, 0])), 6);
        Assert.Equal(-1.0, east.CosineSimilarity(west), 6);

        // Magnitude-invariant, diagonal counts as halfway.
        Assert.Equal(Math.Sqrt(0.5), east.CosineSimilarity(northEast), 6);
    }

    [Fact]
    public void Zero_vector_similarity_is_defined_as_zero()
    {
        Assert.Equal(0.0, new EmbeddingVector([0, 0]).CosineSimilarity(new EmbeddingVector([1, 2])));
    }

    [Fact]
    public void Dimension_mismatch_throws_instead_of_returning_garbage()
    {
        Assert.Throws<ArgumentException>(
            () => new EmbeddingVector([1, 2, 3]).CosineSimilarity(new EmbeddingVector([1, 2])));
    }

    [Fact]
    public void Missing_model_pack_reports_clean_unavailability()
    {
        using var temp = new TempModelRoot();
        using var embedder = new OnnxClipEmbedder(temp.Path);

        var info = embedder.Describe();

        Assert.False(info.IsAvailable);
        Assert.Null(info.Description);
        // Folder exists but the pack files are absent → per-file missing report.
        Assert.Contains("missing: model.onnx", info.UnavailableReason);
        Assert.Equal(Path.Combine(temp.Path, OnnxClipEmbedder.PackFolderName), info.ModelDirectory);
    }

    [Fact]
    public async Task Embedding_without_model_fails_with_message_never_throws()
    {
        using var temp = new TempModelRoot();
        using var embedder = new OnnxClipEmbedder(temp.Path);

        var imageResult = await embedder.EmbedImageAsync(@"C:\nonexistent\photo.jpg");
        var textResult = await embedder.EmbedTextAsync("a photo of a dog");

        Assert.False(imageResult.Success);
        Assert.False(textResult.Success);
        Assert.NotNull(imageResult.Error);
        Assert.NotNull(textResult.Error);
        Assert.Null(imageResult.Vector);
        Assert.Null(textResult.Vector);
    }

    /// <summary>Empty throwaway models directory per test.</summary>
    private sealed class TempModelRoot : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "po-embed-" + Guid.NewGuid().ToString("N"));

        public TempModelRoot() => Directory.CreateDirectory(System.IO.Path.Combine(Path, OnnxClipEmbedder.PackFolderName));

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
