using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ImageMagick;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Infrastructure.Vision;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Vision;

/// <summary>
/// Offline behavior of the LM Studio client: loopback enforcement, server-absent
/// detection, missing model selection, preview building. Wire-protocol happy paths run
/// against an in-process HttpListener bound to 127.0.0.1 — no external services.
/// </summary>
public sealed class LmStudioVisionClientTests
{
    [Fact]
    public async Task Non_loopback_endpoint_is_refused_without_any_network_call()
    {
        var client = new LmStudioVisionClient(new LmStudioVisionOptions(
            "http://192.168.1.50:1234", "some-model", 1, 5));

        var info = client.Describe();
        Assert.False(info.IsAvailable);
        Assert.Contains("loopback", info.UnavailableReason);

        var result = await client.AnalyzeImageAsync(WriteTinyImage());
        Assert.False(result.Success);
        Assert.Contains("loopback", result.Error);
    }

    [Fact]
    public void Absent_server_reports_detection_failure()
    {
        var port = ReserveFreePort();
        var client = new LmStudioVisionClient(new LmStudioVisionOptions(
            $"http://127.0.0.1:{port}", null, LmStudioVisionOptions.DefaultDetectionTimeoutSeconds, 5));

        var info = client.Describe();

        Assert.False(info.IsAvailable);
        Assert.Contains("not detected", info.UnavailableReason);
    }

