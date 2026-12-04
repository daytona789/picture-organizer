using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Scanning;

namespace PictureOrganizer.App.ViewModels;

/// <summary>
/// Shows the persistent job queue: history, live progress, and cancellation.
/// Updates arrive through the job service's events; Refresh re-reads everything.
/// </summary>
public sealed partial class JobsViewModel : ViewModelBase, IDisposable
{
    private readonly IBackgroundJobRepository _jobs;
    private readonly ILibraryRepository _libraries;
    private readonly IScanJobService _scanJobs;
    private readonly ILogger<JobsViewModel> _logger;
    /// <summary>
    /// Marshals observable-collection mutations onto the UI thread. Inject an inline runner
    /// in tests; production uses the captured SynchronizationContext.
    /// </summary>
    public JobsViewModel(
        IBackgroundJobRepository jobs,
        ILibraryRepository libraries,
        IScanJobService scanJobs,
        ILogger<JobsViewModel> logger,
        Action<Action>? uiMarshal = null) : base("Jobs")
    {
        _jobs = jobs;
        _libraries = libraries;
        _scanJobs = scanJobs;
        _logger = logger;

        var context = SynchronizationContext.Current;
        _marshal = uiMarshal ?? (action =>
        {
            if (context is { } captured)
            {
                captured.Post(_ => action(), null);
            }
            else
            {
                action();
            }
        });

        _scanJobs.JobUpdated += OnJobUpdated;
        _scanJobs.ScanProgressChanged += OnScanProgressChanged;
        _scanJobs.JobPausedStateChanged += OnJobPausedStateChanged;
    }

    private readonly Action<Action> _marshal;

    public ObservableCollection<JobEntryViewModel> Entries { get; } = [];

    [ObservableProperty]
    private string _statusMessage = "Queued scans run automatically, one at a time.";

    [ObservableProperty]
    private bool _hasInterruptedJobs;

    [RelayCommand]
    public async Task RefreshAsync()
    {
        try
        {
            var libraryNames = (await _libraries.GetAllAsync())
                .ToDictionary(library => library.Id, library => library.Name);

            var recent = await _jobs.GetRecentAsync();

            Entries.Clear();
            foreach (var job in recent)
            {
                Entries.Add(new JobEntryViewModel(job, ResolveName(job, libraryNames), _scanJobs.IsJobPaused(job.Id)));
            }

            HasInterruptedJobs = Entries.Any(e =>
                e.Job.Status == BackgroundJobStatus.Failed
                && (e.Job.LastError?.Contains("Interrupted", StringComparison.OrdinalIgnoreCase) ?? false));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Loading jobs failed.");
            StatusMessage = "Reading the job list failed. See logs for details.";
        }
    }

    [RelayCommand]
    private async Task CancelJobAsync(JobEntryViewModel? entry)
    {
        if (entry is null || !entry.CanCancel)
        {
            return;
        }

        try
        {
            await _scanJobs.CancelAsync(entry.Job.Id);
            StatusMessage = $"Cancellation requested for job #{entry.Job.Id}.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Cancelling job {JobId} failed.", entry.Job.Id);
            StatusMessage = "Cancelling the job failed. See logs for details.";
        }
    }

    [RelayCommand]
    private async Task PauseJobAsync(JobEntryViewModel? entry)
    {
        if (entry is null || !entry.CanPause)
        {
            return;
        }

        try
        {
            await _scanJobs.PauseAsync(entry.Job.Id);
            entry.IsPaused = true;
            StatusMessage = $"Job #{entry.Job.Id} paused. Processor load relieved.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Pausing job {JobId} failed.", entry.Job.Id);
            StatusMessage = "Pausing the job failed. See logs for details.";
        }
    }

    [RelayCommand]
    private async Task ResumeJobAsync(JobEntryViewModel? entry)
    {
        if (entry is null || !entry.CanResume)
        {
            return;
        }

        try
        {
            await _scanJobs.ResumeAsync(entry.Job.Id);
            entry.IsPaused = false;
            StatusMessage = $"Job #{entry.Job.Id} resumed.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Resuming job {JobId} failed.", entry.Job.Id);
            StatusMessage = "Resuming the job failed. See logs for details.";
        }
    }

    [RelayCommand]
    private async Task RetryJobAsync(JobEntryViewModel? entry)
    {
        if (entry is null || !entry.CanRetry)
        {
            return;
        }

        try
        {
            await _scanJobs.RetryAsync(entry.Job.Id);
            StatusMessage = $"Job #{entry.Job.Id} retried and queued.";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Retrying job {JobId} failed.", entry.Job.Id);
            StatusMessage = "Retrying the job failed. See logs for details.";
        }
    }

    [RelayCommand]
    public async Task ResumeInterruptedAsync()
    {
        try
        {
            var resumed = await _scanJobs.ResumeInterruptedJobsAsync();
            StatusMessage = resumed.Count > 0
                ? $"{resumed.Count} interrupted job(s) resumed and re-queued."
                : "No interrupted jobs found to resume.";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Resuming interrupted jobs failed.");
            StatusMessage = "Resuming interrupted jobs failed. See logs for details.";
        }
    }

    private void OnJobUpdated(object? sender, BackgroundJob job) =>
        _marshal(() => _ = RefreshAsync());

    private void OnScanProgressChanged(object? sender, ScanProgress progress) =>
        _marshal(() =>
        {
            // Progress carries no job id; update whichever job is currently running.
            var running = Entries.FirstOrDefault(entry => entry.Job.Status == BackgroundJobStatus.Running);
            running?.SetProgress(progress.FilesProcessed, progress.FilesTotal);
        });

    private void OnJobPausedStateChanged(object? sender, long jobId) =>
        _marshal(() =>
        {
            var entry = Entries.FirstOrDefault(entry => entry.Job.Id == jobId);
            if (entry is not null)
            {
                entry.IsPaused = _scanJobs.IsJobPaused(jobId);
            }
        });

    private static string ResolveName(BackgroundJob job, IReadOnlyDictionary<long, string> libraryNames) =>
        !job.LibraryId.HasValue
            ? "—" // Whole-application jobs have no library.
            : libraryNames.TryGetValue(job.LibraryId.Value, out var name)
                ? name
                : $"Library #{job.LibraryId}";

    public void Dispose()
    {
        _scanJobs.JobUpdated -= OnJobUpdated;
        _scanJobs.ScanProgressChanged -= OnScanProgressChanged;
        _scanJobs.JobPausedStateChanged -= OnJobPausedStateChanged;
        GC.SuppressFinalize(this);
    }
}

