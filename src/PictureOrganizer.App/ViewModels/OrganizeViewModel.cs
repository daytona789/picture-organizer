using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PictureOrganizer.App.Services;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Catalog;
using PictureOrganizer.Core.Entities;

namespace PictureOrganizer.App.ViewModels;

public enum OrganizeSourceKind
{
    Library,
    Album,
    EntireCatalog,
}

/// <summary>Outcome filter applied to the journal list; <see cref="All"/> disables filtering (ADR 0055).</summary>
public enum JournalOutcomeFilter
{
    All,
    Copied,
    ConflictCopied,
    Failed,
}

/// <summary>Display label paired with a journal outcome filter for the results ComboBox.</summary>
public sealed record JournalOutcomeFilterOption(string Label, JournalOutcomeFilter Value);

/// <summary>
/// Controls the non-destructive file organizer & exporter workflow (ADR 0031).
/// </summary>
public sealed partial class OrganizeViewModel : ViewModelBase
{
    public const int JournalPageSize = 25;

    private const int VerificationDetailLimit = 8;

    private readonly IFileOrganizerService _fileOrganizer;
    private readonly ILibraryRepository _libraries;
    private readonly IAlbumRepository _albums;
    private readonly IFileOperationRepository _fileOperations;
    private readonly IFileOperationJournalService _journalService;
    private readonly IFolderPickerService _folderPicker;
    private readonly IShellService _shell;
    private readonly IClipboardService _clipboard;
    private readonly ILogger<OrganizeViewModel> _logger;
    private readonly Action<Action> _marshal;

    private CancellationTokenSource? _activeCts;

    public OrganizeViewModel(
        IFileOrganizerService fileOrganizer,
        ILibraryRepository libraries,
        IAlbumRepository albums,
        IFileOperationRepository fileOperations,
        IFileOperationJournalService journalService,
        IFolderPickerService folderPicker,
        IShellService shell,
        IClipboardService clipboard,
        ILogger<OrganizeViewModel> logger,
        Action<Action>? uiMarshal = null)
        : base("Organize & Export")
    {
        _fileOrganizer = fileOrganizer ?? throw new ArgumentNullException(nameof(fileOrganizer));
        _libraries = libraries ?? throw new ArgumentNullException(nameof(libraries));
        _albums = albums ?? throw new ArgumentNullException(nameof(albums));
        _fileOperations = fileOperations ?? throw new ArgumentNullException(nameof(fileOperations));
        _journalService = journalService ?? throw new ArgumentNullException(nameof(journalService));
        _folderPicker = folderPicker ?? throw new ArgumentNullException(nameof(folderPicker));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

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
    }

    public ObservableCollection<LibraryOptionViewModel> LibraryOptions { get; } = [];

    public ObservableCollection<AlbumOptionViewModel> AlbumOptions { get; } = [];

    public ObservableCollection<OrganizePlanItem> SamplePlanItems { get; } = [];

    /// <summary>Persisted, append-only journal of copy attempts, newest first (ADR 0049).</summary>
    public ObservableCollection<FileOperation> RecentOperations { get; } = [];

    [ObservableProperty]
    private OrganizeSourceKind _selectedSourceKind = OrganizeSourceKind.Library;

    [ObservableProperty]
    private LibraryOptionViewModel? _selectedLibraryOption;

