using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PictureOrganizer.App.Services;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;
using PictureOrganizer.Core.Scanning;
using PictureOrganizer.Infrastructure.Metadata;

namespace PictureOrganizer.App.ViewModels;

/// <summary>
/// Manage picture libraries: add folder roots and queue full scans.
/// Scans run through the persistent job system (see the Jobs page); user files are only read.
/// </summary>
public sealed partial class LibraryViewModel : ViewModelBase, IDisposable
{
    private readonly ILibraryRepository _libraries;
    private readonly IMediaItemRepository _mediaItems;
    private readonly IScanJobService _scanJobs;
    private readonly IFolderPickerService _folderPicker;
    private readonly ILogger<LibraryViewModel> _logger;
    private readonly ILocalVisionAssistant? _visionAssistant;
    private readonly Action<Action> _marshal;

    public LibraryViewModel(
        ILibraryRepository libraries,
        IMediaItemRepository mediaItems,
        IScanJobService scanJobs,
        IFolderPickerService folderPicker,
        ILogger<LibraryViewModel> logger,
        ILocalVisionAssistant? visionAssistant = null,
        Action<Action>? uiMarshal = null) : base("Library")
    {
        _libraries = libraries;
        _mediaItems = mediaItems;
        _scanJobs = scanJobs;
        _folderPicker = folderPicker;
        _logger = logger;
        _visionAssistant = visionAssistant;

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

        // Keep counts current as scans finish, even while this page is open.
        _scanJobs.JobUpdated += OnJobUpdated;
        _scanJobs.ScanProgressChanged += OnScanProgressChanged;
        _scanJobs.JobPausedStateChanged += OnJobPausedStateChanged;
    }

    public ObservableCollection<LibraryEntryViewModel> Libraries { get; } = [];

    [ObservableProperty]
    private bool _isAiConnected;

    [ObservableProperty]
    private string _aiStatusText = "LM Studio Offline";

