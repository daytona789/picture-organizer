using CommunityToolkit.Mvvm.Input;
using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using Xunit;
namespace PictureOrganizer.App.Tests;

public sealed class DiagnosticsViewModelTests
{
    private sealed class FakeEmbedder(EmbeddingModelInfo info) : IImageTextEmbedder
    {
        public EmbeddingModelInfo Describe() => info;

        public Task<ImageTextEmbeddingResult> EmbedImageAsync(string imagePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(ImageTextEmbeddingResult.Fail("not used in diagnostics tests"));

        public Task<ImageTextEmbeddingResult> EmbedTextAsync(string text, CancellationToken cancellationToken = default) =>
            Task.FromResult(ImageTextEmbeddingResult.Fail("not used in diagnostics tests"));
    }

    private static IImageTextEmbedder MissingEmbedder() => new FakeEmbedder(
        EmbeddingModelInfo.Missing(@"C:\fake\models\clip-vit-b32-onnx", "model pack folder not found"));

    [Fact]
    public void Populates_core_entries_on_construction()
    {
        var viewModel = new DiagnosticsViewModel(new FakePaths(), MissingEmbedder(), new FakeVisionAssistant(), new FakeFaceAnalyzer(), new FakeOcrExtractor());

        Assert.Contains(viewModel.Entries, entry => entry.Name == "Application" && entry.Value == "Picture Organizer");
        Assert.Contains(viewModel.Entries, entry => entry.Name == "Data directory" && entry.Value == FakePaths.DataDirectoryValue);
        Assert.Contains(viewModel.Entries, entry => entry.Name == "Logs directory" && entry.Value == FakePaths.LogsDirectoryValue);
        Assert.Contains(
            viewModel.Entries,
            entry => entry.Name == "64-bit process" && entry.Value == (Environment.Is64BitProcess ? "Yes" : "No"));
    }

    [Fact]
    public void Refresh_replaces_entries_instead_of_appending()
    {
        var viewModel = new DiagnosticsViewModel(new FakePaths(), MissingEmbedder(), new FakeVisionAssistant(), new FakeFaceAnalyzer(), new FakeOcrExtractor());
        var countAfterConstruction = viewModel.Entries.Count;

        viewModel.RefreshCommand.Execute(null);

        Assert.Equal(countAfterConstruction, viewModel.Entries.Count);
    }

    [Fact]
    public void Version_entry_is_populated()
    {
        var viewModel = new DiagnosticsViewModel(new FakePaths(), MissingEmbedder(), new FakeVisionAssistant(), new FakeFaceAnalyzer(), new FakeOcrExtractor());

        var versionEntry = Assert.Single(viewModel.Entries, entry => entry.Name == "Version");
        Assert.False(string.IsNullOrWhiteSpace(versionEntry.Value));
    }

    [Fact]
    public void Missing_model_pack_reports_reason_and_directory()
    {
        var viewModel = new DiagnosticsViewModel(new FakePaths(), MissingEmbedder(), new FakeVisionAssistant(), new FakeFaceAnalyzer(), new FakeOcrExtractor());

        var directoryEntry = Assert.Single(viewModel.Entries, entry => entry.Name == "Models directory");
        Assert.Equal(FakePaths.ModelsDirectoryValue, directoryEntry.Value);

        var modelEntry = Assert.Single(viewModel.Entries, entry => entry.Name == "AI model");
        Assert.Contains("Not available", modelEntry.Value);
        Assert.Contains("model pack folder not found", modelEntry.Value);
    }

    [Fact]
    public void Installed_model_reports_description_and_dimensions()
    {
        var embedder = new FakeEmbedder(
            new EmbeddingModelInfo(true, @"C:\fake\models\clip-vit-b32-onnx", "CLIP ViT-B/32 (ONNX)", 512, null));
        var viewModel = new DiagnosticsViewModel(new FakePaths(), embedder, new FakeVisionAssistant(), new FakeFaceAnalyzer(), new FakeOcrExtractor());

        var modelEntry = Assert.Single(viewModel.Entries, entry => entry.Name == "AI model");
        Assert.Contains("CLIP ViT-B/32", modelEntry.Value);
        Assert.Contains("512", modelEntry.Value);
    }

    [Fact]
    public void Vision_assistant_absence_shows_guidance()
    {
        var viewModel = new DiagnosticsViewModel(new FakePaths(), MissingEmbedder(), new FakeVisionAssistant(), new FakeFaceAnalyzer(), new FakeOcrExtractor());

        var visionEntry = Assert.Single(viewModel.Entries, entry => entry.Name == "Vision assistant");
        Assert.Contains("Not available", visionEntry.Value);
        Assert.Contains("not detected", visionEntry.Value);
    }

