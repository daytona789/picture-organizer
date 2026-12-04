using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PictureOrganizer.Core.Abstractions;

namespace PictureOrganizer.App.ViewModels;

/// <summary>
/// Shared surface for review-card tiles (duplicate members, similar members): thumbnail,
/// name, folder, size, date. One implicit DataTemplate in App.xaml renders any subclass.
/// </summary>
public abstract class MediaTileCardViewModelBase
{
    private const string NotAvailable = "—";

    protected MediaTileCardViewModelBase(
        long mediaItemId,
        string fileName,
        string displayPath,
        string directoryPath,
        DateTimeOffset? dateTakenUtc,
        long fileSizeBytes,
        string? gridThumbnailRelativePath,
        string thumbnailCacheRoot)
    {
        MediaItemId = mediaItemId;
        FileName = fileName;
        FullPath = displayPath;
        Folder = directoryPath;
        DateTakenUtc = dateTakenUtc;
        FileSizeBytes = fileSizeBytes;
        GridThumbnailPath = gridThumbnailRelativePath is null
            ? null
            : Path.Combine(thumbnailCacheRoot, gridThumbnailRelativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    public long MediaItemId { get; }

    public string FileName { get; }

    public string FullPath { get; }

    public string Folder { get; }

    public DateTimeOffset? DateTakenUtc { get; }

    protected long FileSizeBytes { get; }

    public bool HasThumbnail => GridThumbnailPath is not null;

    public string? GridThumbnailPath { get; }

    public string SizeText => FormatBytes(FileSizeBytes);

    public string DateTakenText => DateTakenUtc?.ToString("yyyy-MM-dd HH:mm") ?? NotAvailable;

    public static string FormatBytes(long bytes)
    {
        return bytes switch
        {
            >= 1 << 30 => ((double)bytes / (1 << 30)).ToString("F1", CultureInfo.InvariantCulture) + " GB",
            >= 1 << 20 => ((double)bytes / (1 << 20)).ToString("F1", CultureInfo.InvariantCulture) + " MB",
            >= 1 << 10 => ((double)bytes / (1 << 10)).ToString("F1", CultureInfo.InvariantCulture) + " KB",
            _ => bytes.ToString("N0", CultureInfo.InvariantCulture) + " B"
        };
    }
}

/// <summary>
/// One duplicate member rendered as a review card.
/// Review-only by design (ADR 0013) — there is deliberately no delete action here.
/// </summary>
public sealed class DuplicateItemViewModel : MediaTileCardViewModelBase
{
    private readonly DuplicateItem _item;

    public DuplicateItemViewModel(DuplicateItem item, string thumbnailCacheRoot)
        : base(
            item.MediaItemId,
            item.FileName,
            item.DisplayPath,
            item.DirectoryPath,
            item.DateTakenUtc,
            item.FileSizeBytes,
            item.GridThumbnailRelativePath,
            thumbnailCacheRoot)
    {
        _item = item;
    }

    internal DuplicateItem Item => _item;
}

/// <summary>One group of byte-identical files presented for review.</summary>
public sealed class DuplicateGroupViewModel
{
    public DuplicateGroupViewModel(DuplicateGroup group, string thumbnailCacheRoot)
    {
        Group = group;
        Items = [.. group.Items.Select(item => new DuplicateItemViewModel(item, thumbnailCacheRoot))];
    }

    internal DuplicateGroup Group { get; }

    public IReadOnlyList<DuplicateItemViewModel> Items { get; }

    public int MemberCount => Items.Count;

    public string SizeEachText => DuplicateItemViewModel.FormatBytes(Group.FileSizeBytes);

    public string WastedText => DuplicateItemViewModel.FormatBytes(Group.WastedBytes);

    /// <summary>Short hash prefix for display; full hash stays in the catalog.</summary>
    public string ShaPrefix => Group.Sha256Hex[..Math.Min(12, Group.Sha256Hex.Length)].ToLowerInvariant();
}

/// <summary>
/// Exact-duplicate review (ADR 0013). Runs detection on demand with live progress and
/// cancellation; presents groups read-only. The app never deletes originals — resolving
/// a group stays a manual decision outside the app until the reviewed file-operations
/// milestone lands.
/// </summary>
public sealed partial class DuplicatesViewModel : ViewModelBase
{
    private readonly IDuplicateScanner _scanner;

    private readonly ILibraryRepository _librariesSource;

    private readonly string _thumbnailCacheRoot;

    private readonly ILogger<DuplicatesViewModel> _logger;

    private readonly Action<Action> _marshal;

    private CancellationTokenSource? _cancellation;

    public DuplicatesViewModel(
        IDuplicateScanner scanner,
        ILibraryRepository libraries,
        IApplicationPaths applicationPaths,
        ILogger<DuplicatesViewModel> logger,
        Action<Action>? uiMarshal = null) : base("Duplicates")
    {
        _scanner = scanner ?? throw new ArgumentNullException(nameof(scanner));
        _librariesSource = libraries ?? throw new ArgumentNullException(nameof(libraries));
        _thumbnailCacheRoot = applicationPaths.ThumbnailCacheDirectory;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _marshal = uiMarshal ?? (action => action());

        StartScanCommand = new AsyncRelayCommand(StartScanAsync, () => !IsScanning && SelectedLibrary is not null);
        CancelScanCommand = new RelayCommand(CancelScan, () => IsScanning);
    }

    public ObservableCollection<LibraryEntryViewModel> Libraries { get; } = [];

    public ObservableCollection<DuplicateGroupViewModel> Groups { get; } = [];

    public IAsyncRelayCommand StartScanCommand { get; }

    public IRelayCommand CancelScanCommand { get; }

    [ObservableProperty]
    private LibraryEntryViewModel? _selectedLibrary;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private int _progressExamined;

    [ObservableProperty]
    private int _progressTotal;

    [ObservableProperty]
    private string _statusMessage = "Choose a scanned library, then look for exact copies.";

    partial void OnIsScanningChanged(bool value)
    {
        StartScanCommand.NotifyCanExecuteChanged();
        CancelScanCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedLibraryChanged(LibraryEntryViewModel? value)
    {
        if (value is not null && !IsScanning)
        {
            StartScanCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Loads the library list; selects the first scanned library if any.</summary>
    public async Task LoadLibrariesAsync()
    {
        try
        {
            var all = await _librariesSource.GetAllAsync();
            ReplaceItems(Libraries, all.Select(library => new LibraryEntryViewModel(library, 0)));

            if (Libraries.Count == 0)
            {
                StatusMessage = "Add and scan a library on the Library page first.";
                return;
            }

            SelectedLibrary ??= Libraries[0];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load libraries for duplicate review.");
            StatusMessage = "Could not read libraries — see logs.";
        }
    }

    private async Task StartScanAsync()
    {
        if (SelectedLibrary is null || IsScanning)
        {
            return;
        }

        _cancellation = new CancellationTokenSource();
        IsScanning = true;
        // Progress<T> reports are posted asynchronously and can arrive after the scan
        // finishes (or is cancelled); never let them overwrite the terminal status.
        var runActive = true;
        _marshal(() =>
        {
            Groups.Clear();
            ProgressExamined = 0;
            ProgressTotal = 0;
        });
        StatusMessage = "Looking for size collisions…";

        try
        {
            var progress = new MarshaledProgress<DuplicateScanProgress>(report =>
            {
                if (!runActive)
                {
                    return;
                }

                ProgressExamined = report.FilesExamined;
                ProgressTotal = report.FilesToExamine;
                if (report.FilesToExamine > 0)
                {
                    StatusMessage = $"Checking copies… {report.FilesExamined:N0} / {report.FilesToExamine:N0} files hashed";
                }
            }, _marshal);

            var result = await _scanner.ScanAsync(SelectedLibrary.Library.Id, progress, _cancellation.Token);

            ReplaceGroups(result);
            var wasted = result.Groups.Sum(group => group.WastedBytes);
            // Terminal statuses go through the same marshaled queue as progress reports
            // (FIFO), so a late-queued progress callback can never clobber them.
            _marshal(() => StatusMessage = result.Groups.Count == 0
                ? "No exact duplicates found."
                : $"{result.Groups.Count:N0} duplicate group(s) · {DuplicateItemViewModel.FormatBytes(wasted)} recoverable · nothing was changed");
        }
        catch (OperationCanceledException)
        {
            _marshal(() => StatusMessage = "Duplicate scan cancelled. Cached hashes are kept for next time.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Duplicate scan failed for library {LibraryId}.", SelectedLibrary.Library.Id);
            _marshal(() => StatusMessage = "Duplicate scan failed — see logs.");
        }
        finally
        {
            runActive = false;
            IsScanning = false;
            _cancellation.Dispose();
            _cancellation = null;
        }
    }

    private void CancelScan()
    {
        _cancellation?.Cancel();
    }

    private void ReplaceGroups(DuplicateScanResult result)
    {
        var viewModels = result.Groups
            .Select(group => new DuplicateGroupViewModel(group, _thumbnailCacheRoot))
            .ToList();

        _marshal(() =>
        {
            Groups.Clear();
            foreach (var group in viewModels)
            {
                Groups.Add(group);
            }
        });
    }

    private static void ReplaceItems<T>(ObservableCollection<T> collection, IEnumerable<T> items)
    {
        collection.Clear();
        foreach (var item in items)
        {
            collection.Add(item);
        }
    }
}
