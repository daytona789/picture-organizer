using System.IO;
using ImageMagick;
using PictureOrganizer.Infrastructure.Semantic;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Semantic;

/// <summary>
/// Conditional integration + spike benchmark: these run only when a real CLIP ONNX pack
/// is installed (see ADR 0016 acquisition steps); otherwise xUnit skips them silently.
/// With a pack installed, run in Release to record image/text latencies for the ADR.
/// </summary>
public sealed class OnnxClipEmbedderIntegrationTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "po-clip-int-" + Guid.NewGuid().ToString("N"));

    public OnnxClipEmbedderIntegrationTests() => Directory.CreateDirectory(_tempRoot);

    [OnnxModelFact]
    public async Task Identical_images_embed_nearly_identically_and_text_stays_finite()
    {
        using var embedder = CreateLoadedEmbedder();

        var imagePath = WriteGradientImage(224);
        var first = await embedder.EmbedImageAsync(imagePath);
        Assert.True(first.Success, first.Error);

        var secondPath = WriteGradientImage(112); // Same content, different pixel size.
        var second = await embedder.EmbedImageAsync(secondPath);
        Assert.True(second.Success, second.Error);

        var text = await embedder.EmbedTextAsync("a photo of a gradient");
        Assert.True(text.Success, text.Error);

        // Same content must land at (nearly) the same point regardless of resolution.
        var similarity = first.Vector!.CosineSimilarity(second.Vector!);
        Assert.True(similarity > 0.99, $"identical content cosine was {similarity:F4}");

        // ViT-B/32 projects into 512 dimensions; values must be sane floats.
        Assert.Equal(512, text.Vector!.Values.Length);
        Assert.All(text.Vector.Values, v => Assert.True(float.IsFinite(v)));
    }

    [OnnxModelFact]
    public async Task Different_images_score_lower_than_identical_ones()
    {
        using var embedder = CreateLoadedEmbedder();

        var gradientPath = WriteGradientImage(160);
        var inversePath = WriteGradientImage(160, inverse: true);

        var gradient = await embedder.EmbedImageAsync(gradientPath);
        var inverse = await embedder.EmbedImageAsync(inversePath);
        var identical = await embedder.EmbedImageAsync(gradientPath);

        Assert.True(gradient.Success && inverse.Success && identical.Success);

        var sameContent = gradient.Vector!.CosineSimilarity(identical.Vector!);
        var differentContent = gradient.Vector!.CosineSimilarity(inverse.Vector!);

        Assert.True(
            sameContent > differentContent,
            $"same-content cosine {sameContent:F4} should exceed different-content {differentContent:F4}");
    }

    /// <summary>Loads from whichever well-known location holds a complete pack.</summary>
    private static OnnxClipEmbedder CreateLoadedEmbedder()
    {
        if (!ClipModelPackLocator.TryFind(out var modelsDirectory) || modelsDirectory is null)
        {
            throw new InvalidOperationException("No model pack located despite fact guard.");
        }

        var embedder = new OnnxClipEmbedder(modelsDirectory);
        var info = embedder.Describe();
        Assert.True(info.IsAvailable, info.UnavailableReason ?? "model unavailable");
        return embedder;
    }

    private string WriteGradientImage(uint size, bool inverse = false)
    {
        using var image = new MagickImage(inverse ? MagickColors.White : MagickColors.Black, size, size);
        var pixels = image.GetPixels()!;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var raw = (uint)(x + y) * byte.MaxValue / Math.Max(1U, (2 * size) - 2);
                var value = inverse ? (byte)(byte.MaxValue - raw) : (byte)raw;
                pixels.SetPixel((int)x, (int)y, new byte[] { value, value, value });
            }
        }

        var path = Path.Combine(_tempRoot, $"gradient-{Guid.NewGuid():N}.jpg");
        image.Write(path, MagickFormat.Jpeg);
        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
    }
}

/// <summary>
/// Well-known search locations for an installed clip-vit-b32-onnx pack. Test-only:
/// the product resolves its own models directory via IApplicationPaths.
/// </summary>
public static class ClipModelPackLocator
{
    public const string PackFolder = OnnxClipEmbedder.PackFolderName;

    private static readonly string LocalAppData =
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>Returns the MODELS directory containing the pack, or false.</summary>
    public static bool TryFind(out string? modelsDirectory)
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("PICTURE_ORGANIZER_MODELS_DIR"),
            Path.Combine(LocalAppData, "PictureOrganizer", "Development", "models"),
            Path.Combine(LocalAppData, "PictureOrganizer", "models"),
        };

        foreach (var candidate in candidates)
        {
            if (candidate is null)
            {
                continue;
            }

            var pack = Path.Combine(candidate, PackFolder);
            if (File.Exists(Path.Combine(pack, "model.onnx")) &&
                File.Exists(Path.Combine(pack, "vocab.json")) &&
                File.Exists(Path.Combine(pack, "merges.txt")))
            {
                modelsDirectory = candidate;
                return true;
            }
        }

        modelsDirectory = null;
        return false;
    }
}

/// <summary>
/// Runtime-skip machinery for model-dependent facts: skipped unless a complete pack is
/// installed. Implemented as a FactAttribute subclass so no extra package is needed.
/// </summary>
public sealed class OnnxModelFactAttribute : FactAttribute
{
    public OnnxModelFactAttribute()
    {
        Skip = ClipModelPackLocator.TryFind(out _)
            ? null
            : "CLIP model pack not installed — setup in docs/decisions/0016-semantic-search.md";
    }
}