    [Fact]
    public void Vision_assistant_availability_reports_endpoint_and_model()
    {
        var assistant = new FakeVisionAssistant
        {
            InfoToReturn = new VisionServiceInfo(
                true,
                "http://127.0.0.1:1234",
                ["qwen2.5-vl-3b-instruct"],
                "qwen2.5-vl-3b-instruct",
                null),
        };
        var faces = new FakeFaceAnalyzer();
        var viewModel = new DiagnosticsViewModel(new FakePaths(), MissingEmbedder(), assistant, faces, new FakeOcrExtractor());

        var visionEntry = Assert.Single(viewModel.Entries, entry => entry.Name == "Vision assistant");
        Assert.Contains("qwen2.5-vl-3b-instruct", visionEntry.Value);
        Assert.Contains("http://127.0.0.1:1234", visionEntry.Value);
        Assert.Contains("1 model(s) loaded", visionEntry.Value);
    }

    [Fact]
    public void Vision_assistant_without_selection_lists_loaded_models()
    {
        var assistant = new FakeVisionAssistant
        {
            InfoToReturn = new VisionServiceInfo(
                false,
                "http://127.0.0.1:1234",
                ["model-a", "model-b"],
                null,
                "server detected; select a model in vision.json (loaded: model-a, model-b)"),
        };
        var faces = new FakeFaceAnalyzer();
        var viewModel = new DiagnosticsViewModel(new FakePaths(), MissingEmbedder(), assistant, faces, new FakeOcrExtractor());

        var visionEntry = Assert.Single(viewModel.Entries, entry => entry.Name == "Vision assistant");
        Assert.Contains("select a model", visionEntry.Value);
        Assert.Contains("model-a, model-b", visionEntry.Value);
    }

    private sealed class FakePaths : IApplicationPaths
    {
        public const string DataDirectoryValue = @"C:\fake\data";
        public const string LogsDirectoryValue = @"C:\fake\logs";
        public const string ModelsDirectoryValue = @"C:\fake\models";

        public string RootDirectory => @"C:\fake";
        public string DataDirectory => DataDirectoryValue;
        public string CacheDirectory => @"C:\fake\cache";
        public string ThumbnailCacheDirectory => @"C:\fake\cache\thumbnails";
        public string LogsDirectory => LogsDirectoryValue;
        public string ModelsDirectory => ModelsDirectoryValue;
        public string BackupsDirectory => @"C:\fake\backups";
        public string ExportsDirectory => @"C:\fake\exports";
        public string CatalogDatabasePath => DataDirectoryValue + "\\catalog.db";
    }

    [Fact]
    public void Face_pack_status_appears_with_available_detail()
    {
        var faces = new FakeFaceAnalyzer
        {
            InfoToReturn = new FaceModelInfo(true, @"C:\fake\models\face-pack", "YuNet detection · SFace 128-d embeddings", null),
        };
        var viewModel = new DiagnosticsViewModel(new FakePaths(), MissingEmbedder(), new FakeVisionAssistant(), faces, new FakeOcrExtractor());

        var entry = Assert.Single(viewModel.Entries, candidate => candidate.Name == "Face models");
        Assert.Contains("SFace", entry.Value);
    }

    [Fact]
    public void Missing_face_pack_shows_guidance()
    {
        var viewModel = new DiagnosticsViewModel(new FakePaths(), MissingEmbedder(), new FakeVisionAssistant(), new FakeFaceAnalyzer(), new FakeOcrExtractor());

        var entry = Assert.Single(viewModel.Entries, candidate => candidate.Name == "Face models");
        Assert.Contains("Not available", entry.Value);
        Assert.Contains("model pack folder not found", entry.Value);
    }

    [Fact]
    public void Ocr_pack_status_appears_with_available_detail()
    {
        var ocr = new FakeOcrExtractor
        {
            InfoToReturn = new OcrModelInfo(true, @"C:\fake\models\ocr-pack", "PP-OCR detection & recognition (ONNX)", null),
        };
        var viewModel = new DiagnosticsViewModel(new FakePaths(), MissingEmbedder(), new FakeVisionAssistant(), new FakeFaceAnalyzer(), ocr);

        var entry = Assert.Single(viewModel.Entries, candidate => candidate.Name == "OCR model");
        Assert.Contains("PP-OCR", entry.Value);
    }

    [Fact]
    public void Missing_ocr_pack_shows_guidance()
    {
        var viewModel = new DiagnosticsViewModel(new FakePaths(), MissingEmbedder(), new FakeVisionAssistant(), new FakeFaceAnalyzer(), new FakeOcrExtractor());

        var entry = Assert.Single(viewModel.Entries, candidate => candidate.Name == "OCR model");
        Assert.Contains("Not available", entry.Value);
        Assert.Contains("model pack folder not found", entry.Value);
    }
}
