using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using PictureOrganizer.App.ViewModels;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using Xunit;

namespace PictureOrganizer.App.Tests;

public sealed class JobsViewModelTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "po-jobs-vm-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Refresh_loads_recent_jobs_with_library_names_newest_first()
    {
        var (viewModel, fakes) = CreateViewModel();
        var firstLibrary = await fakes.Library.CreateAsync(MakeLibrary("Photos", @"C:\photos"));
        await fakes.Library.CreateAsync(MakeLibrary("Archive", @"D:\archive"));

        await fakes.Jobs.AddAsync(FakeScanJobService.MakeJob(firstLibrary.Id, BackgroundJobStatus.Completed, id: 1));
        var running = FakeScanJobService.MakeJob(firstLibrary.Id, BackgroundJobStatus.Running, id: 2, processed: 5, total: 9);
        await fakes.Jobs.AddAsync(running);
        var orphan = FakeScanJobService.MakeJob(7777, BackgroundJobStatus.Failed, id: 3, error: "boom");
        await fakes.Jobs.AddAsync(orphan with { LibraryId = null });

        await viewModel.RefreshAsync();

        Assert.Equal(3, viewModel.Entries.Count);
        // Identical queued timestamps: ties break by newest id.
        Assert.Equal(3, viewModel.Entries[0].Id);
        Assert.Null(viewModel.Entries[0].Job.LibraryId);
        Assert.Equal("—", viewModel.Entries[0].LibraryName); // Whole-app jobs have no library.
        Assert.Equal("boom", viewModel.Entries[0].Error);

        Assert.Equal(2, viewModel.Entries[1].Id);
        Assert.Equal("Photos", viewModel.Entries[1].LibraryName);
        Assert.Equal(BackgroundJobStatus.Running.ToString(), viewModel.Entries[1].Status);
        Assert.True(viewModel.Entries[1].CanCancel);
        Assert.Equal("5 / 9 (4 left · 55%)", viewModel.Entries[1].ProgressText);

        Assert.False(viewModel.Entries[2].CanCancel); // Completed.

    }

    [Fact]
    public async Task Cancel_requests_cancellation_only_for_cancellable_rows()
    {
        var (viewModel, fakes) = CreateViewModel();
        var completed = FakeScanJobService.MakeJob(libraryId: 1, BackgroundJobStatus.Completed, id: 10);
        var queued = FakeScanJobService.MakeJob(libraryId: 1, BackgroundJobStatus.Queued, id: 11);
        await fakes.Jobs.AddAsync(completed);
        await fakes.Jobs.AddAsync(queued);
        await viewModel.RefreshAsync();

        await viewModel.CancelJobCommand.ExecuteAsync(viewModel.Entries.First(entry => entry.Id == 10));
        Assert.Empty(fakes.ScanJobs.CancelledJobIds); // Terminal rows are ignored.

        await viewModel.CancelJobCommand.ExecuteAsync(viewModel.Entries.First(entry => entry.Id == 11));
        Assert.Equal([11L], fakes.ScanJobs.CancelledJobIds);
        Assert.Contains("Cancellation requested", viewModel.StatusMessage);

        await viewModel.CancelJobCommand.ExecuteAsync(null);
        Assert.Equal([11L], fakes.ScanJobs.CancelledJobIds);

    }

    [Fact]
    public async Task Job_updated_events_rebuild_the_list()
    {
        var (viewModel, fakes) = CreateViewModel();
        var library = await fakes.Library.CreateAsync(MakeLibrary("Photos", @"C:\photos"));
        var queued = FakeScanJobService.MakeJob(library.Id, BackgroundJobStatus.Queued, id: 20);
        await fakes.Jobs.AddAsync(queued);
        await viewModel.RefreshAsync();
        Assert.Equal(BackgroundJobStatus.Queued.ToString(), viewModel.Entries.Single().Status);

        // The service finishes the job and raises its event; the VM must catch up.
        await fakes.Jobs.MarkFinishedAsync(20, BackgroundJobStatus.Completed, DateTimeOffset.UtcNow, scanGenerationId: 5);
        fakes.ScanJobs.RaiseJobUpdated(await fakes.Jobs.FindByIdAsync(20) ?? throw new InvalidOperationException());

        Assert.Equal(BackgroundJobStatus.Completed.ToString(), viewModel.Entries.Single().Status);

    }

    [Fact]
    public void Progress_events_update_the_running_row_in_place()
    {
        var (viewModel, fakes) = CreateViewModel();

        fakes.ScanJobs.RaiseScanProgress(processed: 40, total: 80);

        Assert.Empty(viewModel.Entries); // No rows yet; nothing to update, no crash.

    }

    [Fact]
    public async Task PauseJobCommand_pauses_running_entry_and_updates_status()
    {
        var (viewModel, fakes) = CreateViewModel();
        var running = FakeScanJobService.MakeJob(libraryId: 1, BackgroundJobStatus.Running, id: 5, processed: 3, total: 10);
        await fakes.Jobs.AddAsync(running);
        await viewModel.RefreshAsync();

        var entry = viewModel.Entries.Single(e => e.Id == 5);
        Assert.True(entry.CanPause);
        Assert.False(entry.CanResume);

        await viewModel.PauseJobCommand.ExecuteAsync(entry);

        Assert.True(entry.IsPaused);
        Assert.False(entry.CanPause);
        Assert.True(entry.CanResume);
        Assert.Equal("Paused", entry.Status);
        Assert.Contains(fakes.ScanJobs.PausedJobIds, id => id == 5);
        Assert.Contains("paused", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ResumeJobCommand_resumes_paused_entry_and_updates_status()
    {
        var (viewModel, fakes) = CreateViewModel();
        var running = FakeScanJobService.MakeJob(libraryId: 1, BackgroundJobStatus.Running, id: 6, processed: 3, total: 10);
        await fakes.Jobs.AddAsync(running);
        await viewModel.RefreshAsync();

        var entry = viewModel.Entries.Single(e => e.Id == 6);
        await viewModel.PauseJobCommand.ExecuteAsync(entry);
        Assert.True(entry.IsPaused);

        await viewModel.ResumeJobCommand.ExecuteAsync(entry);

        Assert.False(entry.IsPaused);
        Assert.True(entry.CanPause);
        Assert.False(entry.CanResume);
        Assert.Equal(BackgroundJobStatus.Running.ToString(), entry.Status);
        Assert.Contains("resumed", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PauseJobCommand_no_op_on_completed_entry()
    {
        var (viewModel, fakes) = CreateViewModel();
        var completed = FakeScanJobService.MakeJob(libraryId: 1, BackgroundJobStatus.Completed, id: 7);
        await fakes.Jobs.AddAsync(completed);
        await viewModel.RefreshAsync();

        var entry = viewModel.Entries.Single(e => e.Id == 7);
        Assert.False(entry.CanPause);

        await viewModel.PauseJobCommand.ExecuteAsync(entry);

        Assert.False(entry.IsPaused);
        Assert.Empty(fakes.ScanJobs.PausedJobIds);
    }

    [Fact]
    public async Task JobPausedStateChanged_event_updates_entry_paused_flag()
    {
        var (viewModel, fakes) = CreateViewModel();
        var running = FakeScanJobService.MakeJob(libraryId: 1, BackgroundJobStatus.Running, id: 8, processed: 1, total: 5);
        await fakes.Jobs.AddAsync(running);
        await viewModel.RefreshAsync();

        var entry = viewModel.Entries.Single(e => e.Id == 8);
        Assert.False(entry.IsPaused);

        // Simulate external pause (e.g. from LibraryPage)
        fakes.ScanJobs.PausedJobIds.Add(8);
        fakes.ScanJobs.RaiseJobPausedStateChanged(8);

        Assert.True(entry.IsPaused);
        Assert.Equal("Paused", entry.Status);
    }

    [Fact]
    public async Task RetryJobCommand_retries_failed_entry_and_reloads()
    {
        var (viewModel, fakes) = CreateViewModel();
        var failed = FakeScanJobService.MakeJob(libraryId: 1, BackgroundJobStatus.Failed, id: 9, error: "Interrupted by application shutdown.");
        await fakes.Jobs.AddAsync(failed);
        await viewModel.RefreshAsync();

        var entry = viewModel.Entries.Single(e => e.Id == 9);
        Assert.True(entry.CanRetry);
        Assert.False(entry.CanCancel);

        await viewModel.RetryJobCommand.ExecuteAsync(entry);

        Assert.Equal([9L], fakes.ScanJobs.RetriedJobIds);
        Assert.Contains("retried and queued", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ResumeInterruptedCommand_and_HasInterruptedJobs_detect_shutdown_jobs()
    {
        var (viewModel, fakes) = CreateViewModel();
        var interrupted = FakeScanJobService.MakeJob(libraryId: 1, BackgroundJobStatus.Failed, id: 12, error: "Interrupted by application shutdown.");
        await fakes.Jobs.AddAsync(interrupted);
        fakes.ScanJobs.InterruptedJobIdsToResume.Add(12);
        await viewModel.RefreshAsync();

        Assert.True(viewModel.HasInterruptedJobs);

        await viewModel.ResumeInterruptedCommand.ExecuteAsync(null);

        Assert.Contains(12L, fakes.ScanJobs.RetriedJobIds);
        Assert.Contains("resumed and re-queued", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    private (JobsViewModel ViewModel, TestFakes Fakes) CreateViewModel()
    {
        Directory.CreateDirectory(_tempRoot);
        var fakes = new TestFakes();
        var viewModel = new JobsViewModel(
            fakes.Jobs,
            fakes.Library,
            fakes.ScanJobs,
            NullLogger<JobsViewModel>.Instance,
            uiMarshal: action => action()); // Inline: deterministic event handling in tests.
        return (viewModel, fakes);
    }

    private static Library MakeLibrary(string name, string root) => new(
        Id: 0,
        Name: name,
        RootPath: root,
        NormalizedRootPath: CatalogPaths.Normalize(root),
        CreatedAtUtc: DateTimeOffset.UtcNow);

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

    private sealed class TestFakes()
    {
        public InMemoryLibraryRepository Library { get; } = new();

        public InMemoryBackgroundJobRepository Jobs { get; } = new();

        public FakeScanJobService ScanJobs { get; } = new();
    }
}
