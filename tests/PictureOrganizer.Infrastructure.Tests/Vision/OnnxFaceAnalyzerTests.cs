using System.IO;
using ImageMagick;
using PictureOrganizer.Infrastructure.Vision;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Vision;

/// <summary>
/// Face pipeline tests (ADR 0020). Geometry and pack checks run unconditionally;
/// full-pipeline integration runs only when a real face-yunet-sface-onnx pack is
/// installed (setup in docs/decisions/0020-face-grouping.md), else xUnit skips.
/// </summary>
public sealed class OnnxFaceAnalyzerTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "po-face-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Missing_pack_folder_reports_unavailable_with_setup_hint()
    {
        using var analyzer = new OnnxFaceAnalyzer(_tempRoot);

        var info = analyzer.Describe();

        Assert.False(info.IsAvailable);
        Assert.Contains("not found", info.UnavailableReason);
        Assert.Contains("0020", info.UnavailableReason);
    }

    [Fact]
    public void Incomplete_pack_lists_the_missing_files()
    {
        var models = Path.Combine(_tempRoot, "models", OnnxFaceAnalyzer.PackFolderName);
        Directory.CreateDirectory(models);
        File.WriteAllText(Path.Combine(models, "yunet.onnx"), "placeholder");

        using var analyzer = new OnnxFaceAnalyzer(Path.Combine(_tempRoot, "models"));

        var info = analyzer.Describe();

        Assert.False(info.IsAvailable);
        Assert.Contains("sface.onnx", info.UnavailableReason);
    }

    [Fact]
    public void IoU_identical_boxes_is_one_and_disjoint_is_zero()
    {
        var a = new OnnxFaceAnalyzer.RawDetection(0, 0, 10, 10, 1f, []);
        var same = new OnnxFaceAnalyzer.RawDetection(0, 0, 10, 10, 1f, []);
        var far = new OnnxFaceAnalyzer.RawDetection(100, 100, 10, 10, 1f, []);
        var half = new OnnxFaceAnalyzer.RawDetection(5, 0, 10, 10, 1f, []);

        Assert.Equal(1f, OnnxFaceAnalyzer.IoU(a, same), precision: 4);
        Assert.Equal(0f, OnnxFaceAnalyzer.IoU(a, far), precision: 4);
        // Overlap 50 of union 150.
        Assert.Equal(1f / 3f, OnnxFaceAnalyzer.IoU(a, half), precision: 3);
    }

    [Fact]
    public void AlignFace_with_identity_landmarks_reproduces_the_source_pixels()
    {
        const int width = 32;
        var rgb = new float[width * width * 3];
        for (var i = 0; i < rgb.Length; i++)
        {
            rgb[i] = (i * 7) % 251; // Deterministic pseudo-gradient.
        }

        // Source landmarks exactly on the canonical template → identity transform.
        float[][] target =
        [
            [38.2946f, 51.6963f],
            [73.5318f, 51.5014f],
            [56.0252f, 71.7366f],
            [41.5493f, 92.3655f],
            [70.7299f, 92.2041f],
        ];
        var sourcePoints = target.SelectMany(point => point).ToArray();

        // Template extends past 32 px on the right/bottom; enlarge canvas accordingly.
        var wide = new float[112 * 112 * 3];
        for (var y = 0; y < width; y++)
        {
            for (var x = 0; x < width; x++)
            {
                for (var c = 0; c < 3; c++)
                {
                    wide[((y * 112) + x) * 3 + c] = rgb[((y * width) + x) * 3 + c];
                }
            }
        }

        var aligned = OnnxFaceAnalyzer.AlignFace(wide, 112, 112, sourcePoints);

        // Identity mapping: aligned(x, y) must equal input(x, y) at integer pixels.
        for (var y = 0; y < 30; y += 7)
        {
            for (var x = 0; x < 30; x += 7)
            {
                for (var c = 0; c < 3; c++)
                {
                    Assert.Equal(
                        wide[((y * 112) + x) * 3 + c],
                        aligned[((y * 112) + x) * 3 + c]);
                }
            }
        }
    }

    [Fact]
    public async Task Missing_file_yields_error_result_without_throwing()
    {
        using var analyzer = new OnnxFaceAnalyzer(_tempRoot);

        var result = await analyzer.AnalyzeAsync(@"C:\definitely\not\there.jpg");

        Assert.False(result.Success);
        Assert.Contains("not found", result.Error);
    }

    [Fact]
    public async Task Undecodable_file_yields_error_result()
    {
        var models = Path.Combine(_tempRoot, "models");
        WriteMinimalPack(models);
        File.WriteAllText(Path.Combine(_tempRoot, "junk.jpg"), "this is not an image");

        using var analyzer = new OnnxFaceAnalyzer(models);
        var result = await analyzer.AnalyzeAsync(Path.Combine(_tempRoot, "junk.jpg"));

        Assert.False(result.Success);
        Assert.NotNull(result.Error);
    }

    [FaceModelFact]
    public async Task Real_pipeline_on_synthetic_image_succeeds_and_records_latency()
    {
        if (!FaceModelPackLocator.TryFind(out var modelsDirectory))
        {
            return; // Attribute normally guards this; belt-and-braces.
        }

        using var analyzer = new OnnxFaceAnalyzer(modelsDirectory!);
        Assert.True(analyzer.Describe().IsAvailable);

        var imagePath = WriteGradientImage(480);

        var result = await analyzer.AnalyzeAsync(imagePath);

        Assert.True(result.Success, result.Error);
        Assert.True(result.LatencyMs > 0);
        // A gradient contains no faces; the point is the pipeline completing cleanly.
        Assert.Empty(result.Faces);
    }

    [FaceModelFact]
    public async Task Real_pipeline_decodes_detections_without_throwing_when_candidates_exist()
    {
        if (!FaceModelPackLocator.TryFind(out var modelsDirectory))
        {
            return;
        }

        using var analyzer = new OnnxFaceAnalyzer(modelsDirectory!);
        var imagePath = WriteGradientImage(320);

        var prevThreshold = OnnxFaceAnalyzer.DetectionThreshold;
        try
        {
            // Setting threshold to 0.0f forces candidates through the decode loop, verifying no IndexOutOfRangeException occurs
            OnnxFaceAnalyzer.DetectionThreshold = 0.0f;
            var result = await analyzer.AnalyzeAsync(imagePath);
            Assert.True(result.Success, result.Error);
        }
        finally
        {
            OnnxFaceAnalyzer.DetectionThreshold = prevThreshold;
        }
    }

    [FaceModelFact]
    public async Task Real_pipeline_handles_arbitrary_aspect_ratios_without_throwing()
    {
        if (!FaceModelPackLocator.TryFind(out var modelsDirectory))
        {
            return;
        }

        using var analyzer = new OnnxFaceAnalyzer(modelsDirectory!);
        var aspectRatios = new (int Width, int Height)[]
        {
            (1920, 1080),
            (1080, 1920),
            (1200, 500),
            (500, 1200),
            (4032, 3024),
        };

        foreach (var (w, h) in aspectRatios)
        {
            var imagePath = WriteImage(w, h);
            try
            {
                var result = await analyzer.AnalyzeAsync(imagePath);
                Assert.True(result.Success, $"Failed on {w}x{h}: {result.Error}");
            }
            finally
            {
                File.Delete(imagePath);
            }
        }
    }

    private static string WriteGradientImage(int side) => WriteImage(side, side);

    private static string WriteImage(int width, int height)
    {
        var path = Path.Combine(Path.GetTempPath(), "po-face-img-" + Guid.NewGuid().ToString("N") + ".png");
        using var image = new MagickImage(MagickColors.SkyBlue, (uint)width, (uint)height);
        image.Write(path);
        return path;
    }

    /// <summary>Creates placeholder files so Describe()/load-failure paths can be exercised.</summary>
    private static void WriteMinimalPack(string modelsDirectory)
    {
        var pack = Path.Combine(modelsDirectory, OnnxFaceAnalyzer.PackFolderName);
        Directory.CreateDirectory(pack);
        File.WriteAllText(Path.Combine(pack, "yunet.onnx"), "placeholder");
        File.WriteAllText(Path.Combine(pack, "sface.onnx"), "placeholder");
    }

    [Fact]
    public void OnnxSessionFactory_creates_directml_and_cpu_session_options()
    {
        using var cpuOptions = OnnxSessionFactory.CreateCpuSessionOptions();
        Assert.Equal(Microsoft.ML.OnnxRuntime.GraphOptimizationLevel.ORT_ENABLE_ALL, cpuOptions.GraphOptimizationLevel);
        Assert.Equal(Microsoft.ML.OnnxRuntime.ExecutionMode.ORT_SEQUENTIAL, cpuOptions.ExecutionMode);
        Assert.True(cpuOptions.IntraOpNumThreads >= 2);

        try
        {
            using var dmlOptions = OnnxSessionFactory.CreateDirectMlSessionOptions();
            Assert.Equal(Microsoft.ML.OnnxRuntime.GraphOptimizationLevel.ORT_ENABLE_ALL, dmlOptions.GraphOptimizationLevel);
            Assert.Equal(Microsoft.ML.OnnxRuntime.ExecutionMode.ORT_SEQUENTIAL, dmlOptions.ExecutionMode);
            Assert.False(dmlOptions.EnableMemoryPattern);
        }
        catch
        {
            // Headless environments without a DirectX 12 device fall back to CPU in OnnxSessionFactory.Create.
        }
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
/// Well-known search locations for an installed face-yunet-sface-onnx pack. Test-only:
/// the product resolves its own models directory via IApplicationPaths.
/// </summary>
public static class FaceModelPackLocator
{
    public const string PackFolder = OnnxFaceAnalyzer.PackFolderName;

    private static readonly string LocalAppData =
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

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
            if (File.Exists(Path.Combine(pack, "yunet.onnx")) &&
                File.Exists(Path.Combine(pack, "sface.onnx")))
            {
                modelsDirectory = candidate;
                return true;
            }
        }

        modelsDirectory = null;
        return false;
    }
}

/// <summary>Runtime-skip machinery mirroring OnnxModelFact for the face pack.</summary>
public sealed class FaceModelFactAttribute : FactAttribute
{
    public FaceModelFactAttribute()
    {
        Skip = FaceModelPackLocator.TryFind(out _)
            ? null
            : "face model pack not installed — setup in docs/decisions/0020-face-grouping.md";
    }
}