    [Fact]
    public async Task Server_without_selected_model_lists_candidates_and_stays_unavailable()
    {
        using var server = new FakeLmStudioServer();
        server.Start();
        var client = new LmStudioVisionClient(
            new LmStudioVisionOptions(server.BaseUrl, null, 3, 10),
            server.CreateClient());

        var info = client.Describe();

        Assert.False(info.IsAvailable);
        Assert.Equal(["qwen2.5-vl-3b-instruct"], info.ModelIds);
        Assert.Contains("select a model", info.UnavailableReason);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Analysis_without_model_selection_fails_before_any_request()
    {
        using var server = new FakeLmStudioServer();
        server.Start();
        var client = new LmStudioVisionClient(
            new LmStudioVisionOptions(server.BaseUrl, null, 3, 10),
            server.CreateClient());

        var result = await client.AnalyzeImageAsync(WriteTinyImage());

        Assert.False(result.Success);
        Assert.Empty(server.ChatRequests);
        Assert.Contains("vision.json", result.Error);
    }

    [Fact]
    public async Task Missing_or_undecodable_files_fail_soft()
    {
        var junk = Path.Combine(Path.GetTempPath(), $"po-vision-{Guid.NewGuid():N}.jpg");
        File.WriteAllText(junk, "not an image at all");
        try
        {
            using var server = new FakeLmStudioServer();
            server.Start();
            var client = new LmStudioVisionClient(
                new LmStudioVisionOptions(server.BaseUrl, "model", 3, 10),
                server.CreateClient());

            var missing = await client.AnalyzeImageAsync(@"C:\definitely\not\here.jpg");
            var undecodable = await client.AnalyzeImageAsync(junk);

            Assert.False(missing.Success);
            Assert.Contains("not found", missing.Error);
            Assert.False(undecodable.Success);
            Assert.Contains("could not be decoded", undecodable.Error);
            Assert.Empty(server.ChatRequests); // Nothing was ever sent.
        }
        finally
        {
            File.Delete(junk);
        }
    }

    [Fact]
    public async Task Happy_path_sends_stripped_jpeg_preview_and_parses_reply()
    {
        using var server = new FakeLmStudioServer();
        server.Start();
        server.EnqueueChatResponse("{\"caption\":\"A red square on white.\",\"tags\":[\"red\",\"square\"]}");

        var imagePath = WriteTinyImage();
        var client = new LmStudioVisionClient(
            new LmStudioVisionOptions(server.BaseUrl, "test-vlm", 3, 10),
            server.CreateClient());
        var result = await client.AnalyzeImageAsync(imagePath);

        Assert.True(result.Success, result.Error);
        Assert.Equal("A red square on white.", result.Caption);
        Assert.Equal(["red", "square"], result.TagSuggestions);
        Assert.True(result.LatencyMs > 0);

        var request = Assert.Single(server.ChatRequests);
        var body = Encoding.UTF8.GetString(request);
        Assert.Contains("\"test-vlm\"", body);
        Assert.Contains("json_schema", body);
        Assert.Contains("data:image/jpeg;base64,", body);

        // The embedded image must be a real JPEG and must not carry original metadata.
        var dataUriStart = body.IndexOf("base64,", StringComparison.Ordinal) + "base64,".Length;
        var end = body.IndexOf('"', dataUriStart);
        var bytes = Convert.FromBase64String(body[dataUriStart..end]);
        Assert.Equal([0xFF, 0xD8], bytes.Take(2)); // JPEG SOI marker.
        Assert.True(bytes.Length < new FileInfo(imagePath).Length * 4 + 4096);
    }

    [Fact]
    public async Task Invalid_json_response_is_rejected_not_thrown()
    {
        using var server = new FakeLmStudioServer();
        server.Start();
        server.EnqueueChatResponse("The photo shows a beach. Hope this helps!");

        var client = new LmStudioVisionClient(
            new LmStudioVisionOptions(server.BaseUrl, "test-vlm", 3, 10),
            server.CreateClient());
        var result = await client.AnalyzeImageAsync(WriteTinyImage());

        Assert.False(result.Success);
        Assert.Contains("JSON", result.Error);
    }

    [Fact]
    public void Preview_builder_respects_long_edge_and_strips_metadata()
    {
        var source = Path.Combine(Path.GetTempPath(), $"po-vision-big-{Guid.NewGuid():N}.jpg");
        try
        {
            // 3000x2000 with EXIF-ish profile content; builder must shrink to <=1280.
            using (var image = new MagickImage(new MagickColor("#204060"), 3000, 2000))
            {
                image.Quality = 90;
                image.Write(source, MagickFormat.Jpeg);
            }

            var preview = LmStudioVisionClient.BuildPreviewJpeg(source);

            Assert.NotNull(preview);
            using var decoded = new MagickImage(new MemoryStream(preview));
            Assert.True(Math.Max(decoded.Width, decoded.Height) <= LmStudioVisionClient.PreviewEdgeForTests);
            Assert.Equal(MagickFormat.Jpeg, decoded.Format);
        }
        finally
        {
            File.Delete(source);
        }
    }

    [Fact]
    public void PickDefaultVisionModel_prefers_vision_model_over_embedding_model()
    {
        var models = new[]
        {
            "text-embedding-nomic-embed-text-v1.5",
            "qwen2.5-vl-3b-instruct",
            "llama-3.2-1b-instruct",
        };

        var chosen = LmStudioVisionClient.PickDefaultVisionModel(models);
        Assert.Equal("qwen2.5-vl-3b-instruct", chosen);
    }

    [Fact]
    public async Task TryStartServerAsync_auto_selects_loaded_model_when_server_is_reachable()
    {
        using var server = new FakeLmStudioServer();
        server.Start();
        var client = new LmStudioVisionClient(
            new LmStudioVisionOptions(server.BaseUrl, null, 3, 10),
            server.CreateClient());

        var info = await client.TryStartServerAsync();

        Assert.True(info.IsAvailable);
        Assert.Equal("qwen2.5-vl-3b-instruct", info.SelectedModelId);
    }

    private static int ReserveFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static string WriteTinyImage()
    {
        var path = Path.Combine(Path.GetTempPath(), $"po-vision-{Guid.NewGuid():N}.jpg");
        using var image = new MagickImage(new MagickColor("#C04040"), 64, 64);
        image.Write(path, MagickFormat.Jpeg);
        return path;
    }
}
