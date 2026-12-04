using System.IO;
using PictureOrganizer.Infrastructure.Vision;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Vision;

public sealed class LmStudioVisionOptionsTests
{
    [Fact]
    public void Missing_file_falls_back_to_defaults()
    {
        var options = LmStudioVisionOptions.Load(@"C:\nonexistent\" + Guid.NewGuid().ToString("N"));

        // Defaults, still bound to the data directory so a runtime model choice can
        // create the file.
        Assert.Equal(LmStudioVisionOptions.Defaults with { DataDirectory = options.DataDirectory }, options);
        Assert.Null(options.ModelId);
        Assert.Equal("http://127.0.0.1:1234", options.EndpointBase);
    }

    [Fact]
    public void Broken_file_falls_back_to_defaults()
    {
        var directory = CreateTempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "vision.json"), "{ not json ]");

            var options = LmStudioVisionOptions.Load(directory);

            // Defaults, but still bound to the data directory so a runtime model
            // choice can repair the broken file.
            Assert.Equal(LmStudioVisionOptions.Defaults with { DataDirectory = directory }, options);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Values_round_trip_with_trimming()
    {
        var directory = CreateTempDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "vision.json"),
                """{ "endpoint": "http://127.0.0.1:9999", "modelId": " my-model ", "requestTimeoutSeconds": 30 }""");

            var options = LmStudioVisionOptions.Load(directory);

            Assert.Equal("http://127.0.0.1:9999", options.EndpointBase);
            Assert.Equal("my-model", options.ModelId);
            Assert.Equal(30, options.RequestTimeoutSeconds);
            Assert.Equal(LmStudioVisionOptions.DefaultDetectionTimeoutSeconds, options.DetectionTimeoutSeconds);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Save_persists_all_fields_and_Load_reads_them_back()
    {
        var directory = CreateTempDirectory();
        try
        {
            var options = new LmStudioVisionOptions(
                "http://127.0.0.1:9999", "picked-model", 5, 45, directory);

            LmStudioVisionOptions.Save(directory, options);
            var reloaded = LmStudioVisionOptions.Load(directory);

            Assert.Equal(options.EndpointBase, reloaded.EndpointBase);
            Assert.Equal("picked-model", reloaded.ModelId);
            Assert.Equal(5, reloaded.DetectionTimeoutSeconds);
            Assert.Equal(45, reloaded.RequestTimeoutSeconds);
            Assert.Equal(directory, reloaded.DataDirectory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SelectModel_updates_options_and_persists_to_vision_json()
    {
        var directory = CreateTempDirectory();
        try
        {
            var client = new LmStudioVisionClient(LmStudioVisionOptions.Load(directory));

            client.SelectModel(" qwen2.5-vl-3b-instruct ");

            Assert.Equal("qwen2.5-vl-3b-instruct", client.CurrentOptionsForTests.ModelId);
            Assert.Equal("qwen2.5-vl-3b-instruct", LmStudioVisionOptions.Load(directory).ModelId);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-vision-opts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
