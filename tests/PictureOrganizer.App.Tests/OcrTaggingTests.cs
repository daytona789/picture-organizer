using System.IO;
using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Gallery;
using Xunit;

namespace PictureOrganizer.App.Tests;

public sealed class OcrTaggingTests
{
    private readonly InMemoryLibraryRepository _libraries = new();
    private readonly InMemoryMediaItemRepository _mediaItems = new();
    private readonly InMemoryTagRepository _tags = new();
    private readonly InMemoryAlbumRepository _albums = new();
    private readonly InMemoryOcrRepository _ocrRepository = new();
    private readonly FakeOcrExtractor _ocrExtractor = new();
    private readonly FakeGalleryQuery _gallery = new();
    private readonly FakeApplicationPaths _paths = new();

    private static GalleryEntry EntryFor(long id, string? path = null) => new(
        MediaItemId: id,
        LibraryId: 1,
        FileName: $"img{id}.jpg",
        DisplayPath: path ?? $@"C:\anywhere\img{id}.jpg",
        DirectoryPath: @"C:\anywhere",
        Extension: ".jpg",
        DateTakenUtc: null,
        WidthPx: null,
        HeightPx: null,
        Orientation: 1,
        CameraMake: null,
        CameraModel: null,
        GridThumbnailRelativePath: null);

    private GalleryViewModel CreateGalleryViewModel() => new(
        _gallery,
        _libraries,
        _mediaItems,
        _tags,
        _albums,
        _paths,
        Microsoft.Extensions.Logging.Abstractions.NullLogger<GalleryViewModel>.Instance,
        uiMarshal: null,
        visionAssistant: null,
        visionSuggestions: null,
        personRepository: null,
        faceAnalyzer: null,
        ocrRepository: _ocrRepository,
        ocrExtractor: _ocrExtractor);

    [Fact]
    public async Task Selecting_picture_loads_persisted_ocr_text()
    {
        await _ocrRepository.StoreAsync(1, "STOP SIGN", 1, 2, 1024, DateTimeOffset.UtcNow);

        var vm = CreateGalleryViewModel();
        _gallery.Seed(1, EntryFor(1));

        vm.SelectTileCommand.Execute(new GalleryTileViewModel(EntryFor(1), _paths.ThumbnailCacheDirectory));
        await vm.LoadOcrForTestsAsync(1);

        Assert.Equal("STOP SIGN", vm.ExtractedOcrText);
        Assert.Null(vm.OcrGuidance);
    }

    [Fact]
    public async Task Selecting_picture_without_ocr_leaves_text_empty()
    {
        var vm = CreateGalleryViewModel();
        _gallery.Seed(1, EntryFor(1));

        vm.SelectTileCommand.Execute(new GalleryTileViewModel(EntryFor(1), _paths.ThumbnailCacheDirectory));
        await vm.LoadOcrForTestsAsync(1);

        Assert.Null(vm.ExtractedOcrText);
    }

    [Fact]
    public async Task ExtractOcr_when_model_missing_sets_guidance()
    {
        _ocrExtractor.InfoToReturn = OcrModelInfo.Missing(@"C:\fake\models\ocr-ppocr-onnx", "model pack folder not found");

        var vm = CreateGalleryViewModel();
        _gallery.Seed(1, EntryFor(1));
        vm.SelectTileCommand.Execute(new GalleryTileViewModel(EntryFor(1), _paths.ThumbnailCacheDirectory));

        await vm.ExtractOcrCommand.ExecuteAsync(null);

        Assert.NotNull(vm.OcrGuidance);
        Assert.Contains("OCR model pack not found", vm.OcrGuidance);
        Assert.Contains("OCR models not found", vm.StatusMessage);
    }

    [Fact]
    public async Task ExtractOcr_when_successful_stores_record_and_updates_view_model()
    {
        _ocrExtractor.InfoToReturn = new OcrModelInfo(true, @"C:\fake\models\ocr-ppocr-onnx", "PP-OCRv4 (CPU)", null);
        var line = new OcrLine("CAUTION HIGH VOLTAGE", 0.98f, [
            new OcrWord("CAUTION", 0.98f, new OcrBox(0, 0, 50, 20)),
            new OcrWord("HIGH", 0.99f, new OcrBox(55, 0, 40, 20)),
            new OcrWord("VOLTAGE", 0.97f, new OcrBox(100, 0, 60, 20)),
        ], new OcrBox(0, 0, 160, 20));
        _ocrExtractor.ResultToReturn = OcrResult.Ok([line], 150);

        var tempFile = Path.GetTempFileName();
        try
        {
            var entry = EntryFor(42, tempFile);
            var vm = CreateGalleryViewModel();
            _gallery.Seed(1, entry);
            vm.SelectTileCommand.Execute(new GalleryTileViewModel(entry, _paths.ThumbnailCacheDirectory));

            await vm.ExtractOcrCommand.ExecuteAsync(null);

            Assert.Equal("CAUTION HIGH VOLTAGE", vm.ExtractedOcrText);
            Assert.Contains("Extracted 1 line(s)", vm.StatusMessage);

            var stored = await _ocrRepository.FindByMediaItemIdAsync(42);
            Assert.NotNull(stored);
            Assert.Equal("CAUTION HIGH VOLTAGE", stored.FullText);
            Assert.Equal(1, stored.LineCount);
            Assert.Equal(3, stored.WordCount);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task Closing_details_clears_ocr_state()
    {
        await _ocrRepository.StoreAsync(1, "STORED TEXT", 1, 2, 1024, DateTimeOffset.UtcNow);

        var vm = CreateGalleryViewModel();
        _gallery.Seed(1, EntryFor(1));
        vm.SelectTileCommand.Execute(new GalleryTileViewModel(EntryFor(1), _paths.ThumbnailCacheDirectory));
        await vm.LoadOcrForTestsAsync(1);

        Assert.Equal("STORED TEXT", vm.ExtractedOcrText);

        vm.CloseDetailsCommand.Execute(null);

        Assert.Null(vm.ExtractedOcrText);
        Assert.Null(vm.OcrGuidance);
    }
}
