using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using PictureOrganizer.App.Services;
using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;
using Xunit;

namespace PictureOrganizer.App.Tests;

public sealed class LibraryViewModelTests : IDisposable
{
    private readonly string _tempRoot;

    public LibraryViewModelTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "po-vm-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task LoadLibraries_populates_the_list_with_counts()
    {
        var fakes = new Fakes(_tempRoot);
        await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        await fakes.Media.AddAsync(MakeItem(fakes, "photos/a.jpg"));

        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();

        var entry = Assert.Single(viewModel.Libraries);
        Assert.Equal("Photos", entry.Name);
        Assert.Equal(1, entry.FileCount);
        Assert.Same(entry, viewModel.SelectedLibrary);
    }

    [Fact]
    public async Task AddLibrary_picks_an_existing_folder_creates_and_selects_it()
    {
        var fakes = new Fakes(_tempRoot);
        var viewModel = NewViewModel(fakes);
        fakes.Picker.NextResult = fakes.Folder("newpics"); // Real folder, like the OS picker returns.

        await viewModel.AddLibraryCommand.ExecuteAsync(null);

        var created = await fakes.Library.FindByNormalizedRootPathAsync(fakes.Folder("newpics"));
        Assert.NotNull(created);
        Assert.Equal("newpics", created.Name);
        Assert.Contains("Added library", viewModel.StatusMessage);
        Assert.Equal("newpics", viewModel.SelectedLibrary?.Name);
    }

    [Fact]
    public async Task AddLibrary_rejects_folders_that_do_not_exist()
    {
        var fakes = new Fakes(_tempRoot);
        var viewModel = NewViewModel(fakes);
        fakes.Picker.NextResult = Path.Combine(_tempRoot, "vanished");

        await viewModel.AddLibraryCommand.ExecuteAsync(null);

        Assert.Contains("no longer exists", viewModel.StatusMessage);
        Assert.Empty(viewModel.Libraries);
    }

    [Fact]
    public async Task AddLibrary_with_an_already_cataloged_folder_shows_a_message_instead_of_failing()
    {
        var fakes = new Fakes(_tempRoot);
        var existingFolder = fakes.Folder("photos");
        await fakes.Library.CreateAsync(MakeLibrary("Existing", existingFolder));
        var viewModel = NewViewModel(fakes);
        fakes.Picker.NextResult = existingFolder.ToUpperInvariant();

        await viewModel.AddLibraryCommand.ExecuteAsync(null);

        Assert.Contains("already in your catalog", viewModel.StatusMessage);
        Assert.Single(await fakes.Library.GetAllAsync());
    }

    [Fact]
    public async Task Cancelled_picker_changes_nothing()
    {
        var fakes = new Fakes(_tempRoot);
        var viewModel = NewViewModel(fakes);
        fakes.Picker.NextResult = null;

        await viewModel.AddLibraryCommand.ExecuteAsync(null);

        Assert.Empty(viewModel.Libraries);
        Assert.Null(viewModel.SelectedLibrary);
    }

    [Fact]
    public async Task ScanSelected_enqueues_a_persistent_job_for_that_library()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();
        viewModel.SelectedLibrary = viewModel.Libraries.Single(entry => entry.Library.Id == library.Id);

        await viewModel.ScanSelectedCommand.ExecuteAsync(null);

