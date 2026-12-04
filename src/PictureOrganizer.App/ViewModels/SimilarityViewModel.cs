using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PictureOrganizer.Core.Abstractions;

namespace PictureOrganizer.App.ViewModels;

/// <summary>One visually similar picture rendered as a review card (ADR 0014).</summary>
public sealed class SimilarItemViewModel : MediaTileCardViewModelBase
{
    private readonly SimilarityItem _item;

    public SimilarItemViewModel(SimilarityItem item, string thumbnailCacheRoot)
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

    /// <summary>e.g. "4000 × 3000"; em-dash when metadata is absent.</summary>
    public string ResolutionText => _item.PixelCount is null
        ? "—"
        : FormattableString.Invariant($"{_item.WidthPx:N0} × {_item.HeightPx:N0}");

    /// <summary>True when this is the largest member — the usual keeper candidate.</summary>
    public bool IsLargest { get; internal set; }
}

/// <summary>One cluster of visually similar pictures presented for review.</summary>
public sealed class SimilarGroupViewModel
{
    public SimilarGroupViewModel(SimilarityGroup group, string thumbnailCacheRoot)
    {
        Group = group;
        var ordered = group.Items.ToList();
        Items = [.. ordered.Select(item => new SimilarItemViewModel(item, thumbnailCacheRoot))];
        if (Items.Count > 0)
        {
            Items[0].IsLargest = true; // Members arrive best-first (largest pixel count).
        }
    }

    internal SimilarityGroup Group { get; }

    public IReadOnlyList<SimilarItemViewModel> Items { get; }

    public int MemberCount => Items.Count;

    /// <summary>Pixel size of the largest member, for the group header.</summary>
    public string LargestResolutionText => Items[0].ResolutionText;

    public string RedundantText => MediaTileCardViewModelBase.FormatBytes(Group.RedundantBytes);
}

/// <summary>
/// Visual-similarity review (ADR 0014): versioned dHash clustering at a user-chosen
/// strictness, run on demand with live progress and cancellation. Review-only — the app
/// never deletes originals; keep/discard decisions stay with the user.
/// </summary>
public sealed partial class SimilarityViewModel : ViewModelBase
{
    private readonly ISimilarityScanner _scanner;

    private readonly ILibraryRepository _librariesSource;

    private readonly string _thumbnailCacheRoot;

    private readonly ILogger<SimilarityViewModel> _logger;

    private readonly Action<Action> _marshal;

    private CancellationTokenSource? _cancellation;

    public SimilarityViewModel(
        ISimilarityScanner scanner,
        ILibraryRepository libraries,
        IApplicationPaths applicationPaths,
        ILogger<SimilarityViewModel> logger,
        Action<Action>? uiMarshal = null) : base("Similar")
    {
        _scanner = scanner ?? throw new ArgumentNullException(nameof(scanner));
        _librariesSource = libraries ?? throw new ArgumentNullException(nameof(libraries));
        _thumbnailCacheRoot = applicationPaths.ThumbnailCacheDirectory;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _marshal = uiMarshal ?? (action => action());

        StartScanCommand = new AsyncRelayCommand(StartScanAsync, () => !IsScanning && SelectedLibrary is not null);
        CancelScanCommand = new RelayCommand(CancelScan, () => IsScanning);

        SelectedThreshold = ThresholdChoices[1]; // Balanced is the sane default.
    }

    public ObservableCollection<LibraryEntryViewModel> Libraries { get; } = [];

    public ObservableCollection<SimilarGroupViewModel> Groups { get; } = [];

    public IReadOnlyList<ThresholdChoice> ThresholdChoices { get; } =
    [
        new("Tight", "Near-identical pixels only", SimilarityThreshold.Tight),
        new("Balanced", "Resized or re-encoded copies", SimilarityThreshold.Balanced),
        new("Loose", "Crops and heavier edits too (more noise)", SimilarityThreshold.Loose),
    ];

    public sealed record ThresholdChoice(string Name, string Description, SimilarityThreshold Value);

    public IAsyncRelayCommand StartScanCommand { get; }

    public IRelayCommand CancelScanCommand { get; }

    [ObservableProperty]
    private LibraryEntryViewModel? _selectedLibrary;

    [ObservableProperty]
    private ThresholdChoice? _selectedThreshold;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private int _progressExamined;

    [ObservableProperty]
    private int _progressTotal;

    [ObservableProperty]
    private string _statusMessage = "Choose a scanned library and how strict “similar” should be.";

    partial void OnIsScanningChanged(bool value)
    {
        StartScanCommand.NotifyCanExecuteChanged();
        CancelScanCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Loads the library list; selects the first scanned library if any.</summary>
    public async Task LoadLibrariesAsync()
    {
        try
        {
            var all = await _librariesSource.GetAllAsync();
            Libraries.Clear();
            foreach (var library in all)
            {
                Libraries.Add(new LibraryEntryViewModel(library, 0));
            }

            if (Libraries.Count == 0)
            {
                StatusMessage = "Add and scan a library on the Library page first.";
                return;
            }

            SelectedLibrary ??= Libraries[0];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load libraries for similarity review.");
            StatusMessage = "Could not read libraries — see logs.";
        }
    }

    private async Task StartScanAsync()
    {
        if (SelectedLibrary is null || IsScanning)
        {
            return;
        }

        var thresholdChoice = SelectedThreshold ?? ThresholdChoices[1];
        var threshold = thresholdChoice.Value;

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
        StatusMessage = "Reading pictures…";

        try
        {
            var progress = new MarshaledProgress<SimilarityScanProgress>(report =>
            {
                if (!runActive)
                {
                    return;
                }

                ProgressExamined = report.FilesExamined;
                ProgressTotal = report.FilesToExamine;
                if (report.FilesToExamine > 0)
                {
                    StatusMessage = $"Comparing pictures… {report.FilesExamined:N0} / {report.FilesToExamine:N0} hashed";
                }
            }, _marshal);

            var result = await _scanner.ScanAsync(SelectedLibrary.Library.Id, threshold, progress, _cancellation.Token);

            ReplaceGroups(result);
            var redundant = result.Groups.Sum(group => group.RedundantBytes);
            // Terminal statuses go through the same marshaled queue as progress reports
            // (FIFO), so a late-queued progress callback can never clobber them.
            _marshal(() => StatusMessage = result.Groups.Count == 0
                ? "No similar pictures found."
                : $"{result.Groups.Count:N0} similar group(s) · {MediaTileCardViewModelBase.FormatBytes(redundant)} beyond the largest copies · nothing was changed");
        }
        catch (OperationCanceledException)
        {
            _marshal(() => StatusMessage = "Similarity scan cancelled. Cached hashes are kept for next time.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Similarity scan failed for library {LibraryId}.", SelectedLibrary.Library.Id);
            _marshal(() => StatusMessage = "Similarity scan failed — see logs.");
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

    private void ReplaceGroups(SimilarityScanResult result)
    {
        var viewModels = result.Groups
            .Select(group => new SimilarGroupViewModel(group, _thumbnailCacheRoot))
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
}
