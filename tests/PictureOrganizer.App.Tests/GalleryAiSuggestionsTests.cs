using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Gallery;
using Xunit;

namespace PictureOrganizer.App.Tests;

/// <summary>
/// AI-suggestion flow in the gallery details panel (ADR 0019): describe stores
/// advisory pendings; accept mirrors tags into the approved catalog; reject touches
/// nothing; captions surface only after acceptance.
/// </summary>
public sealed class GalleryAiSuggestionsTests
{
    private readonly FakeGalleryQuery _gallery = new();

    private readonly InMemoryLibraryRepository _libraries = new();

    private sealed record AiHarness(
        GalleryViewModel ViewModel,
        FakeVisionAssistant Assistant,
        FakeVisionSuggestionRepository Suggestions,
        InMemoryTagRepository Tags);

    private async Task<AiHarness> CreateAiViewModelAsync(bool selectFirstTile = true)
    {
        var tags = new InMemoryTagRepository();
        var assistant = new FakeVisionAssistant();
        var suggestions = new FakeVisionSuggestionRepository();
        var vm = new GalleryViewModel(
            _gallery,
            _libraries,
            new InMemoryMediaItemRepository(),
            tags,
            new InMemoryAlbumRepository(),
            new FakeApplicationPaths(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<GalleryViewModel>.Instance,
            uiMarshal: null,
            visionAssistant: assistant,
            visionSuggestions: suggestions);

        await SeedLibraryAsync("AI", 2);
        await vm.LoadLibrariesAsync();

        if (selectFirstTile)
        {
            vm.SelectTileCommand.Execute(vm.Rows[0].Tiles[0]);
            await Task.Yield(); // Details load asynchronously.
        }

        return new AiHarness(vm, assistant, suggestions, tags);
    }

    private async Task<Library> SeedLibraryAsync(string name, int imageCount)
    {
        var library = await _libraries.CreateAsync(MakeLibrary(name));
        var entries = new GalleryEntry[imageCount];
        for (var i = 1; i <= imageCount; i++)
        {
            entries[i - 1] = MakeEntry(i);
        }

        _gallery.Seed(library.Id, entries);
        return library;
    }

    private static Library MakeLibrary(string name) => new(
        Id: 0,
        Name: name,
        RootPath: @"C:\" + name,
        NormalizedRootPath: CatalogPaths.Normalize(@"C:\" + name),
        CreatedAtUtc: DateTimeOffset.UtcNow);

    private static GalleryEntry MakeEntry(long id) => new(
        MediaItemId: id,
        LibraryId: 1,
        FileName: $"img{id}.jpg",
        DisplayPath: $@"C:\anywhere\img{id}.jpg",
        DirectoryPath: @"C:\anywhere",
        Extension: ".jpg",
        DateTakenUtc: new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero),
        WidthPx: 800,
        HeightPx: 600,
        Orientation: 1,
        CameraMake: "TestCam",
        CameraModel: "Model Z",
        GridThumbnailRelativePath: $"00/{id}-v1-Grid.jpg")
    {
        PreviewThumbnailRelativePath = $"0{id}/ {id}-v1-Preview.jpg".Replace("/ ", "/"),
    };
    [Fact]
    public async Task Describe_with_available_model_stores_pendings_and_updates_panel()
    {
        var harness = await CreateAiViewModelAsync();
        harness.Assistant.InfoToReturn = new VisionServiceInfo(
            true, "http://127.0.0.1:1234", ["qwen2.5-vl-3b-instruct"], "qwen2.5-vl-3b-instruct", null);
        harness.Assistant.AnalyzeResult = VisionAnalysisResult.Ok("A beach at sunset", ["sea", "sand", "Sea"], 123.4);

        await harness.ViewModel.DescribeWithAiCommand.ExecuteAsync(null);

        Assert.Equal(1, harness.Assistant.AnalyzeCalls);
        Assert.Equal(1, harness.Suggestions.ReplacePendingCalls);
        Assert.Equal("qwen2.5-vl-3b-instruct", harness.Suggestions.LastModelId);
        // Caption + case-insensitively deduplicated tags.
        Assert.Equal(3, harness.ViewModel.AiSuggestions.Count);
        Assert.All(harness.ViewModel.AiSuggestions, row => Assert.True(row.IsPending));
        Assert.Contains("accept or reject", harness.ViewModel.StatusMessage);
    }

    [Fact]
    public async Task Stale_ai_load_cannot_overwrite_a_newer_selection()
    {
        var harness = await CreateAiViewModelAsync(selectFirstTile: false);
        await harness.Suggestions.ReplacePendingAsync(1, "caption-one", [], "test-model");
        await harness.Suggestions.ReplacePendingAsync(2, "caption-two", [], "test-model");

        var gate = harness.Suggestions.HoldNextGet();

        var first = harness.ViewModel.Rows[0].Tiles[0];
        var second = harness.ViewModel.Rows[0].Tiles[1];
        Assert.NotEqual(first.MediaItemId, second.MediaItemId);

        // Selecting the first picture starts a load that will not finish yet.
        harness.ViewModel.SelectTileCommand.Execute(first);
        await gate.WaitStartedAsync();

        // The user moves on; the second picture loads immediately.
        harness.ViewModel.SelectTileCommand.Execute(second);
        await Task.Yield();
        Assert.Contains(harness.ViewModel.AiSuggestions, row => row.Content == "caption-two");

        // The abandoned first load now completes: it must not replace the newer panel.
        gate.Release();
        await Task.Yield();

        Assert.Contains(harness.ViewModel.AiSuggestions, row => row.Content == "caption-two");
        Assert.DoesNotContain(harness.ViewModel.AiSuggestions, row => row.Content == "caption-one");
    }

    [Fact]
    public async Task Describe_without_selected_model_gives_setup_guidance_and_makes_no_calls()
    {
        var harness = await CreateAiViewModelAsync();
        harness.Assistant.InfoToReturn = new VisionServiceInfo(
            true, "http://127.0.0.1:1234", ["qwen2.5-vl-3b-instruct"], null, null);

        await harness.ViewModel.DescribeWithAiCommand.ExecuteAsync(null);

        Assert.Equal(0, harness.Assistant.AnalyzeCalls);
        Assert.Equal(0, harness.Suggestions.ReplacePendingCalls);
        Assert.Contains("model", harness.ViewModel.StatusMessage);
        Assert.Empty(harness.ViewModel.AiSuggestions);
    }

    [Fact]
    public async Task Server_models_appear_in_the_picker_and_apply_selects_then_describes()
    {
        var harness = await CreateAiViewModelAsync();
        harness.Assistant.InfoToReturn = new VisionServiceInfo(
            true, "http://127.0.0.1:1234", ["qwen2.5-vl-3b-instruct", "google/gemma-4-12b-qat"], null, null);

        await harness.ViewModel.DescribeWithAiCommand.ExecuteAsync(null);

        // Picker is populated from the server; nothing analyzed yet.
        Assert.Equal(
            ["qwen2.5-vl-3b-instruct", "google/gemma-4-12b-qat"],
            harness.ViewModel.AvailableAiModels.ToList());
        Assert.Equal(0, harness.Assistant.AnalyzeCalls);
        Assert.Contains("Pick one of your loaded models", harness.ViewModel.AiGuidance);

        harness.Assistant.AnalyzeResult = VisionAnalysisResult.Ok("A beach", ["sea"], 42.0);
        harness.ViewModel.SelectedAiModel = "qwen2.5-vl-3b-instruct";
        // After a real SelectModel the next Describe() reports the chosen model.
        harness.Assistant.InfoToReturn = new VisionServiceInfo(
            true, "http://127.0.0.1:1234", harness.ViewModel.AvailableAiModels.ToList(), "qwen2.5-vl-3b-instruct", null);

        await harness.ViewModel.ApplyAiModelCommand.ExecuteAsync(null);

        Assert.Equal("qwen2.5-vl-3b-instruct", harness.Assistant.LastSelectedModel);
        Assert.Null(harness.ViewModel.AiGuidance);
        Assert.Equal(1, harness.Assistant.AnalyzeCalls); // The describe continued automatically.
        Assert.Equal(1, harness.Suggestions.ReplacePendingCalls);
        Assert.Equal(2, harness.ViewModel.AiSuggestions.Count); // Caption + tag.
    }

    [Fact]
    public async Task Describe_when_server_absent_reports_not_detected()
    {
        var harness = await CreateAiViewModelAsync();
        harness.Assistant.InfoToReturn =
            VisionServiceInfo.Missing("http://127.0.0.1:1234", "LM Studio was not detected");

        await harness.ViewModel.DescribeWithAiCommand.ExecuteAsync(null);

        Assert.Equal(0, harness.Assistant.AnalyzeCalls);
        Assert.Contains("not detected", harness.ViewModel.StatusMessage);
    }

    [Fact]
    public async Task Accepting_a_tag_suggestion_creates_the_real_tag_and_marks_accepted()
    {
        var harness = await CreateAiViewModelAsync();
        var mediaItemId = harness.ViewModel.SelectedTile!.MediaItemId;
        await harness.Suggestions.ReplacePendingAsync(mediaItemId, null, ["sunset"], "test-model");
        await harness.ViewModel.LoadAiStateForTestsAsync(mediaItemId);
        var row = harness.ViewModel.AiSuggestions.Single();

        await harness.ViewModel.AcceptSuggestionCommand.ExecuteAsync(row);

        Assert.Equal(VisionSuggestionStatus.Accepted, row.Source.Status);
        Assert.NotNull(row.Source.DecidedAtUtc);
        var assigned = await harness.Tags.GetForMediaItemAsync(mediaItemId);
        Assert.Equal(["sunset"], assigned.Select(tag => tag.Name));
        Assert.Contains("'sunset' added", harness.ViewModel.StatusMessage);
    }

    [Fact]
    public async Task Rejecting_a_tag_suggestion_touches_nothing_in_the_catalog()
    {
        var harness = await CreateAiViewModelAsync();
        var mediaItemId = harness.ViewModel.SelectedTile!.MediaItemId;
        await harness.Suggestions.ReplacePendingAsync(mediaItemId, "caption kept pending", ["mountain"], "test-model");
        await harness.ViewModel.LoadAiStateForTestsAsync(mediaItemId);
        var row = harness.ViewModel.AiSuggestions.First(candidate => candidate.Kind == VisionSuggestionKind.Tag);

        await harness.ViewModel.RejectSuggestionCommand.ExecuteAsync(row);

        Assert.Equal(VisionSuggestionStatus.Rejected, row.Source.Status);
        Assert.Empty(await harness.Tags.GetAllAsync());
        // The caption stays untouched and pending.
        Assert.Contains(harness.ViewModel.AiSuggestions,
            candidate => candidate.Kind == VisionSuggestionKind.Caption && candidate.IsPending);
    }

    [Fact]
    public async Task Accepting_a_caption_surfaces_it_as_AiCaption()
    {
        var harness = await CreateAiViewModelAsync();
        var mediaItemId = harness.ViewModel.SelectedTile!.MediaItemId;
        await harness.Suggestions.ReplacePendingAsync(mediaItemId, "A calm lake", ["lake"], "test-model");
        await harness.ViewModel.LoadAiStateForTestsAsync(mediaItemId);
        var captionRow = harness.ViewModel.AiSuggestions.First(candidate => candidate.Kind == VisionSuggestionKind.Caption);

        Assert.Null(harness.ViewModel.AiCaption); // Nothing accepted yet.

        await harness.ViewModel.AcceptSuggestionCommand.ExecuteAsync(captionRow);

        Assert.Equal("A calm lake", harness.ViewModel.AiCaption);
        Assert.Empty(await harness.Tags.GetAllAsync()); // Captions never create tags.
    }

    [Fact]
    public async Task Accepting_all_suggestions_accepts_every_pending_row_and_mirrors_tags()
    {
        var harness = await CreateAiViewModelAsync();
        var mediaItemId = harness.ViewModel.SelectedTile!.MediaItemId;
        await harness.Suggestions.ReplacePendingAsync(mediaItemId, "A calm lake", ["lake", "water"], "test-model");
        await harness.ViewModel.LoadAiStateForTestsAsync(mediaItemId);

        Assert.True(harness.ViewModel.HasPendingAiSuggestions);
        Assert.True(harness.ViewModel.AcceptAllSuggestionsCommand.CanExecute(null));

        await harness.ViewModel.AcceptAllSuggestionsCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.HasPendingAiSuggestions);
        Assert.Equal("A calm lake", harness.ViewModel.AiCaption);
        var tags = await harness.Tags.GetAllAsync();
        Assert.Equal(2, tags.Count);
        Assert.Contains(tags, t => t.Name == "lake");
        Assert.Contains(tags, t => t.Name == "water");
    }

    [Fact]
    public async Task Rejecting_all_suggestions_rejects_every_pending_row()
    {
        var harness = await CreateAiViewModelAsync();
        var mediaItemId = harness.ViewModel.SelectedTile!.MediaItemId;
        await harness.Suggestions.ReplacePendingAsync(mediaItemId, "A calm lake", ["lake", "water"], "test-model");
        await harness.ViewModel.LoadAiStateForTestsAsync(mediaItemId);

        Assert.True(harness.ViewModel.HasPendingAiSuggestions);
        Assert.True(harness.ViewModel.RejectAllSuggestionsCommand.CanExecute(null));

        await harness.ViewModel.RejectAllSuggestionsCommand.ExecuteAsync(null);

        Assert.False(harness.ViewModel.HasPendingAiSuggestions);
        Assert.Null(harness.ViewModel.AiCaption);
        Assert.Empty(await harness.Tags.GetAllAsync());
        Assert.All(harness.ViewModel.AiSuggestions, s => Assert.Equal(VisionSuggestionStatus.Rejected, s.Source.Status));
    }
}