    [ObservableProperty]
    private AlbumOptionViewModel? _selectedAlbumOption;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartOrganizeCommand))]
    private string _destinationPath = string.Empty;

    [ObservableProperty]
    private OrganizeFolderStructure _selectedStructure = OrganizeFolderStructure.YearSlashYearMonth;

    [ObservableProperty]
    private OrganizeFileNameFormat _selectedNaming = OrganizeFileNameFormat.Original;

    [ObservableProperty]
    private bool _addAsNewLibrary = true;

    [ObservableProperty]
    private OrganizePlan? _currentPlan;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportJournalCommand))]
    [NotifyCanExecuteChangedFor(nameof(VerifyJournalCommand))]
    private bool _isPreviewing;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportJournalCommand))]
    [NotifyCanExecuteChangedFor(nameof(VerifyJournalCommand))]
    private bool _isOrganizing;

    [ObservableProperty]
    private int _progressFilesProcessed;

    [ObservableProperty]
    private int _progressFilesTotal;

    [ObservableProperty]
    private long _progressBytesCopied;

    [ObservableProperty]
    private long _progressBytesTotal;

    [ObservableProperty]
    private string _currentCopyingFile = string.Empty;

    [ObservableProperty]
    private string _statusMessage = "Select source photos and a destination folder to begin.";

    [ObservableProperty]
    private string? _lastCompletionSummary;

    [ObservableProperty]
    private bool _showCompletionNotice;

    [ObservableProperty]
    private bool _hasRecentOperations;

    /// <summary>The journal row the row actions apply to (ADR 0054).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RevealSelectedOperationCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopySelectedOperationPathsCommand))]
    private FileOperation? _selectedOperation;

    /// <summary>Total journal rows; drives the retention controls (ADR 0052).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportJournalCommand))]
    [NotifyCanExecuteChangedFor(nameof(VerifyJournalCommand))]
    private int _journalEntryCount;

    public bool HasJournalEntries => JournalEntryCount > 0;

    partial void OnJournalEntryCountChanged(int value) => OnPropertyChanged(nameof(HasJournalEntries));

    /// <summary>True once the user ran a verification sweep; the card then shows its summary.</summary>
    [ObservableProperty]
    private bool _hasJournalVerification;

    [ObservableProperty]
    private string? _journalVerificationHeadline;

    [ObservableProperty]
    private string? _journalVerificationDetail;

    /// <summary>Outcome filter for the journal list; <see cref="JournalOutcomeFilter.All"/> shows everything.</summary>
    [ObservableProperty]
    private JournalOutcomeFilter _selectedOutcomeFilter = JournalOutcomeFilter.All;

    /// <summary>Zero-based index of the displayed journal page (ADR 0055).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviousJournalPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextJournalPageCommand))]
    private int _currentPage;

    /// <summary>Rows matching the active filter across all pages, not just the visible page.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviousJournalPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextJournalPageCommand))]
    private int _filteredOperationCount;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviousJournalPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextJournalPageCommand))]
    private bool _isJournalLoading;

    /// <summary>Completion of the last filter-driven load, so callers and tests can await it.</summary>
    public Task JournalLoad { get; private set; } = Task.CompletedTask;

    public IReadOnlyList<JournalOutcomeFilterOption> OutcomeFilterOptions { get; } =
    [
        new("All results", JournalOutcomeFilter.All),
        new("Copied", JournalOutcomeFilter.Copied),
        new("Conflict copied", JournalOutcomeFilter.ConflictCopied),
        new("Failed", JournalOutcomeFilter.Failed),
    ];

    /// <summary>Human-readable position of the visible page, e.g. "26–50 of 130 · page 2 of 6".</summary>
    public string JournalPageSummary
    {
        get
        {
            if (FilteredOperationCount == 0)
            {
                return "No entries match this filter.";
            }

            var first = (CurrentPage * JournalPageSize) + 1;
            var last = Math.Min(FilteredOperationCount, first + Math.Max(0, RecentOperations.Count - 1));
            var pages = (FilteredOperationCount + JournalPageSize - 1) / JournalPageSize;
            return $"{first:N0}–{last:N0} of {FilteredOperationCount:N0} · page {CurrentPage + 1:N0} of {pages:N0}";
        }
    }

    partial void OnCurrentPageChanged(int value) => OnPropertyChanged(nameof(JournalPageSummary));

    partial void OnFilteredOperationCountChanged(int value)
    {
        OnPropertyChanged(nameof(JournalPageSummary));
        OnPropertyChanged(nameof(EmptyJournalMessage));
    }

    /// <summary>Empty-state text that says whether the journal is empty or just filtered to nothing.</summary>
    public string EmptyJournalMessage => SelectedOutcomeFilter == JournalOutcomeFilter.All
        ? "No operations recorded yet."
        : "No entries match this filter.";

    partial void OnSelectedOutcomeFilterChanged(JournalOutcomeFilter value)
    {
        // Filtering always restarts at the newest page; the load itself is tracked in JournalLoad so
        // a caller can await it without the setter blocking the UI.
        CurrentPage = 0;
        OnPropertyChanged(nameof(EmptyJournalMessage));
        JournalLoad = ReloadJournalAsync();
    }

    public bool HasPlan => CurrentPlan is not null;

    public bool IsSourceLibrary => SelectedSourceKind == OrganizeSourceKind.Library;

    public bool IsSourceAlbum => SelectedSourceKind == OrganizeSourceKind.Album;

    public bool IsSourceCatalog => SelectedSourceKind == OrganizeSourceKind.EntireCatalog;

    public IReadOnlyList<OrganizeFolderStructure> AvailableStructures { get; } =
    [
        OrganizeFolderStructure.YearSlashYearMonth,
        OrganizeFolderStructure.YearSlashMonth,
        OrganizeFolderStructure.YearMonthDay,
        OrganizeFolderStructure.YearOnly,
        OrganizeFolderStructure.AlbumOrSourceName,
        OrganizeFolderStructure.Flat,
    ];

    public IReadOnlyList<OrganizeFileNameFormat> AvailableNamings { get; } =
    [
        OrganizeFileNameFormat.Original,
        OrganizeFileNameFormat.DatePrefixed,
        OrganizeFileNameFormat.DateTimePrefixed,
    ];

    public async Task InitializeAsync()
    {
        try
        {
            var libs = await _libraries.GetAllAsync();
            LibraryOptions.Clear();
            foreach (var lib in libs)
            {
                LibraryOptions.Add(new LibraryOptionViewModel(lib.Id, lib.Name, lib.RootPath));
            }

            SelectedLibraryOption ??= LibraryOptions.FirstOrDefault();

            var albums = await _albums.GetAllSummariesAsync();
            AlbumOptions.Clear();
            foreach (var a in albums)
            {
                AlbumOptions.Add(new AlbumOptionViewModel(a.Id, a.Name, a.IsSmart, a.ItemCount));
            }

            SelectedAlbumOption ??= AlbumOptions.FirstOrDefault();

            await RefreshJournalAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load libraries or albums for organize page.");
            StatusMessage = "Could not load libraries or albums.";
        }
    }

    public void SelectLibrary(long libraryId)
    {
        SelectedSourceKind = OrganizeSourceKind.Library;
        SelectedLibraryOption = LibraryOptions.FirstOrDefault(l => l.Id == libraryId);
    }

    public void SelectAlbum(long albumId)
    {
        SelectedSourceKind = OrganizeSourceKind.Album;
        SelectedAlbumOption = AlbumOptions.FirstOrDefault(a => a.Id == albumId);
    }

    partial void OnSelectedSourceKindChanged(OrganizeSourceKind value)
    {
        OnPropertyChanged(nameof(IsSourceLibrary));
        OnPropertyChanged(nameof(IsSourceAlbum));
        OnPropertyChanged(nameof(IsSourceCatalog));
        CurrentPlan = null;
        OnPropertyChanged(nameof(HasPlan));
        SamplePlanItems.Clear();
    }

    [RelayCommand]
    private void SelectSourceKind(OrganizeSourceKind kind)
    {
        SelectedSourceKind = kind;
    }

    [RelayCommand]
    private void PickDestinationFolder()
    {
        var picked = _folderPicker.PickFolder("Select Target Folder for Organized Photos");
        if (!string.IsNullOrWhiteSpace(picked))
        {
            DestinationPath = picked;
            CurrentPlan = null;
            OnPropertyChanged(nameof(HasPlan));
            SamplePlanItems.Clear();
            StatusMessage = $"Destination set to '{picked}'. Click Preview to verify.";
        }
    }

    [RelayCommand(CanExecute = nameof(CanPreview))]
    private async Task PreviewAsync()
    {
        if (string.IsNullOrWhiteSpace(DestinationPath))
        {
            StatusMessage = "Please select a destination folder.";
            return;
        }

        var request = BuildRequest();
        IsPreviewing = true;
        StatusMessage = "Analyzing photos and simulating folder paths…";

        try
        {
            var plan = await _fileOrganizer.CreatePlanAsync(request);
            CurrentPlan = plan;
            OnPropertyChanged(nameof(HasPlan));

            SamplePlanItems.Clear();
            foreach (var item in plan.SampleItems)
            {
                SamplePlanItems.Add(item);
            }

            StatusMessage = $"Plan ready: {plan.TotalFiles:N0} photos ({FormatBytes(plan.TotalBytes)}). {plan.IdenticalFiles:N0} already at destination, {plan.Conflicts:N0} conflicts renamed.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Preview plan generation failed.");
            StatusMessage = $"Preview failed: {ex.Message}";
        }
        finally
        {
            IsPreviewing = false;
        }
    }

    private bool CanPreview() => !string.IsNullOrWhiteSpace(DestinationPath) && !IsOrganizing && !IsPreviewing;

    [RelayCommand(CanExecute = nameof(CanStartOrganize))]
    private async Task StartOrganizeAsync()
    {
        if (string.IsNullOrWhiteSpace(DestinationPath))
        {
            StatusMessage = "Please select a destination folder.";
            return;
        }

        var request = BuildRequest();
        _activeCts = new CancellationTokenSource();

        IsOrganizing = true;
        ShowCompletionNotice = false;
        ProgressFilesProcessed = 0;
        ProgressFilesTotal = 0;
        ProgressBytesCopied = 0;
        ProgressBytesTotal = 0;
        StatusMessage = "Copying files safely to organized folders…";

        var progress = new Progress<OrganizeProgress>(p =>
        {
            _marshal(() =>
            {
                ProgressFilesProcessed = p.FilesProcessed;
                ProgressFilesTotal = p.FilesTotal;
                ProgressBytesCopied = p.BytesCopied;
                ProgressBytesTotal = p.BytesTotal;
                CurrentCopyingFile = p.CurrentFile;
            });
        });

        try
        {
            var result = await _fileOrganizer.ExecuteAsync(request, progress, _activeCts.Token);

            if (result.Succeeded)
            {
                LastCompletionSummary = $"Successfully organized {result.FilesCopied:N0} photos ({FormatBytes(result.BytesCopied)}). {result.FilesSkipped:N0} skipped (already present), {result.ConflictsResolved:N0} conflicts renamed.";
                StatusMessage = LastCompletionSummary;
                ShowCompletionNotice = true;

                // Optionally add the organized folder as a new library
                if (AddAsNewLibrary && Directory.Exists(request.DestinationRoot))
                {
                    await TryRegisterDestinationAsLibraryAsync(request.DestinationRoot);
                }
            }
            else
            {
                StatusMessage = $"Organization stopped: {result.Error}";
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Organization was cancelled by user.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "File organization execution failed.");
            StatusMessage = $"Organization failed: {ex.Message}";
        }
        finally
        {
            IsOrganizing = false;
            _activeCts?.Dispose();
            _activeCts = null;

            // The run may have produced journal rows even when it failed or was cancelled.
            await RefreshJournalAsync();
        }
    }

    private bool CanStartOrganize() => !string.IsNullOrWhiteSpace(DestinationPath) && !IsOrganizing && !IsPreviewing;

    [RelayCommand]
    private void Cancel()
    {
        StatusMessage = "Cancelling organization…";
        _activeCts?.Cancel();
    }

    [RelayCommand]
    private void OpenDestination()
    {
        if (!string.IsNullOrWhiteSpace(DestinationPath) && Directory.Exists(DestinationPath))
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", DestinationPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not open destination folder '{Path}'", DestinationPath);
            }
        }
    }

    /// <summary>Resets to the newest page and reloads after a run, a clear, or the initial load.</summary>
    private async Task RefreshJournalAsync()
    {
        CurrentPage = 0;
        await ReloadJournalAsync();
    }

    /// <summary>Loads the visible page plus the counts behind paging and the retention controls (ADR 0055).</summary>
    private async Task ReloadJournalAsync()
    {
        // A verification sweep describes the journal as it was, and paging hides the selected row,
        // so every load invalidates both.
        HasJournalVerification = false;
        JournalVerificationHeadline = null;
        JournalVerificationDetail = null;
        SelectedOperation = null;
        IsJournalLoading = true;

        try
        {
            var page = await _fileOperations.GetPageAsync(
                CurrentPage * JournalPageSize,
                JournalPageSize,
                MapOutcomeFilter(SelectedOutcomeFilter));

            RecentOperations.Clear();
            foreach (var operation in page.Items)
            {
                RecentOperations.Add(operation);
            }

            FilteredOperationCount = page.TotalCount;
            HasRecentOperations = RecentOperations.Count > 0;
            OnPropertyChanged(nameof(JournalPageSummary));
            VerifyJournalCommand.NotifyCanExecuteChanged();

            // A clear or a narrowed filter can strand the index past the last page.
            var lastPage = page.TotalCount == 0 ? 0 : (page.TotalCount - 1) / JournalPageSize;
            if (CurrentPage > lastPage)
            {
                CurrentPage = lastPage;
                IsJournalLoading = false;
                await ReloadJournalAsync();
                return;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load the organizer journal page.");
            HasRecentOperations = RecentOperations.Count > 0;
        }
        finally
        {
            IsJournalLoading = false;
        }

        try
        {
            JournalEntryCount = await _journalService.CountAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not count organizer journal rows.");
            JournalEntryCount = FilteredOperationCount; // Best available fallback; the page stays usable.
        }
    }

    /// <summary>Maps the UI filter onto the repository query; <see cref="JournalOutcomeFilter.All"/> means no filter.</summary>
    private static FileOperationOutcome? MapOutcomeFilter(JournalOutcomeFilter filter) => filter switch
    {
        JournalOutcomeFilter.Copied => FileOperationOutcome.Copied,
        JournalOutcomeFilter.ConflictCopied => FileOperationOutcome.ConflictCopied,
        JournalOutcomeFilter.Failed => FileOperationOutcome.Failed,
        _ => null,
    };

    private bool CanManageJournal() => JournalEntryCount > 0 && !IsOrganizing && !IsPreviewing;

    private bool CanGoToPreviousJournalPage() => CurrentPage > 0 && !IsJournalLoading;

    /// <summary>Steps one page towards the newest entries; page zero is the newest page.</summary>
    [RelayCommand(CanExecute = nameof(CanGoToPreviousJournalPage))]
    private async Task PreviousJournalPageAsync()
    {
        CurrentPage--;
        await ReloadJournalAsync();
    }

    private bool CanGoToNextJournalPage() =>
        !IsJournalLoading && (CurrentPage + 1) * JournalPageSize < FilteredOperationCount;

    [RelayCommand(CanExecute = nameof(CanGoToNextJournalPage))]
    private async Task NextJournalPageAsync()
    {
        CurrentPage++;
        await ReloadJournalAsync();
    }

    /// <summary>
    /// Re-checks the rows currently listed against the file system without modifying anything
    /// (ADR 0056), so the sweep follows the active filter and page.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanVerifyJournal))]
    private async Task VerifyJournalAsync()
    {
        var operationIds = RecentOperations.Select(operation => operation.Id).ToList();
        if (operationIds.Count == 0)
        {
            return;
        }

        try
        {
            var result = await _journalService.VerifyAsync(operationIds);
            JournalVerificationHeadline =
                $"Checked {result.Checked:N0} row(s) shown: " +
                $"{result.SizeMatches:N0} size match(es), " +
                $"{result.SizeDiffers:N0} size differ(s), " +
                $"{result.Missing:N0} missing, " +
                $"{result.Unreadable:N0} unreadable, " +
                $"{result.NotCopied:N0} not copied.";
            JournalVerificationDetail = FormatVerificationDetail(result);
            HasJournalVerification = true;
            StatusMessage = JournalVerificationHeadline;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Journal verification failed.");
            HasJournalVerification = false;
            JournalVerificationHeadline = null;
            JournalVerificationDetail = null;
            StatusMessage = $"Journal verification failed: {ex.Message}";
        }
    }

    /// <summary>Verifying needs visible rows: an empty filtered page has nothing to check.</summary>
    private bool CanVerifyJournal() => RecentOperations.Count > 0 && !IsOrganizing && !IsPreviewing;

    private static string FormatVerificationDetail(JournalVerificationResult result)
    {
        if (result.Checked == 0)
        {
            return "No journal rows to check.";
        }

        var findings = result.Rows
            .Where(row => row.Status is JournalVerificationStatus.Missing
                or JournalVerificationStatus.SizeDiffers
                or JournalVerificationStatus.Unreadable)
            .ToList();

        if (findings.Count == 0)
        {
            return "No missing, changed, or unreadable destinations among the rows checked (size check only; not a byte-for-byte hash).";
        }

        var lines = findings
            .Take(VerificationDetailLimit)
            .Select(row => row.Status switch
            {
                JournalVerificationStatus.Missing => $"Missing: {row.DestinationPath}",
                JournalVerificationStatus.SizeDiffers => $"Size differs ({FormatBytes(row.CurrentSizeBytes ?? 0)} now): {row.DestinationPath}",
                JournalVerificationStatus.Unreadable => $"Unreadable: {row.DestinationPath}",
                _ => row.DestinationPath ?? string.Empty,
            })
            .ToList();

        if (findings.Count > VerificationDetailLimit)
        {
            lines.Add($"… and {findings.Count - VerificationDetailLimit:N0} more.");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private bool CanActOnSelectedOperation() => SelectedOperation is not null;

    /// <summary>
    /// Shows the copied file in Explorer, degrading to its folder when the file is gone (ADR 0054).
    /// Read-only: nothing on disk is created, repaired, or deleted.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanActOnSelectedOperation))]
    private void RevealSelectedOperation()
    {
        if (SelectedOperation is not { } operation)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(operation.DestinationPath))
        {
            StatusMessage = "That entry records a copy attempt that never wrote a file.";
            return;
        }

        var fileName = Path.GetFileName(operation.DestinationPath);
        StatusMessage = _shell.RevealFile(operation.DestinationPath) switch
        {
            RevealOutcome.FileSelected => $"Opened the folder containing '{fileName}'.",
            RevealOutcome.FolderOpened => $"'{fileName}' is no longer there; opened its folder instead.",
            _ => $"Could not open '{fileName}' in File Explorer.",
        };
    }

    /// <summary>Copies the recorded paths so they can be pasted elsewhere (ADR 0054).</summary>
    [RelayCommand(CanExecute = nameof(CanActOnSelectedOperation))]
    private void CopySelectedOperationPaths()
    {
        if (SelectedOperation is not { } operation)
        {
            return;
        }

        var text = string.Join(
            Environment.NewLine,
            $"Source: {operation.SourcePath}",
            $"Destination: {operation.DestinationPath ?? "(none: the copy never completed)"}",
            $"Occurred: {operation.OccurredAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}",
            $"Outcome: {operation.Outcome}");

        StatusMessage = _clipboard.TryCopy(text)
            ? "Copied the recorded paths to the clipboard."
            : "Could not copy to the clipboard; another application is holding it.";
    }

    /// <summary>Writes the whole journal to a new CSV in the exports directory (ADR 0052).</summary>
    [RelayCommand(CanExecute = nameof(CanManageJournal))]
    private async Task ExportJournalAsync()
    {
        try
        {
            var result = await _journalService.ExportCsvAsync();
            StatusMessage = result.Succeeded && result.FilePath is not null
                ? $"✓ Exported {result.ItemCount:N0} journal row(s) to '{Path.GetFileName(result.FilePath)}'."
                : $"Journal export failed: {result.Error}";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Journal export failed.");
            StatusMessage = $"Journal export failed: {ex.Message}";
        }
    }

    /// <summary>
    /// Clears every journal row. Only called after the view confirmed with the user; copied files,
    /// originals, and catalog rows are untouched (ADR 0052).
    /// </summary>
    public async Task ClearJournalAsync()
    {
        if (!CanManageJournal())
        {
            return;
        }

        try
        {
            var removed = await _journalService.ClearAsync();
            await RefreshJournalAsync();
            StatusMessage = $"Cleared {removed:N0} journal row(s). Copied files and originals are untouched.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Clearing the organizer journal failed.");
            StatusMessage = $"Could not clear the journal: {ex.Message}";
        }
    }

    private OrganizeRequest BuildRequest()
    {
        long? libId = SelectedSourceKind == OrganizeSourceKind.Library ? SelectedLibraryOption?.Id : null;
        long? albumId = SelectedSourceKind == OrganizeSourceKind.Album ? SelectedAlbumOption?.Id : null;

        string? customFolderName = SelectedSourceKind switch
        {
            OrganizeSourceKind.Album => SelectedAlbumOption?.Name,
            OrganizeSourceKind.Library => SelectedLibraryOption?.Name,
            _ => null,
        };

        return new OrganizeRequest(
            DestinationPath,
            SelectedStructure,
            SelectedNaming,
            libId,
            albumId,
            customFolderName);
    }

    private async Task TryRegisterDestinationAsLibraryAsync(string rootPath)
    {
        try
        {
            var normalized = CatalogPaths.Normalize(rootPath);
            var existing = await _libraries.FindByNormalizedRootPathAsync(normalized);
            if (existing is null)
            {
                var folderName = Path.GetFileName(normalized.TrimEnd(Path.DirectorySeparatorChar));
                var name = string.IsNullOrWhiteSpace(folderName) ? "Organized Photos" : folderName;
                await _libraries.CreateAsync(new Library(0, name, rootPath, normalized, DateTimeOffset.UtcNow));
                StatusMessage += " Added destination folder as a new library in Picture Organizer.";
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not register destination folder as library.");
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024 * 1024 * 1024)
        {
            return $"{(double)bytes / (1024 * 1024 * 1024):F2} GB";
        }

        if (bytes >= 1024 * 1024)
        {
            return $"{(double)bytes / (1024 * 1024):F1} MB";
        }

        if (bytes >= 1024)
        {
            return $"{(double)bytes / 1024:F0} KB";
        }

        return $"{bytes} bytes";
    }
}

public sealed record LibraryOptionViewModel(long Id, string Name, string RootPath)
{
    public string DisplayText => $"{Name} ({RootPath})";
}

public sealed record AlbumOptionViewModel(long Id, string Name, bool IsSmart, int ItemCount)
{
    public string DisplayText => IsSmart ? $"⚡ {Name} ({ItemCount} photos)" : $"{Name} ({ItemCount} photos)";
}
