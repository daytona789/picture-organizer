using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Media;
using PictureOrganizer.Core.Scanning;
using PictureOrganizer.Infrastructure.Data;
using PictureOrganizer.Infrastructure.Jobs;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Jobs;

/// <summary>
/// Behavioral tests of the persistent scan queue against real SQLite, using a gated
/// scanner stub so every lifecycle transition is deterministic.
/// </summary>
public sealed class ScanJobServiceTests : IDisposable
{
    /// <summary>
    /// Generous upper bound for asynchronous transitions. The assertions still fail fast on a
    /// genuine hang; the extra headroom only prevents timeouts when the test host is saturated by
    /// the other test projects running in parallel.
    /// </summary>
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(15);

    private readonly string _tempRoot = CreateTempDirectory();
    private readonly SqliteCatalogDatabase _database;
    private readonly SqliteBackgroundJobRepository _jobs;
    private readonly SqliteLibraryRepository _libraries;
    private readonly SqliteScanGenerationRepository _generations;
    private readonly GatedScanner _scanner;
    private readonly GatedProcessor _processor = new();
    private readonly GatedOcrIndexer _ocrIndexer = new();
    private readonly GatedVisionIndexer _visionIndexer = new();

    public ScanJobServiceTests()
    {
        _database = new SqliteCatalogDatabase(Path.Combine(_tempRoot, "catalog", "catalog.db"));
        _database.Initialize();
        _jobs = new SqliteBackgroundJobRepository(_database);
        _libraries = new SqliteLibraryRepository(_database);
        _generations = new SqliteScanGenerationRepository(_database);
        _scanner = new GatedScanner(_generations);
    }

    [Fact]
    public async Task Queued_scan_runs_to_completed_and_links_its_generation()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("Photos");
        _scanner.EnqueueResult(ScanOutcome.Completed, generationId: 7);

        var job = await service.EnqueueScanAsync(library.Id);
        var finished = await WaitUntilJobStatusAsync(_jobs, job.Id, BackgroundJobStatus.Completed);

