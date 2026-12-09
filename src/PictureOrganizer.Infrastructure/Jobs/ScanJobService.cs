using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Scanning;

namespace PictureOrganizer.Infrastructure.Jobs;

/// <summary>
/// SQLite-backed single-consumer job queue (ADR 0008):
/// - Enqueue persists a Queued row first, then hands the id to an in-memory channel.
/// - Recovery at StartAsync marks jobs found Running as Failed ("interrupted") and re-feeds
///   all Queued jobs into the channel; scans are read-only and processing is idempotent,
///   so resuming them is safe.
/// - Cancellation of a queued job finishes it immediately; cancellation of a running job is
///   cooperative through the worker's token.
/// - Workers throttle progress reports, so each report can be persisted directly without
///   additional rate limiting.
/// </summary>
public sealed partial class ScanJobService(
    IBackgroundJobRepository jobs,
    ILibraryRepository libraries,
    ILibraryScanner scanner,
    IMediaProcessingService mediaProcessing,
    ILogger<ScanJobService> logger,
    IOcrIndexer? ocrIndexer = null,
    IVisionBatchIndexer? visionIndexer = null) : IScanJobService
{
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly Channel<long> _channel = Channel.CreateUnbounded<long>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    private CancellationTokenSource? _stopping;
    private CancellationTokenSource? _runningJobCancellation;
    private long? _runningJobId;
    private Task? _loopTask;
    private bool _started;
    private readonly HashSet<long> _pausedJobIds = [];
    private TaskCompletionSource? _pauseTcs;

    /// <summary>Minimum spacing between throughput log lines for a running job.</summary>
    internal const int ThroughputLogIntervalSeconds = 30;

    public event EventHandler<BackgroundJob>? JobUpdated;

    public event EventHandler<ScanProgress>? ScanProgressChanged;

    public event EventHandler<long>? JobPausedStateChanged;

    public async Task StartAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            if (_started)
            {
                return;
            }

            _stopping = new CancellationTokenSource();

            // A Running job from a previous process can no longer be observed by anyone.
            foreach (var stale in await jobs.GetByStatusAsync(BackgroundJobStatus.Running))
            {
                LogInterrupted(logger, stale.Id);
                await jobs.MarkFinishedAsync(
                    stale.Id,
                    BackgroundJobStatus.Failed,
                    DateTimeOffset.UtcNow,
                    lastError: "Interrupted by application shutdown.");
                OnJobUpdated(stale with { Status = BackgroundJobStatus.Failed });
            }

            // Queued jobs resume automatically: scans are read-only and idempotent.
            var queued = await jobs.GetByStatusAsync(BackgroundJobStatus.Queued);
            foreach (var job in queued)
            {
                await _channel.Writer.WriteAsync(job.Id);
            }

            if (queued.Count > 0)
            {
                LogResumedQueued(logger, queued.Count);
            }

            _loopTask = Task.Run(() => ProcessLoopAsync(_stopping.Token));
            _started = true;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task<BackgroundJob> EnqueueScanAsync(long libraryId)
    {
        if (!_started)
        {
            throw new InvalidOperationException("The job service has not been started.");
        }

        var job = await jobs.AddAsync(new BackgroundJob(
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
            LastError: null));

        await _channel.Writer.WriteAsync(job.Id);
        OnJobUpdated(job);
        return job;
    }

    public async Task<BackgroundJob> EnqueueThumbnailGenerationAsync(long libraryId)
    {
        if (!_started)
        {
            throw new InvalidOperationException("The job service has not been started.");
        }

        var job = await jobs.AddAsync(new BackgroundJob(
            Id: 0,
            LibraryId: libraryId,
            Kind: BackgroundJobKind.Thumbnails,
            Status: BackgroundJobStatus.Queued,
            QueuedAtUtc: DateTimeOffset.UtcNow,
            StartedAtUtc: null,
            FinishedAtUtc: null,
            FilesProcessed: 0,
            FilesTotal: 0,
            ScanGenerationId: null,
            LastError: null));

        await _channel.Writer.WriteAsync(job.Id);
        OnJobUpdated(job);
        return job;
    }

    public async Task<BackgroundJob> EnqueueOcrAsync(long libraryId)
    {
        var job = await jobs.AddAsync(new BackgroundJob(
            Id: 0,
            LibraryId: libraryId,
            Kind: BackgroundJobKind.Ocr,
            Status: BackgroundJobStatus.Queued,
            QueuedAtUtc: DateTimeOffset.UtcNow,
            StartedAtUtc: null,
            FinishedAtUtc: null,
            FilesProcessed: 0,
            FilesTotal: 0,
            ScanGenerationId: null,
            LastError: null));

        await _channel.Writer.WriteAsync(job.Id);
        OnJobUpdated(job);
        return job;
    }

    public async Task<BackgroundJob> EnqueueVisionTaggingAsync(long libraryId)
    {
        var job = await jobs.AddAsync(new BackgroundJob(
            Id: 0,
            LibraryId: libraryId,
            Kind: BackgroundJobKind.Vision,
            Status: BackgroundJobStatus.Queued,
            QueuedAtUtc: DateTimeOffset.UtcNow,
            StartedAtUtc: null,
            FinishedAtUtc: null,
            FilesProcessed: 0,
            FilesTotal: 0,
            ScanGenerationId: null,
            LastError: null));

        await _channel.Writer.WriteAsync(job.Id);
        OnJobUpdated(job);
        return job;
    }

    public async Task CancelAsync(long jobId)
    {
        var job = await jobs.FindByIdAsync(jobId);
        if (job is null || job.Status is BackgroundJobStatus.Completed or BackgroundJobStatus.Failed or BackgroundJobStatus.Cancelled)
        {
            return; // Nothing cancellable.
        }

        lock (_stateLock)
        {
            if (_pausedJobIds.Remove(jobId))
            {
                var tcs = _pauseTcs;
                _pauseTcs = null;
                tcs?.TrySetResult();
            }

            if (_runningJobId == jobId && _runningJobCancellation is not null)
            {
                _runningJobCancellation.Cancel();
                return; // The loop performs the transition to Cancelled.
            }
        }

        await jobs.MarkFinishedAsync(jobId, BackgroundJobStatus.Cancelled, DateTimeOffset.UtcNow);
        var cancelled = await jobs.FindByIdAsync(jobId);
        if (cancelled is not null)
        {
            OnJobUpdated(cancelled);
        }
    }

    public Task PauseAsync(long jobId)
    {
        lock (_stateLock)
        {
            if (_runningJobId == jobId)
            {
                _pausedJobIds.Add(jobId);
                _pauseTcs ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        JobPausedStateChanged?.Invoke(this, jobId);
        return Task.CompletedTask;
    }

    public Task ResumeAsync(long jobId)
    {
        lock (_stateLock)
        {
            if (_pausedJobIds.Remove(jobId))
            {
                var tcs = _pauseTcs;
                _pauseTcs = null;
                tcs?.TrySetResult();
            }
        }

        JobPausedStateChanged?.Invoke(this, jobId);
        return Task.CompletedTask;
    }

    public bool IsJobPaused(long jobId)
    {
        lock (_stateLock)
        {
            return _pausedJobIds.Contains(jobId);
        }
    }

    public async Task<BackgroundJob> RetryAsync(long jobId, CancellationToken cancellationToken = default)
    {
        var job = await jobs.FindByIdAsync(jobId, cancellationToken);
        if (job is null)
        {
            throw new KeyNotFoundException($"Job #{jobId} not found.");
        }

        if (job.Status is not (BackgroundJobStatus.Failed or BackgroundJobStatus.Cancelled))
        {
            throw new InvalidOperationException($"Job #{jobId} cannot be retried while in status '{job.Status}'.");
        }

        await jobs.RequeueAsync(jobId, cancellationToken);
        await _channel.Writer.WriteAsync(jobId, cancellationToken);
        var updated = (await jobs.FindByIdAsync(jobId, cancellationToken))!;
        OnJobUpdated(updated);
        return updated;
    }

    public async Task<IReadOnlyList<BackgroundJob>> ResumeInterruptedJobsAsync(CancellationToken cancellationToken = default)
    {
        var failed = await jobs.GetByStatusAsync(BackgroundJobStatus.Failed, cancellationToken);
        var resumed = new List<BackgroundJob>();
        foreach (var job in failed)
        {
            if (job.LastError != null && job.LastError.Contains("Interrupted", StringComparison.OrdinalIgnoreCase))
            {
                var retried = await RetryAsync(job.Id, cancellationToken);
                resumed.Add(retried);
            }
        }

        return resumed;
    }

    private async Task WaitIfPausedAsync(long jobId, CancellationToken cancellationToken)
    {
        Task? waitTask = null;
        lock (_stateLock)
        {
            if (_pausedJobIds.Contains(jobId))
            {
                waitTask = _pauseTcs?.Task;
            }
        }

        if (waitTask is not null)
        {
            await waitTask.WaitAsync(cancellationToken);
        }
    }

    public async Task StopAsync()
    {
        // ConfigureAwait(false) keeps the drain off any UI dispatcher: OnExit blocks the WPF
        // thread while it waits for this task, and resuming on that same thread would deadlock
        // (ADR 0047).
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_started)
            {
                return;
            }

            _channel.Writer.TryComplete();
            lock (_stateLock)
            {
                _stopping?.Cancel();
            }

            if (_loopTask is not null)
            {
                // Give the running scan a moment to persist its Cancelled/Failed state.
                await Task.WhenAny(_loopTask, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
            }

            _started = false;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task ProcessLoopAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var jobId in _channel.Reader.ReadAllAsync(stoppingToken))
            {
                await ProcessJobAsync(jobId, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown while idle.
        }
    }

    private async Task ProcessJobAsync(long jobId, CancellationToken stoppingToken)
    {
        var job = await jobs.FindByIdAsync(jobId);
        if (job is null || job.Status != BackgroundJobStatus.Queued)
        {
            return; // Cancelled while queued, or unknown.
        }

        var library = job.LibraryId is { } libraryId
            ? await libraries.FindByIdAsync(libraryId)
            : null;

        if (library is null)
        {
            await FinishAsync(jobId, BackgroundJobStatus.Failed, null, "Target library no longer exists.");
            return;
        }

        var startedAt = DateTimeOffset.UtcNow;
        await jobs.MarkStartedAsync(jobId, startedAt);
        OnJobUpdated(job with { Status = BackgroundJobStatus.Running, StartedAtUtc = startedAt });

        var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        lock (_stateLock)
        {
            _runningJobId = jobId;
            _runningJobCancellation = linked;
        }

        // Speed monitoring: elapsed time plus a throttled throughput line so long-running jobs
        // leave a measurable trail in logs/app-*.log. Local state is safe because the queue is
        // single-consumer; the lock only guards against Progress<T> callback posting.
        var stopwatch = Stopwatch.StartNew();
        var throughputGate = new object();
        var lastThroughputLogUtc = DateTime.UtcNow;
        var lastProcessed = 0;

        void TrackProgress(ScanProgress report)
        {
            lock (throughputGate)
            {
                lastProcessed = report.FilesProcessed;
                var now = DateTime.UtcNow;
                if ((now - lastThroughputLogUtc).TotalSeconds < ThroughputLogIntervalSeconds)
                {
                    return;
                }

                lastThroughputLogUtc = now;
                var elapsedSeconds = stopwatch.Elapsed.TotalSeconds;
                var rate = elapsedSeconds > 0 ? report.FilesProcessed / elapsedSeconds : 0d;
                LogJobThroughput(logger, jobId, job.Kind, report.FilesProcessed, report.FilesTotal, rate);
            }
        }

        try
        {
            var progress = new Progress<ScanProgress>(report =>
            {
                ScanProgressChanged?.Invoke(this, report);
                _ = PersistProgressAsync(jobId, report);
                TrackProgress(report);
            });

            switch (job.Kind)
            {
                case BackgroundJobKind.Scan:
                    await RunScanJobAsync(jobId, library, progress, linked.Token);
                    break;
                case BackgroundJobKind.Thumbnails:
                    await RunThumbnailJobAsync(jobId, library, progress, linked.Token);
                    break;
                case BackgroundJobKind.Ocr:
                    await RunOcrJobAsync(jobId, library, progress, linked.Token);
                    break;
                case BackgroundJobKind.Vision:
                    await RunVisionJobAsync(jobId, library, progress, linked.Token);
                    break;
                default:
                    await FinishAsync(jobId, BackgroundJobStatus.Failed, null, $"Unknown job kind '{job.Kind}'.");
                    break;
            }

            var totalSeconds = stopwatch.Elapsed.TotalSeconds;
            var finalRate = totalSeconds > 0 ? lastProcessed / totalSeconds : 0d;
            LogJobFinished(logger, jobId, job.Kind, totalSeconds, lastProcessed, finalRate);
        }
        catch (OperationCanceledException)
        {
            // User cancel or application shutdown both land here: the job did not complete.
            LogJobCancelled(logger, jobId, job.Kind, stopwatch.Elapsed.TotalSeconds);
            await FinishAsync(jobId, BackgroundJobStatus.Cancelled, null, null);
        }
        catch (Exception ex)
        {
            LogJobFailed(logger, jobId, ex);
            await FinishAsync(jobId, BackgroundJobStatus.Failed, null, ex.Message);
        }
        finally
        {
            lock (_stateLock)
            {
                _pausedJobIds.Remove(jobId);
                if (_pauseTcs is not null && _pausedJobIds.Count == 0)
                {
                    _pauseTcs.TrySetResult();
                    _pauseTcs = null;
                }

                if (_runningJobId == jobId)
                {
                    _runningJobId = null;
                    _runningJobCancellation?.Dispose();
                    _runningJobCancellation = null;
                }
            }

            linked.Dispose();
        }
    }

    private async Task RunScanJobAsync(
        long jobId,
        Library library,
        Progress<ScanProgress> progress,
        CancellationToken cancellationToken)
    {
        var result = await scanner.ScanAsync(library, progress, cancellationToken);

        if (result.Succeeded)
        {
            await jobs.SetProgressAsync(jobId, result.Generation.FilesSeen, result.Generation.FilesSeen);
            await FinishAsync(jobId, BackgroundJobStatus.Completed, result.Generation.Id, null);
        }
        else
        {
            await FinishAsync(jobId, BackgroundJobStatus.Failed, result.Generation.Id, result.FailureReason);
        }
    }

    private async Task RunThumbnailJobAsync(
        long jobId,
        Library library,
        Progress<ScanProgress> progress,
        CancellationToken cancellationToken)
    {
        Func<CancellationToken, Task> pauseWait = token => WaitIfPausedAsync(jobId, token);
        var outcome = await mediaProcessing.ProcessLibraryAsync(library.Id, progress, cancellationToken, pauseWait);

        if (outcome.Succeeded)
        {
            var done = outcome.ProcessedCount + outcome.UpToDateCount + outcome.WarningCount;
            await jobs.SetProgressAsync(jobId, done, done);
            await FinishAsync(jobId, BackgroundJobStatus.Completed, null, null);
        }
        else
        {
            await FinishAsync(jobId, BackgroundJobStatus.Failed, null, outcome.FailureReason);
        }
    }

    private async Task RunOcrJobAsync(
        long jobId,
        Library library,
        Progress<ScanProgress> progress,
        CancellationToken cancellationToken)
    {
        if (ocrIndexer is null)
        {
            await FinishAsync(jobId, BackgroundJobStatus.Failed, null, "OCR indexer is not configured.");
            return;
        }

        var ocrProgress = new Progress<OcrIndexProgress>(p =>
        {
            var scanProg = new ScanProgress(p.FilesProcessed, p.FilesToProcess, string.Empty);
            ((IProgress<ScanProgress>)progress).Report(scanProg);
        });

        var outcome = await ocrIndexer.IndexLibraryAsync(library.Id, ocrProgress, cancellationToken);

        if (outcome.ModelAvailable)
        {
            var done = outcome.FilesIndexed + outcome.FilesReused;
            await jobs.SetProgressAsync(jobId, done, done);
            await FinishAsync(jobId, BackgroundJobStatus.Completed, null, null);
        }
        else
        {
            await FinishAsync(jobId, BackgroundJobStatus.Failed, null, outcome.ModelUnavailableReason ?? "OCR model pack unavailable.");
        }
    }

    private async Task RunVisionJobAsync(
        long jobId,
        Library library,
        Progress<ScanProgress> progress,
        CancellationToken cancellationToken)
    {
        if (visionIndexer is null)
        {
            await FinishAsync(jobId, BackgroundJobStatus.Failed, null, "Vision batch indexer is not configured.");
            return;
        }

        var visionProgress = new Progress<VisionBatchProgress>(p =>
        {
            var scanProg = new ScanProgress(p.FilesProcessed, p.FilesToProcess, string.Empty);
            ((IProgress<ScanProgress>)progress).Report(scanProg);
        });

        Func<CancellationToken, Task> pauseWait = token => WaitIfPausedAsync(jobId, token);
        var outcome = await visionIndexer.ProcessLibraryAsync(library.Id, visionProgress, cancellationToken, pauseWait);

        if (outcome.ModelAvailable)
        {
            var done = outcome.FilesIndexed + outcome.FilesReused;
            await jobs.SetProgressAsync(jobId, done, done);
            await FinishAsync(jobId, BackgroundJobStatus.Completed, null, null);
        }
        else
        {
            await FinishAsync(jobId, BackgroundJobStatus.Failed, null, outcome.ModelUnavailableReason ?? "Vision assistant unavailable.");
        }
    }

    /// <summary>Progress persistence is best-effort and must never break a running scan.</summary>
    private async Task PersistProgressAsync(long jobId, ScanProgress report)
    {
        try
        {
            await jobs.SetProgressAsync(jobId, report.FilesProcessed, report.FilesTotal);
        }
        catch (Exception ex)
        {
            LogProgressPersistFailed(logger, jobId, ex);
        }
    }

    private async Task FinishAsync(long jobId, BackgroundJobStatus status, long? generationId, string? error)
    {
        await jobs.MarkFinishedAsync(jobId, status, DateTimeOffset.UtcNow, generationId, error);
        var updated = await jobs.FindByIdAsync(jobId);
        if (updated is not null)
        {
            OnJobUpdated(updated);
        }
    }

    private void OnJobUpdated(BackgroundJob job) => JobUpdated?.Invoke(this, job);

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning,
        Message = "Recovered stale running job {JobId} as Failed (interrupted by previous shutdown).")]
    private static partial void LogInterrupted(ILogger logger, long jobId);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information,
        Message = "Resumed {Count} queued job(s) from a previous session.")]
    private static partial void LogResumedQueued(ILogger logger, int count);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error,
        Message = "Job {JobId} failed unexpectedly.")]
    private static partial void LogJobFailed(ILogger logger, long jobId, Exception exception);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning,
        Message = "Could not persist progress for job {JobId}.")]
    private static partial void LogProgressPersistFailed(ILogger logger, long jobId, Exception exception);

    [LoggerMessage(EventId = 5, Level = LogLevel.Information,
        Message = "Job {JobId} ({Kind}) speed: {Processed}/{Total} files at {Rate:F1} files/s.")]
    private static partial void LogJobThroughput(ILogger logger, long jobId, BackgroundJobKind kind, int processed, int total, double rate);

    [LoggerMessage(EventId = 6, Level = LogLevel.Information,
        Message = "Job {JobId} ({Kind}) finished in {Seconds:F1}s ({Processed} files, average {Rate:F1} files/s).")]
    private static partial void LogJobFinished(ILogger logger, long jobId, BackgroundJobKind kind, double seconds, int processed, double rate);

    [LoggerMessage(EventId = 7, Level = LogLevel.Information,
        Message = "Job {JobId} ({Kind}) cancelled after {Seconds:F1}s.")]
    private static partial void LogJobCancelled(ILogger logger, long jobId, BackgroundJobKind kind, double seconds);

    public async ValueTask DisposeAsync() => await StopAsync();
}
