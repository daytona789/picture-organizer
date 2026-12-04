using System.IO;
using System.Net.Http;
using PictureOrganizer.Core.Environment;
using PictureOrganizer.Infrastructure.FileSystem;
using PictureOrganizer.Infrastructure.Vision;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Vision;

/// <summary>
/// Runs only when a real LM Studio server answers on the configured loopback endpoint;
/// otherwise skipped at discovery — same runtime-skip pattern as OnnxModelFact.
/// Reads vision.json exactly like the app does (same profile-aware data directory).
/// </summary>
public sealed class LmStudioVisionIntegrationTests
{
    [LocalVlmFact]
    public void Describe_reports_server_and_models()
    {
        var client = CreateClient();
        var info = client.Describe();

        if (info.IsAvailable)
        {
            Assert.NotEmpty(info.ModelIds);
            Assert.NotNull(info.SelectedModelId);
            return;
        }

        // Server reachable but vision.json not configured yet is a valid spike state.
        Assert.Contains("select a model", info.UnavailableReason);
    }

    [LocalVlmFact]
    public async Task Analyze_returns_strict_json_facts_for_synthetic_image()
    {
        var client = CreateClient();
        if (client.Describe().SelectedModelId is null)
        {
            return; // Manual prerequisite: configure "modelId" in vision.json (docs/local-ai.md).
        }

        var imagePath = Path.Combine(Path.GetTempPath(), $"po-vlm-live-{Guid.NewGuid():N}.png");
        try
        {
            WriteGradientImage(imagePath);

            var result = await client.AnalyzeImageAsync(imagePath);

            Assert.True(result.Success, result.Error);
            Assert.False(string.IsNullOrWhiteSpace(result.Caption));
            Assert.True(result.TagSuggestions.Count <= VisionResponseParser.MaxTags);
            Assert.True(result.LatencyMs > 0);
        }
        finally
        {
            File.Delete(imagePath);
        }
    }

    private static LmStudioVisionClient CreateClient()
    {
#if DEBUG
        const bool isDevelopmentBuild = true;
#else
        const bool isDevelopmentBuild = false;
#endif
        var paths = new ApplicationPaths(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            isDevelopmentBuild);
        return new LmStudioVisionClient(LmStudioVisionOptions.Load(paths.DataDirectory));
    }

    private static void WriteGradientImage(string path)
    {
        using var image = new ImageMagick.MagickImage(new ImageMagick.MagickColor("#306090"), 320, 240);
        image.Write(path, ImageMagick.MagickFormat.Png);
    }
}