    [ObservableProperty]
    private bool _isStartingAiServer;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(GenerateThumbnailsCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveLibraryCommand))]
    [NotifyCanExecuteChangedFor(nameof(RelocateLibraryCommand))]
    private LibraryEntryViewModel? _selectedLibrary;

    [ObservableProperty]
    private string _statusMessage = "Add a folder to begin building your catalog.";

    [ObservableProperty]
    private bool _isJobActive;

    [ObservableProperty]
    private long _activeJobId;

    [ObservableProperty]
    private string _activeJobTitle = string.Empty;

    [ObservableProperty]
    private int _activeJobProcessed;

    [ObservableProperty]
    private int _activeJobTotal;

    [ObservableProperty]
    private int _activeJobRemaining;

    [ObservableProperty]
    private int _activeJobPercent;

    [ObservableProperty]
    private bool _isActiveJobPaused;

    [ObservableProperty]
    private string _activeJobFile = string.Empty;

    /// <summary>Loads existing libraries. Safe to call again to refresh counts.</summary>
    public async Task LoadLibrariesAsync()
    {
        try
        {
            var all = await _libraries.GetAllAsync();
            var entries = new List<LibraryEntryViewModel>();

            foreach (var library in all)
            {
                entries.Add(new LibraryEntryViewModel(
                    library,
                    await _mediaItems.CountForLibraryAsync(library.Id)));
            }

            var selectedId = SelectedLibrary?.Library.Id;
            Libraries.Clear();
            foreach (var entry in entries)
            {
                Libraries.Add(entry);
            }

            SelectedLibrary =
                Libraries.FirstOrDefault(entry => entry.Library.Id == selectedId)
                ?? Libraries.FirstOrDefault();

            _ = RefreshAiStatusAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Loading libraries failed.");
            StatusMessage = "Reading the catalog failed. See logs for details.";
        }
    }

    [RelayCommand]
    private async Task AddLibraryAsync()
    {
        var pickedPath = _folderPicker.PickFolder("Choose a folder to catalog");
        if (string.IsNullOrWhiteSpace(pickedPath))
        {
            return; // User cancelled; not an error.
        }

        if (!Directory.Exists(pickedPath))
        {
            StatusMessage = $"The selected folder no longer exists: {pickedPath}";
            return;
        }

        var normalizedRootPath = CatalogPaths.Normalize(pickedPath);
        var existing = await _libraries.FindByNormalizedRootPathAsync(normalizedRootPath);
        if (existing is not null)
        {
            StatusMessage = $"That folder is already in your catalog as '{existing.Name}'.";
            return;
        }

        try
        {
            var name = Path.GetFileName(normalizedRootPath.TrimEnd(Path.DirectorySeparatorChar));
            var created = await _libraries.CreateAsync(new Library(
                Id: 0,
                Name: string.IsNullOrWhiteSpace(name) ? normalizedRootPath : name,
                RootPath: pickedPath,
                NormalizedRootPath: normalizedRootPath,
                CreatedAtUtc: DateTimeOffset.UtcNow));

            if (GooglePhotosSidecarReader.IsTakeoutDirectory(pickedPath))
            {
                StatusMessage = $"Added library '{created.Name}'. Google Photos Takeout detected: albums, capture timestamps, GPS, and people tags will be imported automatically.";
            }
            else
            {
                StatusMessage = $"Added library '{created.Name}'. Run a scan to index its files.";
            }
            await LoadLibrariesAsync();
            SelectedLibrary = Libraries.FirstOrDefault(entry => entry.Library.Id == created.Id);
        }
        catch (DuplicateEntityException)
        {
            StatusMessage = "That folder is already in your catalog.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Adding library for '{PickedPath}' failed.", pickedPath);
            StatusMessage = "Adding the folder failed. See logs for details.";
        }
    }

    [RelayCommand(CanExecute = nameof(CanRemoveLibrary))]
    private async Task RemoveLibraryAsync()
    {
        if (SelectedLibrary is null)
        {
            return;
        }

        var entry = SelectedLibrary;
        try
        {
            if (IsJobActive && ActiveJobId > 0)
            {
                await _scanJobs.CancelAsync(ActiveJobId);
            }

            await _libraries.DeleteAsync(entry.Library.Id);
            StatusMessage = $"'{entry.Name}' removed from catalog. Your photos on disk are untouched.";
            SelectedLibrary = null;
            await LoadLibrariesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Removing library '{LibraryName}' failed.", entry.Name);
            StatusMessage = $"Removing the library failed: {ex.Message}";
        }
    }

    private bool CanRemoveLibrary() => SelectedLibrary is not null;

    [RelayCommand(CanExecute = nameof(CanRelocateLibrary))]
    private async Task RelocateLibraryAsync()
    {
        if (SelectedLibrary is null)
        {
            return;
        }

        var entry = SelectedLibrary;
        var pickedPath = _folderPicker.PickFolder($"Choose new location for '{entry.Name}'");
        if (string.IsNullOrWhiteSpace(pickedPath))
        {
            return; // User cancelled
        }

        if (!Directory.Exists(pickedPath))
        {
            StatusMessage = $"The selected folder no longer exists: {pickedPath}";
            return;
        }

        var normalized = CatalogPaths.Normalize(pickedPath);
        var existing = await _libraries.FindByNormalizedRootPathAsync(normalized);
        if (existing is not null && existing.Id != entry.Library.Id)
        {
            StatusMessage = $"That folder is already registered as library '{existing.Name}'.";
            return;
        }

        try
        {
            await _libraries.UpdateRootPathAsync(entry.Library.Id, pickedPath);
            StatusMessage = $"Updated location for '{entry.Name}' to '{pickedPath}'. You can now scan the library.";
            await LoadLibrariesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Relocating library '{LibraryName}' to '{PickedPath}' failed.", entry.Name, pickedPath);
            StatusMessage = $"Relocating library failed: {ex.Message}";
        }
    }

    private bool CanRelocateLibrary() => SelectedLibrary is not null;

    [RelayCommand(CanExecute = nameof(CanScanSelected))]
    private async Task ScanSelectedAsync()
    {
        if (SelectedLibrary is null)
        {
            return;
        }

        var entry = SelectedLibrary;
        if (!Directory.Exists(entry.Library.RootPath))
        {
            StatusMessage = $"Cannot scan: folder not found on disk at '{entry.Library.RootPath}'. Please relocate the folder or check your drive connection.";
            return;
        }

        try
        {
            await _scanJobs.EnqueueScanAsync(entry.Library.Id);
            StatusMessage = $"Scan queued for '{entry.Name}'. Track progress on the Jobs page.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Queueing a scan of '{LibraryName}' failed.", entry.Name);
            StatusMessage = "Queueing the scan failed. See logs for details.";
        }
    }

    [RelayCommand(CanExecute = nameof(CanScanSelected))]
    private async Task GenerateThumbnailsAsync()
    {
        if (SelectedLibrary is null)
        {
            return;
        }

        var entry = SelectedLibrary;
        if (!Directory.Exists(entry.Library.RootPath))
        {
            StatusMessage = $"Cannot proceed: folder not found on disk at '{entry.Library.RootPath}'. Please relocate the folder or check your drive connection.";
            return;
        }

        try
        {
            await _scanJobs.EnqueueThumbnailGenerationAsync(entry.Library.Id);
            StatusMessage = $"Metadata + thumbnail build queued for '{entry.Name}'. Track progress on the Jobs page.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Queueing thumbnail generation for '{LibraryName}' failed.", entry.Name);
            StatusMessage = "Queueing the thumbnail build failed. See logs for details.";
        }
    }

    [RelayCommand(CanExecute = nameof(CanScanSelected))]
    private async Task IndexOcrAsync()
    {
        if (SelectedLibrary is null)
        {
            return;
        }

        var entry = SelectedLibrary;
        if (!Directory.Exists(entry.Library.RootPath))
        {
            StatusMessage = $"Cannot proceed: folder not found on disk at '{entry.Library.RootPath}'. Please relocate the folder or check your drive connection.";
            return;
        }

        try
        {
            await _scanJobs.EnqueueOcrAsync(entry.Library.Id);
            StatusMessage = $"OCR indexing queued for '{entry.Name}'. Track progress on the Jobs page.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Queueing OCR indexing for '{LibraryName}' failed.", entry.Name);
            StatusMessage = "Queueing the OCR indexing failed. See logs for details.";
        }
    }

    [RelayCommand]
    public async Task RefreshAiStatusAsync()
    {
        if (_visionAssistant is null)
        {
            IsAiConnected = false;
            AiStatusText = "LM Studio Offline";
            return;
        }

        try
        {
            var info = await Task.Run(() => _visionAssistant.Describe());
            if (!info.IsAvailable && info.ModelIds.Count > 0 && string.IsNullOrWhiteSpace(info.SelectedModelId))
            {
                var candidate = info.ModelIds.FirstOrDefault(m => !m.Contains("embed", StringComparison.OrdinalIgnoreCase)) ?? info.ModelIds[0];
                _visionAssistant.SelectModel(candidate);
                info = await Task.Run(() => _visionAssistant.Describe());
            }

            ApplyVisionInfo(info);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Checking LM Studio status failed.");
            IsAiConnected = false;
            AiStatusText = "LM Studio Offline";
        }
    }

    [RelayCommand]
    public async Task StartAiServerAsync()
    {
        if (_visionAssistant is null || IsStartingAiServer)
        {
            return;
        }

        IsStartingAiServer = true;
        AiStatusText = "Starting LM Studio…";
        StatusMessage = "Starting local LM Studio server on port 1234…";
        try
        {
            var info = await Task.Run(() => _visionAssistant.TryStartServerAsync());
            ApplyVisionInfo(info);
            StatusMessage = info.IsAvailable
                ? $"LM Studio connected ({info.SelectedModelId}). Ready for AI Vision Tagging!"
                : info.UnavailableReason ?? "LM Studio server started — please load a vision model in LM Studio.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Starting LM Studio server failed.");
            IsAiConnected = false;
            AiStatusText = "LM Studio Offline";
            StatusMessage = $"Could not start LM Studio server: {ex.Message}";
        }
        finally
        {
            IsStartingAiServer = false;
        }
    }

    private void ApplyVisionInfo(VisionServiceInfo info)
    {
        if (info.IsAvailable)
        {
            IsAiConnected = true;
            AiStatusText = $"AI Ready · {info.SelectedModelId}";
        }
        else if (info.ModelIds.Count > 0)
        {
            IsAiConnected = false;
            AiStatusText = "LM Studio · Select Model";
        }
        else
        {
            IsAiConnected = false;
            AiStatusText = "LM Studio Offline";
        }
    }

    [RelayCommand(CanExecute = nameof(CanScanSelected))]
    private async Task IndexVisionAsync()
    {
        if (SelectedLibrary is null)
        {
            return;
        }

        var entry = SelectedLibrary;
        if (!Directory.Exists(entry.Library.RootPath))
        {
            StatusMessage = $"Cannot proceed: folder not found on disk at '{entry.Library.RootPath}'. Please relocate the folder or check your drive connection.";
            return;
        }

        try
        {
            if (_visionAssistant is not null && !IsAiConnected)
            {
                StatusMessage = "Ensuring LM Studio vision server is running…";
                var info = await Task.Run(() => _visionAssistant.TryStartServerAsync());
                ApplyVisionInfo(info);
                if (!info.IsAvailable)
                {
                    StatusMessage = $"Cannot run AI Vision Tagging: {info.UnavailableReason}";
                    return;
                }
            }

            await _scanJobs.EnqueueVisionTaggingAsync(entry.Library.Id);
            StatusMessage = $"AI vision tagging queued for '{entry.Name}'. Track progress on the Jobs page.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Queueing AI vision tagging for '{LibraryName}' failed.", entry.Name);
            StatusMessage = "Queueing AI vision tagging failed. See logs for details.";
        }
    }

    [RelayCommand]
    private async Task PauseActiveJobAsync()
    {
        if (!IsJobActive || IsActiveJobPaused)
        {
            return;
        }

        try
        {
            await _scanJobs.PauseAsync(ActiveJobId);
            IsActiveJobPaused = true;
            StatusMessage = "Job paused. Click Resume to continue.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Pausing active job {JobId} failed.", ActiveJobId);
        }
    }

    [RelayCommand]
    private async Task ResumeActiveJobAsync()
    {
        if (!IsJobActive || !IsActiveJobPaused)
        {
            return;
        }

        try
        {
            await _scanJobs.ResumeAsync(ActiveJobId);
            IsActiveJobPaused = false;
            StatusMessage = "Job resumed.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Resuming active job {JobId} failed.", ActiveJobId);
        }
    }

    [RelayCommand]
    private async Task CancelActiveJobAsync()
    {
        if (!IsJobActive)
        {
            return;
        }

        try
        {
            await _scanJobs.CancelAsync(ActiveJobId);
            StatusMessage = "Cancelling active job…";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Cancelling active job {JobId} failed.", ActiveJobId);
        }
    }

    private void OnScanProgressChanged(object? sender, ScanProgress progress)
    {
        _marshal(() =>
        {
            if (IsJobActive)
            {
                ActiveJobProcessed = progress.FilesProcessed;
                ActiveJobTotal = progress.FilesTotal;
                ActiveJobRemaining = Math.Max(0, progress.FilesTotal - progress.FilesProcessed);
                ActiveJobPercent = progress.FilesTotal > 0
                    ? (int)Math.Clamp((double)progress.FilesProcessed / progress.FilesTotal * 100.0, 0, 100)
                    : 0;
                var path = progress.CurrentPath ?? string.Empty;
                ActiveJobFile = path.Contains(Path.DirectorySeparatorChar) || path.Contains(Path.AltDirectorySeparatorChar)
                    ? Path.GetFileName(path)
                    : path;
            }
        });
    }

    private void OnJobPausedStateChanged(object? sender, long jobId)
    {
        _marshal(() =>
        {
            if (IsJobActive && ActiveJobId == jobId)
            {
                IsActiveJobPaused = _scanJobs.IsJobPaused(jobId);
            }
        });
    }

    private void OnJobUpdated(object? sender, BackgroundJob job)
    {
        _marshal(async () =>
        {
            if (job.LibraryId is null)
            {
                return;
            }

            if (job.Status is BackgroundJobStatus.Running or BackgroundJobStatus.Queued)
            {
                if (SelectedLibrary?.Library.Id == job.LibraryId)
                {
                    IsJobActive = true;
                    ActiveJobId = job.Id;
                    IsActiveJobPaused = _scanJobs.IsJobPaused(job.Id);
                    ActiveJobTitle = job.Kind switch
                    {
                        BackgroundJobKind.Vision => "🤖 AI Vision Tagging",
                        BackgroundJobKind.Ocr => "Index Text (OCR)",
                        BackgroundJobKind.Thumbnails => "Building Thumbnails",
                        _ => "Scanning Library",
                    };
                    ActiveJobProcessed = job.FilesProcessed;
                    ActiveJobTotal = job.FilesTotal;
                    ActiveJobRemaining = Math.Max(0, job.FilesTotal - job.FilesProcessed);
                    ActiveJobPercent = job.FilesTotal > 0
                        ? (int)Math.Clamp((double)job.FilesProcessed / job.FilesTotal * 100.0, 0, 100)
                        : 0;
                }
            }
            else if (IsTerminal(job.Status))
            {
                if (ActiveJobId == job.Id)
                {
                    IsJobActive = false;
                    IsActiveJobPaused = false;
                }
            }

            if (!IsTerminal(job.Status))
            {
                return;
            }

            var entry = Libraries.FirstOrDefault(candidate => candidate.Library.Id == job.LibraryId);
            if (entry is null)
            {
                return;
            }

            try
            {
                entry.UpdateFileCount(await _mediaItems.CountForLibraryAsync(entry.Library.Id));
                var what = job.Kind switch
                {
                    BackgroundJobKind.Scan => "Scan",
                    BackgroundJobKind.Thumbnails => "Thumbnail build",
                    BackgroundJobKind.Ocr => "OCR indexing",
                    BackgroundJobKind.Vision => "AI vision tagging",
                    _ => job.Kind.ToString(),
                };

                StatusMessage = job.Status switch
                {
                    BackgroundJobStatus.Completed => $"{what} of '{entry.Name}' finished.",
                    BackgroundJobStatus.Failed => $"{what} of '{entry.Name}' failed: {job.LastError}",
                    BackgroundJobStatus.Cancelled => $"{what} of '{entry.Name}' was cancelled.",
                    _ => StatusMessage,
                };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Refreshing library '{LibraryName}' after a job failed.", entry.Name);
            }
        });
    }

    private static bool IsTerminal(BackgroundJobStatus status) =>
        status is BackgroundJobStatus.Completed or BackgroundJobStatus.Failed or BackgroundJobStatus.Cancelled;

    private bool CanScanSelected() => SelectedLibrary is not null;

    public void Dispose()
    {
        _scanJobs.JobUpdated -= OnJobUpdated;
        _scanJobs.ScanProgressChanged -= OnScanProgressChanged;
        _scanJobs.JobPausedStateChanged -= OnJobPausedStateChanged;
    }
}

/// <summary>A library row with its current file count.</summary>
public sealed partial class LibraryEntryViewModel : ObservableObject
{
    public LibraryEntryViewModel(Library library, int fileCount)
    {
        Library = library;
        _fileCount = fileCount;
    }

    public Library Library { get; }

    public string Name => Library.Name;

    public string RootPath => Library.RootPath;

    [ObservableProperty]
    private int _fileCount;

    public bool IsTakeout => GooglePhotosSidecarReader.IsTakeoutDirectory(Library.RootPath);
    public bool ExistsOnDisk => Directory.Exists(Library.RootPath);

    /// <summary>Refreshes the displayed count after scans finish.</summary>
    public void UpdateFileCount(int count) => FileCount = count;
}