        Assert.Equal([library.Id], fakes.ScanJobs.EnqueuedLibraryIds);
        Assert.Contains($"Scan queued for '{library.Name}'", viewModel.StatusMessage);
    }

    [Fact]
    public async Task ScanSelected_without_a_selection_is_disabled()
    {
        var viewModel = NewViewModel(new Fakes(_tempRoot));

        Assert.False(viewModel.ScanSelectedCommand.CanExecute(null));
    }

    [Fact]
    public async Task RemoveLibrary_removes_from_catalog_and_refreshes_the_list()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();
        viewModel.SelectedLibrary = viewModel.Libraries.Single(entry => entry.Library.Id == library.Id);

        await viewModel.RemoveLibraryCommand.ExecuteAsync(null);

        Assert.Empty(viewModel.Libraries);
        Assert.Null(await fakes.Library.FindByIdAsync(library.Id));
        Assert.Contains("untouched", viewModel.StatusMessage); // Confirm message about files on disk.
    }

    [Fact]
    public async Task RemoveLibrary_without_a_selection_is_disabled()
    {
        var viewModel = NewViewModel(new Fakes(_tempRoot));

        Assert.False(viewModel.RemoveLibraryCommand.CanExecute(null));
    }

    [Fact]
    public async Task RemoveLibrary_leaves_other_libraries_intact()
    {
        var fakes = new Fakes(_tempRoot);
        var toRemove = await fakes.Library.CreateAsync(MakeLibrary("Remove Me", fakes.Folder("photos")));
        var toKeep = await fakes.Library.CreateAsync(MakeLibrary("Keep Me", fakes.Folder("newpics")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();
        viewModel.SelectedLibrary = viewModel.Libraries.Single(entry => entry.Library.Id == toRemove.Id);

        await viewModel.RemoveLibraryCommand.ExecuteAsync(null);

        Assert.Single(viewModel.Libraries);
        Assert.Equal("Keep Me", viewModel.Libraries[0].Name);
        Assert.Null(await fakes.Library.FindByIdAsync(toRemove.Id));
        Assert.NotNull(await fakes.Library.FindByIdAsync(toKeep.Id));
    }

    [Fact]
    public async Task Enqueue_failure_is_surfaced_as_a_status_message()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();
        viewModel.SelectedLibrary = viewModel.Libraries.Single(entry => entry.Library.Id == library.Id);
        fakes.ScanJobs.FailEnqueue = true;

        await viewModel.ScanSelectedCommand.ExecuteAsync(null);

        Assert.Contains("Queueing the scan failed", viewModel.StatusMessage);
    }

    [Fact]
    public async Task ScanSelected_when_folder_missing_on_disk_reports_status_and_does_not_enqueue()
    {
        var fakes = new Fakes(_tempRoot);
        var missingFolder = Path.Combine(_tempRoot, "vanished_folder");
        var library = await fakes.Library.CreateAsync(MakeLibrary("Missing", missingFolder));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();
        viewModel.SelectedLibrary = viewModel.Libraries.Single(entry => entry.Library.Id == library.Id);

        await viewModel.ScanSelectedCommand.ExecuteAsync(null);

        Assert.Empty(fakes.ScanJobs.EnqueuedLibraryIds);
        Assert.Contains("folder not found on disk", viewModel.StatusMessage);
    }

    [Fact]
    public async Task RelocateLibrary_updates_path_and_reloads()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();
        viewModel.SelectedLibrary = viewModel.Libraries.Single(entry => entry.Library.Id == library.Id);

        fakes.Picker.NextResult = fakes.Folder("newpics");
        await viewModel.RelocateLibraryCommand.ExecuteAsync(null);

        Assert.Contains("Updated location", viewModel.StatusMessage);
        var reloaded = await fakes.Library.FindByIdAsync(library.Id);
        Assert.NotNull(reloaded);
        Assert.Equal(fakes.Folder("newpics"), reloaded.RootPath);
    }

    [Fact]
    public async Task RelocateLibrary_rejects_missing_target_folder()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();
        viewModel.SelectedLibrary = viewModel.Libraries.Single(entry => entry.Library.Id == library.Id);

        fakes.Picker.NextResult = Path.Combine(_tempRoot, "does_not_exist");
        await viewModel.RelocateLibraryCommand.ExecuteAsync(null);

        Assert.Contains("no longer exists", viewModel.StatusMessage);
        var reloaded = await fakes.Library.FindByIdAsync(library.Id);
        Assert.NotNull(reloaded);
        Assert.Equal(fakes.Folder("photos"), reloaded.RootPath);
    }

    [Fact]
    public async Task Terminal_job_events_refresh_counts_and_report_the_outcome()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();
        await fakes.Media.AddAsync(MakeItem(fakes, "photos/late.jpg")); // Indexed "while scanning".

        fakes.ScanJobs.RaiseJobUpdated(
            FakeScanJobService.MakeJob(library.Id, BackgroundJobStatus.Completed, id: 99));

        Assert.Equal(1, viewModel.Libraries.Single().FileCount);
        Assert.Contains($"Scan of '{library.Name}' finished.", viewModel.StatusMessage);

        fakes.ScanJobs.RaiseJobUpdated(FakeScanJobService.MakeJob(
            library.Id, BackgroundJobStatus.Cancelled, id: 100));
        Assert.Contains("was cancelled", viewModel.StatusMessage);

        fakes.ScanJobs.RaiseJobUpdated(FakeScanJobService.MakeJob(
            library.Id, BackgroundJobStatus.Failed, id: 101, error: "root gone"));
        Assert.Contains("failed: root gone", viewModel.StatusMessage);
    }

    [Fact]
    public async Task GenerateThumbnails_enqueues_a_persistent_job_for_that_library()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();
        viewModel.SelectedLibrary = viewModel.Libraries.Single(entry => entry.Library.Id == library.Id);

        await viewModel.GenerateThumbnailsCommand.ExecuteAsync(null);

        Assert.Equal([library.Id], fakes.ScanJobs.EnqueuedThumbnailLibraryIds);
        Assert.Contains("Metadata + thumbnail build queued", viewModel.StatusMessage);
    }

    [Fact]
    public async Task GenerateThumbnails_without_a_selection_is_disabled_and_fails_gracefully()
    {
        var viewModel = NewViewModel(new Fakes(_tempRoot));
        Assert.False(viewModel.GenerateThumbnailsCommand.CanExecute(null));

        // With a selected library but a failing queue, the error surfaces as a message.
        var fakes = new Fakes(_tempRoot);
        await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var withSelection = NewViewModel(fakes);
        await withSelection.LoadLibrariesAsync();
        fakes.ScanJobs.FailEnqueue = true;

        await withSelection.GenerateThumbnailsCommand.ExecuteAsync(null);

        Assert.Contains("Queueing the thumbnail build failed", withSelection.StatusMessage);
    }

    [Fact]
    public async Task Thumbnail_job_events_report_the_thumbnail_build_outcome()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();

        fakes.ScanJobs.RaiseJobUpdated(FakeScanJobService.MakeJob(
            library.Id, BackgroundJobStatus.Completed, id: 50, kind: BackgroundJobKind.Thumbnails));

        Assert.Contains($"Thumbnail build of '{library.Name}' finished.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task IndexOcrCommand_queues_ocr_job_for_selected_library()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();

        await viewModel.IndexOcrCommand.ExecuteAsync(null);

        Assert.Equal([library.Id], fakes.ScanJobs.EnqueuedOcrLibraryIds);
        Assert.Contains("OCR indexing queued", viewModel.StatusMessage);
    }

    [Fact]
    public async Task IndexOcrCommand_when_queue_fails_reports_failure()
    {
        var fakes = new Fakes(_tempRoot);
        await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var withSelection = NewViewModel(fakes);
        await withSelection.LoadLibrariesAsync();
        fakes.ScanJobs.FailEnqueue = true;

        await withSelection.IndexOcrCommand.ExecuteAsync(null);

        Assert.Contains("Queueing the OCR indexing failed", withSelection.StatusMessage);
    }

    [Fact]
    public async Task Ocr_job_events_report_the_ocr_indexing_outcome()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();

        fakes.ScanJobs.RaiseJobUpdated(FakeScanJobService.MakeJob(
            library.Id, BackgroundJobStatus.Completed, id: 60, kind: BackgroundJobKind.Ocr));

        Assert.Contains($"OCR indexing of '{library.Name}' finished.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task IndexVisionCommand_with_a_selected_library_enqueues_vision_job()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();

        await viewModel.IndexVisionCommand.ExecuteAsync(null);

        Assert.Equal([library.Id], fakes.ScanJobs.EnqueuedVisionLibraryIds);
        Assert.Contains("AI vision tagging queued", viewModel.StatusMessage);
    }

    [Fact]
    public async Task IndexVisionCommand_when_queue_fails_reports_failure()
    {
        var fakes = new Fakes(_tempRoot);
        await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var withSelection = NewViewModel(fakes);
        await withSelection.LoadLibrariesAsync();
        fakes.ScanJobs.FailEnqueue = true;

        await withSelection.IndexVisionCommand.ExecuteAsync(null);

        Assert.Contains("Queueing AI vision tagging failed", withSelection.StatusMessage);
    }

    [Fact]
    public async Task Vision_job_events_report_the_vision_tagging_outcome()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();

        fakes.ScanJobs.RaiseJobUpdated(FakeScanJobService.MakeJob(
            library.Id, BackgroundJobStatus.Completed, id: 70, kind: BackgroundJobKind.Vision));

        Assert.Contains($"AI vision tagging of '{library.Name}' finished.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Running_vision_job_event_activates_in_page_banner()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();

        var runningJob = FakeScanJobService.MakeJob(
            library.Id, BackgroundJobStatus.Running, id: 80, kind: BackgroundJobKind.Vision, processed: 5, total: 20);
        fakes.ScanJobs.RaiseJobUpdated(runningJob);

        Assert.True(viewModel.IsJobActive);
        Assert.Equal(80, viewModel.ActiveJobId);
        Assert.Contains("AI Vision", viewModel.ActiveJobTitle);
        Assert.Equal(5, viewModel.ActiveJobProcessed);
        Assert.Equal(20, viewModel.ActiveJobTotal);
        Assert.Equal(15, viewModel.ActiveJobRemaining);
        Assert.Equal(25, viewModel.ActiveJobPercent);
        Assert.False(viewModel.IsActiveJobPaused);
    }

    [Fact]
    public async Task ScanProgressChanged_updates_active_job_progress()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();

        // Activate the banner first
        fakes.ScanJobs.RaiseJobUpdated(FakeScanJobService.MakeJob(
            library.Id, BackgroundJobStatus.Running, id: 81, kind: BackgroundJobKind.Vision, processed: 0, total: 10));

        Assert.True(viewModel.IsJobActive);

        fakes.ScanJobs.RaiseScanProgress(processed: 7, total: 10);

        Assert.Equal(7, viewModel.ActiveJobProcessed);
        Assert.Equal(10, viewModel.ActiveJobTotal);
        Assert.Equal(3, viewModel.ActiveJobRemaining);
        Assert.Equal(70, viewModel.ActiveJobPercent);
    }

    [Fact]
    public async Task Terminal_job_event_deactivates_in_page_banner()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();

        fakes.ScanJobs.RaiseJobUpdated(FakeScanJobService.MakeJob(
            library.Id, BackgroundJobStatus.Running, id: 82, kind: BackgroundJobKind.Vision, processed: 3, total: 10));
        Assert.True(viewModel.IsJobActive);

        fakes.ScanJobs.RaiseJobUpdated(FakeScanJobService.MakeJob(
            library.Id, BackgroundJobStatus.Completed, id: 82, kind: BackgroundJobKind.Vision, processed: 10, total: 10));

        Assert.False(viewModel.IsJobActive);
        Assert.False(viewModel.IsActiveJobPaused);
    }

    [Fact]
    public async Task PauseActiveJobCommand_pauses_active_job()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();

        fakes.ScanJobs.RaiseJobUpdated(FakeScanJobService.MakeJob(
            library.Id, BackgroundJobStatus.Running, id: 83, kind: BackgroundJobKind.Vision, processed: 2, total: 10));

        await viewModel.PauseActiveJobCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsActiveJobPaused);
        Assert.Contains(83L, fakes.ScanJobs.PausedJobIds);
        Assert.Contains("paused", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ResumeActiveJobCommand_resumes_active_job()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();

        fakes.ScanJobs.RaiseJobUpdated(FakeScanJobService.MakeJob(
            library.Id, BackgroundJobStatus.Running, id: 84, kind: BackgroundJobKind.Vision, processed: 2, total: 10));
        await viewModel.PauseActiveJobCommand.ExecuteAsync(null);
        Assert.True(viewModel.IsActiveJobPaused);

        await viewModel.ResumeActiveJobCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsActiveJobPaused);
        Assert.Contains("resumed", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CancelActiveJobCommand_cancels_active_job()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();

        fakes.ScanJobs.RaiseJobUpdated(FakeScanJobService.MakeJob(
            library.Id, BackgroundJobStatus.Running, id: 85, kind: BackgroundJobKind.Vision, processed: 1, total: 10));

        await viewModel.CancelActiveJobCommand.ExecuteAsync(null);

        Assert.Contains(85L, fakes.ScanJobs.CancelledJobIds);
    }

    [Fact]
    public async Task JobPausedStateChanged_event_updates_active_banner_paused_state()
    {
        var fakes = new Fakes(_tempRoot);
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", fakes.Folder("photos")));
        var viewModel = NewViewModel(fakes);
        await viewModel.LoadLibrariesAsync();

        fakes.ScanJobs.RaiseJobUpdated(FakeScanJobService.MakeJob(
            library.Id, BackgroundJobStatus.Running, id: 86, kind: BackgroundJobKind.Vision, processed: 1, total: 10));
        Assert.False(viewModel.IsActiveJobPaused);

        // Simulate external pause
        fakes.ScanJobs.PausedJobIds.Add(86);
        fakes.ScanJobs.RaiseJobPausedStateChanged(86);

        Assert.True(viewModel.IsActiveJobPaused);

        // Simulate external resume
        fakes.ScanJobs.PausedJobIds.Remove(86);
        fakes.ScanJobs.RaiseJobPausedStateChanged(86);

        Assert.False(viewModel.IsActiveJobPaused);
    }

    [Fact]
    public async Task StartAiServerCommand_starts_server_and_updates_badge()
    {
        var fakes = new Fakes(_tempRoot);
        var fakeVision = new FakeVisionAssistant();
        var viewModel = new LibraryViewModel(
            fakes.Library,
            fakes.Media,
            fakes.ScanJobs,
            fakes.Picker,
            NullLogger<LibraryViewModel>.Instance,
            fakeVision,
            uiMarshal: action => action());

        await viewModel.RefreshAiStatusCommand.ExecuteAsync(null);
        Assert.False(viewModel.IsAiConnected);
        Assert.Equal("LM Studio Offline", viewModel.AiStatusText);

        await viewModel.StartAiServerCommand.ExecuteAsync(null);
        Assert.True(viewModel.IsAiConnected);
        Assert.Contains("qwen2.5-vl-3b-instruct", viewModel.AiStatusText);
    }

    private sealed class FakeVisionAssistant : ILocalVisionAssistant
    {
        private bool _started;
        private string? _selectedModel;

        public VisionServiceInfo Describe() =>
            _started
                ? new VisionServiceInfo(_selectedModel is not null, "http://127.0.0.1:1234", ["qwen2.5-vl-3b-instruct"], _selectedModel, null)
                : VisionServiceInfo.Missing("http://127.0.0.1:1234", "Offline");

        public void SelectModel(string modelId) => _selectedModel = modelId;

        public Task<VisionAnalysisResult> AnalyzeImageAsync(string imagePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(VisionAnalysisResult.Fail("Not implemented"));

        public Task<VisionServiceInfo> TryStartServerAsync(CancellationToken cancellationToken = default)
        {
            _started = true;
            _selectedModel ??= "qwen2.5-vl-3b-instruct";
            return Task.FromResult(Describe());
        }
    }

    private static LibraryViewModel NewViewModel(Fakes fakes) => new(
        fakes.Library,
        fakes.Media,
        fakes.ScanJobs,
        fakes.Picker,
        NullLogger<LibraryViewModel>.Instance,
        uiMarshal: action => action());

    private static Library MakeLibrary(string name, string root) => new(
        Id: 0,
        Name: name,
        RootPath: root,
        NormalizedRootPath: CatalogPaths.Normalize(root),
        CreatedAtUtc: DateTimeOffset.UtcNow);

    private static MediaItem MakeItem(Fakes fakes, string relativePath)
    {
        var fullPath = Path.Combine(fakes.TempRootForItems, relativePath);
        var owner = fakes.Library.GetAllAsync().GetAwaiter().GetResult()
            .First(candidate => fullPath.StartsWith(candidate.NormalizedRootPath, StringComparison.OrdinalIgnoreCase));
        return new MediaItem(
            Id: 0,
            LibraryId: owner.Id,
            NormalizedPath: CatalogPaths.Normalize(fullPath),
            DisplayPath: fullPath,
            DirectoryPath: Path.GetDirectoryName(fullPath)!,
            FileName: Path.GetFileName(fullPath),
            Extension: Path.GetExtension(fullPath),
            FileSizeBytes: 1,
            LastWriteTimeUtc: DateTimeOffset.UtcNow,
            DateAddedUtc: DateTimeOffset.UtcNow,
            Status: MediaItemStatus.Present);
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

    /// <summary>Fake collaborators sharing one temp tree for realistic folder paths.</summary>
    private sealed class Fakes
    {
        public Fakes(string tempRoot)
        {
            TempRootForItems = tempRoot;
            Library = new InMemoryLibraryRepository();
            Media = new InMemoryMediaItemRepository();
            ScanJobs = new FakeScanJobService();
            Picker = new FakeFolderPicker();

            // The picker may hand out any of these folders; they must exist on disk.
            Directory.CreateDirectory(Path.Combine(tempRoot, "photos"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "newpics"));
        }

        public string TempRootForItems { get; }

        public InMemoryLibraryRepository Library { get; }

        public InMemoryMediaItemRepository Media { get; }

        public FakeScanJobService ScanJobs { get; }

        public FakeFolderPicker Picker { get; }

        public string Folder(string name) => Path.Combine(TempRootForItems, name);
    }

    private sealed class FakeFolderPicker : IFolderPickerService
    {
        public string? NextResult { get; set; }

        public string? PickFolder(string title) => NextResult;
    }
}