        Assert.Equal(_scanner.LastGenerationId, finished.ScanGenerationId);
        Assert.Equal([library.Id], _scanner.ScannedLibraryIds);
        await service.StopAsync();
    }

    [Fact]
    public async Task Cancelling_a_running_scan_marks_the_job_cancelled()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("Photos");
        var gate = _scanner.EnqueueHeldResult(ScanOutcome.Completed);

        var job = await service.EnqueueScanAsync(library.Id);
        await gate.WaitStartedAsync();

        await service.CancelAsync(job.Id);
        var cancelled = await WaitUntilJobStatusAsync(_jobs, job.Id, BackgroundJobStatus.Cancelled);

        Assert.Null(cancelled.ScanGenerationId);
        gate.Release();
        await service.StopAsync();
    }

    [Fact]
    public async Task Cancelling_a_queued_job_finishes_it_without_running()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("Photos");
        // Hold the scanner busy so the enqueued job stays queued behind the running one.
        var blocker = _scanner.EnqueueHeldResult(ScanOutcome.Completed);

        var first = await service.EnqueueScanAsync(library.Id);
        await blocker.WaitStartedAsync();

        var second = await service.EnqueueScanAsync(library.Id);
        await service.CancelAsync(second.Id);

        var cancelled = await WaitUntilJobStatusAsync(_jobs, second.Id, BackgroundJobStatus.Cancelled);
        Assert.Equal(BackgroundJobStatus.Running, (await _jobs.FindByIdAsync(first.Id))?.Status); // Held scan keeps running.

        blocker.Release();
        await WaitUntilJobStatusAsync(_jobs, first.Id, BackgroundJobStatus.Completed);
        await service.StopAsync();
    }

    [Fact]
    public async Task Startup_recovery_marks_stale_running_jobs_failed_and_resumes_queued()
    {
        // Simulate a previous crashed process: one Running row, one Queued row.
        var library = await MakeLibraryAsync("Recovered");
        var stale = await _jobs.AddAsync(QueuedScan(library.Id));
        await _jobs.MarkStartedAsync(stale.Id, DateTimeOffset.UtcNow.AddMinutes(-10));
        var pending = await _jobs.AddAsync(QueuedScan(library.Id));

        var service = CreateService(); // New "process".
        _scanner.EnqueueResult(ScanOutcome.Completed, generationId: 9);
        await service.StartAsync();

        var recovered = await WaitUntilJobStatusAsync(_jobs, stale.Id, BackgroundJobStatus.Failed);
        Assert.Contains("Interrupted", recovered.LastError);
        var resumed = await WaitUntilJobStatusAsync(_jobs, pending.Id, BackgroundJobStatus.Completed);
        Assert.NotNull(resumed.ScanGenerationId); // The resumed queued job ran exactly once.
        Assert.Equal(1, _scanner.ScanCount);

        await service.StopAsync();
    }

    [Fact]
    public async Task Stop_cancels_a_running_scan_persistently()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("Long");
        var gate = _scanner.EnqueueHeldResult(ScanOutcome.Completed);

        var job = await service.EnqueueScanAsync(library.Id);
        await gate.WaitStartedAsync();

        await service.StopAsync();
        var afterStop = await _jobs.FindByIdAsync(job.Id);
        Assert.Equal(BackgroundJobStatus.Cancelled, afterStop?.Status);
        gate.Release();
    }

    [Fact]
    public async Task Stop_completes_when_blocked_on_a_non_pumping_ui_context()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("Shutdown");
        var gate = _scanner.EnqueueHeldResult(ScanOutcome.Completed);

        var job = await service.EnqueueScanAsync(library.Id);
        await gate.WaitStartedAsync();

        // Reproduces WPF's OnExit: the thread blocks on StopAsync while its dispatcher pump is
        // gone. Any continuation captured to that context would never run (ADR 0047).
        var context = new NonPumpingSynchronizationContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);

        Task? stopTask = null;
        bool completed;
        try
        {
            stopTask = service.StopAsync();

            // Blocking on a task from a non-pumping context is exactly the shutdown scenario
            // under test, so the usual "never block in tests" rule is intentionally waived here.
#pragma warning disable xUnit1031
            completed = stopTask.Wait(TimeSpan.FromSeconds(5));

            if (!completed)
            {
                // Drain posted work so a regression cannot wedge test disposal, then fail.
                context.Drain();
                stopTask.Wait(TimeSpan.FromSeconds(5));
            }
#pragma warning restore xUnit1031
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        Assert.True(completed, "StopAsync deadlocked on a SynchronizationContext that never pumps.");

        var afterStop = await _jobs.FindByIdAsync(job.Id);
        Assert.Equal(BackgroundJobStatus.Cancelled, afterStop?.Status);
        gate.Release();
    }

    [Fact]
    public async Task Scanner_exceptions_mark_the_job_failed_with_the_message()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("Broken");
        _scanner.ThrowOnScan = new InvalidOperationException("disk on fire");

        var job = await service.EnqueueScanAsync(library.Id);

        var failed = await WaitUntilJobStatusAsync(_jobs, job.Id, BackgroundJobStatus.Failed);
        Assert.Contains("disk on fire", failed.LastError);
        await service.StopAsync();
    }

    [Fact]
    public async Task Thumbnails_job_runs_the_processor_to_completed()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("Thumbs");
        _processor.NextResult = new MediaProcessingResult(true, ProcessedCount: 3, UpToDateCount: 0, WarningCount: 0, null);

        var job = await service.EnqueueThumbnailGenerationAsync(library.Id);
        var finished = await WaitUntilJobStatusAsync(_jobs, job.Id, BackgroundJobStatus.Completed);

        Assert.Equal([library.Id], _processor.ProcessedLibraryIds);
        Assert.Null(finished.ScanGenerationId); // No scan generation involved.
        await service.StopAsync();
    }

    [Fact]
    public async Task Processor_failure_is_recorded_on_the_job()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("Broken Thumbs");
        _processor.NextResult = new MediaProcessingResult(false, 0, 0, 0, "cache directory unavailable");

        var job = await service.EnqueueThumbnailGenerationAsync(library.Id);

        var failed = await WaitUntilJobStatusAsync(_jobs, job.Id, BackgroundJobStatus.Failed);
        Assert.Contains("cache", failed.LastError);
        await service.StopAsync();
    }

    [Fact]
    public async Task Scanner_level_failures_still_link_their_generation()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("Missing");
        Directory.Delete(library.RootPath, recursive: true); // Root unreadable: scanner reports Failed.
        _scanner.EnqueueResult(ScanOutcome.Failed, generationId: 55, failureReason: "The library root could not be enumerated.");

        var job = await service.EnqueueScanAsync(library.Id);

        var failed = await WaitUntilJobStatusAsync(_jobs, job.Id, BackgroundJobStatus.Failed);
        Assert.NotNull(failed.ScanGenerationId);
        Assert.Contains("root", failed.LastError, StringComparison.OrdinalIgnoreCase);
        await service.StopAsync();
    }

    [Fact]
    public async Task Queued_ocr_job_runs_to_completed_and_updates_progress()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("Photos");

        var job = await service.EnqueueOcrAsync(library.Id);
        var finished = await WaitUntilJobStatusAsync(_jobs, job.Id, BackgroundJobStatus.Completed);

        Assert.Equal(1, _ocrIndexer.CallCount);
        Assert.Equal([library.Id], _ocrIndexer.IndexedLibraryIds);
        Assert.Equal(7, finished.FilesProcessed);
        Assert.Equal(7, finished.FilesTotal);
        await service.StopAsync();
    }

    [Fact]
    public async Task Ocr_job_fails_when_model_pack_unavailable()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("Photos");
        _ocrIndexer.NextResult = new OcrIndexResult(0, 0, 0, "OCR model pack folder not found");

        var job = await service.EnqueueOcrAsync(library.Id);
        var failed = await WaitUntilJobStatusAsync(_jobs, job.Id, BackgroundJobStatus.Failed);

        Assert.Equal("OCR model pack folder not found", failed.LastError);
        await service.StopAsync();
    }

    [Fact]
    public async Task Ocr_job_fails_when_indexer_not_configured()
    {
        var service = CreateService(includeOcr: false);
        await service.StartAsync();
        var library = await MakeLibraryAsync("Photos");

        var job = await service.EnqueueOcrAsync(library.Id);
        var failed = await WaitUntilJobStatusAsync(_jobs, job.Id, BackgroundJobStatus.Failed);

        Assert.Contains("OCR indexer is not configured", failed.LastError);
        await service.StopAsync();
    }

    [Fact]
    public async Task Queued_vision_job_runs_to_completed_and_updates_progress()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("Photos");

        var job = await service.EnqueueVisionTaggingAsync(library.Id);
        var finished = await WaitUntilJobStatusAsync(_jobs, job.Id, BackgroundJobStatus.Completed);

        Assert.Equal(1, _visionIndexer.CallCount);
        Assert.Equal([library.Id], _visionIndexer.ProcessedLibraryIds);
        Assert.Equal(6, finished.FilesProcessed);
        Assert.Equal(6, finished.FilesTotal);
        await service.StopAsync();
    }

    [Fact]
    public async Task Vision_job_fails_when_model_unavailable()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("Photos");
        _visionIndexer.NextResult = new VisionBatchResult(0, 0, 0, "LM Studio not detected");

        var job = await service.EnqueueVisionTaggingAsync(library.Id);
        var failed = await WaitUntilJobStatusAsync(_jobs, job.Id, BackgroundJobStatus.Failed);

        Assert.Equal("LM Studio not detected", failed.LastError);
        await service.StopAsync();
    }

    [Fact]
    public async Task Vision_job_fails_when_indexer_not_configured()
    {
        var service = CreateService(includeVision: false);
        await service.StartAsync();
        var library = await MakeLibraryAsync("Photos");

        var job = await service.EnqueueVisionTaggingAsync(library.Id);
        var failed = await WaitUntilJobStatusAsync(_jobs, job.Id, BackgroundJobStatus.Failed);

        Assert.Contains("Vision batch indexer is not configured", failed.LastError);
        await service.StopAsync();
    }

    [Fact]
    public async Task Vision_job_can_be_paused_and_resumed()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("Photos");

        var startedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pauseAppliedGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumeObservedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _visionIndexer.OnProcessLibrary = async (pauseWait, ct) =>
        {
            // Signal we've entered the callback, then wait until the test applies the pause.
            startedTcs.TrySetResult();
            await pauseAppliedGate.Task.WaitAsync(TestTimeout);
            // Now pauseWait will block because the job is paused.
            if (pauseWait is not null)
            {
                await pauseWait(ct);
            }
            resumeObservedTcs.TrySetResult();
        };

        var job = await service.EnqueueVisionTaggingAsync(library.Id);
        await startedTcs.Task.WaitAsync(TestTimeout);

        var pausedEvents = new List<long>();
        service.JobPausedStateChanged += (_, id) => pausedEvents.Add(id);

        await service.PauseAsync(job.Id);
        Assert.True(service.IsJobPaused(job.Id));
        Assert.Contains(job.Id, pausedEvents);

        // Release the gate so the callback enters pauseWait and blocks.
        pauseAppliedGate.TrySetResult();

        // Verify it remains paused and does not complete.
        var waitTask = resumeObservedTcs.Task.WaitAsync(TimeSpan.FromMilliseconds(250));
        await Assert.ThrowsAnyAsync<TimeoutException>(() => waitTask);
        Assert.Equal(BackgroundJobStatus.Running, (await _jobs.FindByIdAsync(job.Id))?.Status);

        // Now resume.
        await service.ResumeAsync(job.Id);
        Assert.False(service.IsJobPaused(job.Id));

        await resumeObservedTcs.Task.WaitAsync(TestTimeout);
        var completed = await WaitUntilJobStatusAsync(_jobs, job.Id, BackgroundJobStatus.Completed);
        Assert.Equal(BackgroundJobStatus.Completed, completed.Status);

        await service.StopAsync();
    }

    [Fact]
    public async Task Vision_job_can_be_cancelled_while_paused()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("Photos");

        var startedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pauseAppliedGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pauseWaitEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _visionIndexer.OnProcessLibrary = async (pauseWait, ct) =>
        {
            startedTcs.TrySetResult();
            await pauseAppliedGate.Task.WaitAsync(TestTimeout);
            if (pauseWait is not null)
            {
                pauseWaitEntered.TrySetResult();
                await pauseWait(ct);
            }
        };

        var job = await service.EnqueueVisionTaggingAsync(library.Id);
        await startedTcs.Task.WaitAsync(TestTimeout);

        await service.PauseAsync(job.Id);
        Assert.True(service.IsJobPaused(job.Id));

        // Release the gate so the callback enters pauseWait and blocks there.
        pauseAppliedGate.TrySetResult();
        await pauseWaitEntered.Task.WaitAsync(TestTimeout);

        await service.CancelAsync(job.Id);

        var cancelled = await WaitUntilJobStatusAsync(_jobs, job.Id, BackgroundJobStatus.Cancelled);
        Assert.Equal(BackgroundJobStatus.Cancelled, cancelled.Status);
        Assert.False(service.IsJobPaused(job.Id));

        await service.StopAsync();
    }

    [Fact]
    public async Task RetryAsync_requeues_and_runs_failed_job()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("RetryLib");
        _scanner.EnqueueResult(ScanOutcome.Completed, generationId: 42);

        var failedJob = await _jobs.AddAsync(QueuedScan(library.Id));
        await _jobs.MarkFinishedAsync(failedJob.Id, BackgroundJobStatus.Failed, DateTimeOffset.UtcNow, lastError: "Something went wrong");

        var retried = await service.RetryAsync(failedJob.Id);
        Assert.Equal(BackgroundJobStatus.Queued, retried.Status);

        var completed = await WaitUntilJobStatusAsync(_jobs, failedJob.Id, BackgroundJobStatus.Completed);
        Assert.Equal(BackgroundJobStatus.Completed, completed.Status);
        Assert.Equal(_scanner.LastGenerationId, completed.ScanGenerationId);

        await service.StopAsync();
    }

    [Fact]
    public async Task ResumeInterruptedJobsAsync_requeues_interrupted_shutdown_jobs()
    {
        var service = CreateService();
        await service.StartAsync();
        var library = await MakeLibraryAsync("InterruptedLib");
        _scanner.EnqueueResult(ScanOutcome.Completed, generationId: 99);

        var interrupted = await _jobs.AddAsync(QueuedScan(library.Id));
        await _jobs.MarkFinishedAsync(interrupted.Id, BackgroundJobStatus.Failed, DateTimeOffset.UtcNow, lastError: "Interrupted by application shutdown.");

        var resumedList = await service.ResumeInterruptedJobsAsync();
        Assert.Single(resumedList);
        Assert.Equal(interrupted.Id, resumedList[0].Id);

        var completed = await WaitUntilJobStatusAsync(_jobs, interrupted.Id, BackgroundJobStatus.Completed);
        Assert.Equal(BackgroundJobStatus.Completed, completed.Status);
        Assert.Equal(_scanner.LastGenerationId, completed.ScanGenerationId);

        await service.StopAsync();
    }

    private ScanJobService CreateService(bool includeOcr = true, bool includeVision = true) => new(
        _jobs,
        _libraries,
        _scanner,
        _processor,
        NullLogger<ScanJobService>.Instance,
        includeOcr ? _ocrIndexer : null,
        includeVision ? _visionIndexer : null);

    private async Task<Library> MakeLibraryAsync(string name)
    {
        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, $"lib-{name}"));
        return await _libraries.CreateAsync(new Library(
            Id: 0,
            Name: name,
            RootPath: root.FullName,
            NormalizedRootPath: CatalogPaths.Normalize(root.FullName),
            CreatedAtUtc: DateTimeOffset.UtcNow));
    }

    private static BackgroundJob QueuedScan(long libraryId) => new(
        Id: 0,
        LibraryId: libraryId,
        Kind: BackgroundJobKind.Scan,
        Status: BackgroundJobStatus.Queued,
        QueuedAtUtc: DateTimeOffset.UtcNow,
        StartedAtUtc: null,
        FinishedAtUtc: null,
        FilesProcessed: 0,
        FilesTotal: 0,
        ScanGenerationId: null,
        LastError: null);

    /// <summary>Processor stub with explicit result queue and manual gates for determinism.</summary>
    internal sealed class GatedProcessor : IMediaProcessingService
    {
        public int CallCount { get; private set; }

        public List<long> ProcessedLibraryIds { get; } = [];

        public MediaProcessingResult NextResult { get; set; } = new(true, 1, 0, 0, null);

        public Task<MediaProcessingResult> ProcessLibraryAsync(
            long libraryId,
            IProgress<ScanProgress>? progress,
            CancellationToken cancellationToken = default,
            Func<CancellationToken, Task>? pauseWait = null)
        {
            CallCount++;
            ProcessedLibraryIds.Add(libraryId);
            return Task.FromResult(NextResult);
        }
    }

    /// <summary>Polls the repository until a job reaches the expected status or times out.</summary>
    private static async Task<BackgroundJob> WaitUntilJobStatusAsync(
        IBackgroundJobRepository repository,
        long jobId,
        BackgroundJobStatus expected)
    {
        var deadline = DateTime.UtcNow + TestTimeout;
        while (DateTime.UtcNow < deadline)
        {
            var job = await repository.FindByIdAsync(jobId);
            if (job?.Status == expected)
            {
                return job;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException($"Job {jobId} never reached {expected}.");
    }

    /// <summary>
    /// Stands in for a WPF dispatcher during shutdown: continuations are queued instead of run,
    /// and only execute when <see cref="Drain"/> is called explicitly.
    /// </summary>
    private sealed class NonPumpingSynchronizationContext : SynchronizationContext
    {
        private readonly List<(SendOrPostCallback Callback, object? State)> _pending = [];

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_pending)
            {
                _pending.Add((d, state));
            }
        }

        public void Drain()
        {
            while (true)
            {
                (SendOrPostCallback Callback, object? State) next;

                lock (_pending)
                {
                    if (_pending.Count == 0)
                    {
                        return;
                    }

                    next = _pending[0];
                    _pending.RemoveAt(0);
                }

                next.Callback(next.State);
            }
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "po-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
    }

    /// <summary>Scanner stub with explicit result queue and manual gates for determinism.</summary>
    internal sealed class GatedScanner(IScanGenerationRepository? generations = null) : ILibraryScanner
    {
        private readonly Queue<Planned> _planned = [];

        public Exception? ThrowOnScan { get; set; }

        public List<long> ScannedLibraryIds { get; } = [];

        public int ScanCount => ScannedLibraryIds.Count;

        /// <summary>Id of the most recently persisted generation row (null if none).</summary>
        public long? LastGenerationId { get; private set; }

        public void EnqueueResult(ScanOutcome outcome, long generationId, string? failureReason = null) =>
            _planned.Enqueue(new Immediate(outcome, generationId, failureReason));

        public Held EnqueueHeldResult(ScanOutcome outcome, long generationId = 1)
        {
            var held = new Held(outcome, generationId, failureReason: null);
            _planned.Enqueue(held);
            return held;
        }

        public async Task<ScanResult> ScanAsync(Library library, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
        {
            ScannedLibraryIds.Add(library.Id);

            if (ThrowOnScan is not null)
            {
                throw ThrowOnScan;
            }

            var plan = _planned.Dequeue();
            if (plan is Held held)
            {
                held.MarkStarted();
                await held.WaitForReleaseAsync(cancellationToken);
            }

            var generation = new ScanGeneration(
                Id: 0,
                LibraryId: library.Id,
                StartedAtUtc: DateTimeOffset.UtcNow,
                FinishedAtUtc: DateTimeOffset.UtcNow,
                Outcome: plan.Outcome,
                FilesSeen: 1,
                FilesAdded: 1,
                FilesUpdated: 0,
                FilesUnchanged: 0,
                FilesMarkedMissing: 0,
                WarningCount: 0);

            // Persist like the real scanner does, so job links satisfy the foreign key.
            if (generations is not null)
            {
                generation = await generations.AddAsync(generation, cancellationToken);
                LastGenerationId = generation.Id;
            }
            else
            {
                generation = generation with { Id = plan.GenerationId };
            }

            return plan.Outcome == ScanOutcome.Completed
                ? new ScanResult(generation, [], ReconciliationSkipped: false, FailureReason: null)
                : ScanResult.Failed(generation, plan.FailureReason ?? "unknown");
        }

        internal abstract class Planned
        {
            protected Planned(ScanOutcome outcome, long generationId, string? failureReason)
            {
                Outcome = outcome;
                GenerationId = generationId;
                FailureReason = failureReason;
            }

            public ScanOutcome Outcome { get; }

            public long GenerationId { get; }

            public string? FailureReason { get; }
        }

        internal sealed class Immediate(ScanOutcome outcome, long generationId, string? failureReason)
            : Planned(outcome, generationId, failureReason);

        internal sealed class Held : Planned
        {
            private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public Held(ScanOutcome outcome, long generationId, string? failureReason)
                : base(outcome, generationId, failureReason)
            {
            }

            public void MarkStarted() => _started.TrySetResult();

            public Task WaitStartedAsync() => _started.Task.WaitAsync(TestTimeout);

            public void Release() => _release.TrySetResult();

            /// <summary>Blocks until released; cancellation propagates so the job turns Cancelled.</summary>
            public async Task WaitForReleaseAsync(CancellationToken cancellationToken) =>
                await _release.Task.WaitAsync(TestTimeout, cancellationToken);
        }
    }

    /// <summary>OCR indexer stub with configurable results.</summary>
    internal sealed class GatedOcrIndexer : IOcrIndexer
    {
        public int CallCount { get; private set; }

        public List<long> IndexedLibraryIds { get; } = [];

        public OcrIndexResult NextResult { get; set; } = new(5, 2, 4, null);

        public Task<OcrIndexResult> IndexLibraryAsync(
            long libraryId,
            IProgress<OcrIndexProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            IndexedLibraryIds.Add(libraryId);
            progress?.Report(new OcrIndexProgress(7, 7, 4));
            return Task.FromResult(NextResult);
        }

        public Task<OcrIndexResult> IndexAllAsync(
            IProgress<OcrIndexProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(NextResult);
        }
    }

    /// <summary>Vision indexer stub with configurable results.</summary>
    internal sealed class GatedVisionIndexer : IVisionBatchIndexer
    {
        public int CallCount { get; private set; }

        public List<long> ProcessedLibraryIds { get; } = [];

        public VisionBatchResult NextResult { get; set; } = new(4, 2, 6, null);

        public Func<Func<CancellationToken, Task>?, CancellationToken, Task>? OnProcessLibrary { get; set; }

        public async Task<VisionBatchResult> ProcessLibraryAsync(
            long libraryId,
            IProgress<VisionBatchProgress>? progress = null,
            CancellationToken cancellationToken = default,
            Func<CancellationToken, Task>? pauseWait = null)
        {
            CallCount++;
            ProcessedLibraryIds.Add(libraryId);
            progress?.Report(new VisionBatchProgress(6, 6, 6));
            if (OnProcessLibrary is not null)
            {
                await OnProcessLibrary(pauseWait, cancellationToken);
            }
            return NextResult;
        }

        public Task<VisionBatchResult> ProcessAllAsync(
            IProgress<VisionBatchProgress>? progress = null,
            CancellationToken cancellationToken = default,
            Func<CancellationToken, Task>? pauseWait = null)
        {
            CallCount++;
            return Task.FromResult(NextResult);
        }
    }
}