/// <summary>One displayable row of the job list.</summary>
public sealed class JobEntryViewModel(BackgroundJob job, string libraryName, bool isPaused = false) : ObservableObject
{
    private bool _isPaused = isPaused;

    /// <summary>The row's last known job snapshot.</summary>
    public BackgroundJob Job { get; private set; } = job;

    public string LibraryName { get; } = libraryName;

    public long Id => Job.Id;

    public string Kind => Job.Kind.ToString();

    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (SetProperty(ref _isPaused, value))
            {
                OnPropertyChanged(nameof(Status));
                OnPropertyChanged(nameof(CanPause));
                OnPropertyChanged(nameof(CanResume));
            }
        }
    }

    public string Status => IsPaused ? "Paused" : Job.Status.ToString();

    public bool CanCancel => Job.Status is BackgroundJobStatus.Queued or BackgroundJobStatus.Running;

    public bool CanPause => Job.Status == BackgroundJobStatus.Running && !IsPaused;

    public bool CanResume => Job.Status == BackgroundJobStatus.Running && IsPaused;

    public bool CanRetry => Job.Status is BackgroundJobStatus.Failed or BackgroundJobStatus.Cancelled;

    public int FilesProcessed => Job.FilesProcessed;

    public int FilesTotal => Job.FilesTotal;

    public int FilesRemaining => Math.Max(0, Job.FilesTotal - Job.FilesProcessed);

    public int ProgressPercent => Job.FilesTotal > 0 ? (int)Math.Clamp((double)Job.FilesProcessed / Job.FilesTotal * 100.0, 0, 100) : 0;

    public bool HasProgress => Job.FilesTotal > 0 && CanCancel;

    public string QueuedAtUtc => FormatTimestamp(Job.QueuedAtUtc);

    public string Duration
    {
        get
        {
            if (Job.StartedAtUtc is not { } started)
            {
                return "—";
            }

            var end = Job.FinishedAtUtc ?? DateTimeOffset.UtcNow;
            var elapsed = end - started;

            return elapsed.TotalMinutes >= 1
                ? $"{elapsed.TotalMinutes:F1} min"
                : $"{elapsed.TotalSeconds:F0} s";
        }
    }

    public string ProgressText =>
        CanCancel && Job.FilesTotal > 0
            ? $"{Job.FilesProcessed:N0} / {Job.FilesTotal:N0} ({FilesRemaining:N0} left · {ProgressPercent}%)"
            : (Job.Status == BackgroundJobStatus.Completed && Job.FilesTotal > 0 ? $"{Job.FilesTotal:N0} / {Job.FilesTotal:N0} (100%)" : "—");

    public string Error => Job.LastError ?? "—";

    /// <summary>Applies a newer snapshot of the same job.</summary>
    public void UpdateFrom(BackgroundJob updated)
    {
        if (updated.Id != Job.Id)
        {
            throw new InvalidOperationException("Cannot update from a different job.");
        }

        Job = updated;
        OnPropertyChanged(nameof(Job));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(FilesProcessed));
        OnPropertyChanged(nameof(FilesTotal));
        OnPropertyChanged(nameof(FilesRemaining));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(HasProgress));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(Duration));
        OnPropertyChanged(nameof(Error));
    }

    /// <summary>Live progress without touching the stored snapshot's status.</summary>
    public void SetProgress(int processed, int total)
    {
        Job = Job with { FilesProcessed = processed, FilesTotal = total };
        OnPropertyChanged(nameof(FilesProcessed));
        OnPropertyChanged(nameof(FilesTotal));
        OnPropertyChanged(nameof(FilesRemaining));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(HasProgress));
        OnPropertyChanged(nameof(ProgressText));
    }

    private static string FormatTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'");
}
