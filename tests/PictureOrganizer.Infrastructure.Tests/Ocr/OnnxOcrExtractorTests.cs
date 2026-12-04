using System.IO;
using Microsoft.ML.OnnxRuntime.Tensors;
using PictureOrganizer.Infrastructure.Ocr;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Ocr;

public sealed class OnnxOcrExtractorTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "po-ocr-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Missing_pack_folder_reports_unavailable_with_setup_hint()
    {
        using var extractor = new OnnxOcrExtractor(_tempRoot);

        var info = extractor.Describe();

        Assert.False(info.IsAvailable);
        Assert.Contains("not found", info.UnavailableReason);
        Assert.Contains("0023", info.UnavailableReason);
    }

    [Fact]
    public void Incomplete_pack_lists_missing_files()
    {
        var models = Path.Combine(_tempRoot, "models", OnnxOcrExtractor.PackFolderName);
        Directory.CreateDirectory(models);
        File.WriteAllText(Path.Combine(models, "det.onnx"), "placeholder");

        using var extractor = new OnnxOcrExtractor(Path.Combine(_tempRoot, "models"));

        var info = extractor.Describe();

        Assert.False(info.IsAvailable);
        Assert.Contains("rec.onnx", info.UnavailableReason);
        Assert.Contains("keys.txt", info.UnavailableReason);
    }

    [Fact]
    public async Task ExtractTextAsync_fails_softly_when_models_are_missing()
    {
        var dummyFile = Path.Combine(_tempRoot, "test.jpg");
        Directory.CreateDirectory(_tempRoot);
        File.WriteAllBytes(dummyFile, [1, 2, 3]);

        using var extractor = new OnnxOcrExtractor(_tempRoot);

        var result = await extractor.ExtractTextAsync(dummyFile);

        Assert.False(result.Success);
        Assert.Contains("not found", result.Error);
    }

    [Fact]
    public void ComputeDetectionDimensions_returns_multiples_of_32()
    {
        var (w1, h1) = OnnxOcrExtractor.ComputeDetectionDimensions(1920, 1080, 960);
        Assert.Equal(0, w1 % 32);
        Assert.Equal(0, h1 % 32);
        Assert.True(Math.Max(w1, h1) <= 960);

        var (w2, h2) = OnnxOcrExtractor.ComputeDetectionDimensions(15, 20, 960);
        Assert.True(w2 >= 32);
        Assert.True(h2 >= 32);
        Assert.Equal(0, w2 % 32);
        Assert.Equal(0, h2 % 32);
    }

    [Fact]
    public void ExtractBoxesFromProbabilityMap_extracts_connected_components()
    {
        // 64x64 probability map with a high-confidence rectangle from (10, 10) to (30, 25)
        var map = new DenseTensor<float>(new[] { 1, 1, 64, 64 });
        for (var y = 10; y <= 25; y++)
        {
            for (var x = 10; x <= 30; x++)
            {
                map[0, 0, y, x] = 0.95f;
            }
        }

        var boxes = OnnxOcrExtractor.ExtractBoxesFromProbabilityMap(map, 64, 64, 640, 640);

        Assert.Single(boxes);
        var box = boxes[0];
        // Coordinate scaling 640/64 = 10x
        Assert.True(box.X >= 70 && box.X <= 110);
        Assert.True(box.Y >= 70 && box.Y <= 110);
        Assert.True(box.Width > 150);
        Assert.True(box.Height > 100);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
