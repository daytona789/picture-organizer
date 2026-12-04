using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PictureOrganizer.App.Services;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;
using PictureOrganizer.Core.Gallery;

namespace PictureOrganizer.App.ViewModels;

/// <summary>Bindable card representing a recognized or user-named person.</summary>
public sealed class PersonSummaryViewModel
{
    public PersonSummaryViewModel(PersonSummary summary, string thumbnailCacheRoot)
    {
        Summary = summary;
        CoverThumbnailPath = summary.CoverThumbnailRelativePath is null
            ? null
            : Path.Combine(thumbnailCacheRoot, summary.CoverThumbnailRelativePath);
    }

    public PersonSummary Summary { get; }

    public long Id => Summary.Id;

    public string Name => Summary.Name;

    public int FaceCount => Summary.FaceCount;

    public int PhotoCount => Summary.PhotoCount;

    public string? CoverThumbnailPath { get; }

    public bool HasCoverThumbnail => CoverThumbnailPath is not null;
}

/// <summary>
/// People view model: browse face clusters, name/rename people, merge groups, and run offline face indexing.
/// Original photos remain untouched.
/// </summary>
public sealed partial class PeopleViewModel : ViewModelBase
{
    private readonly IPersonRepository _personRepository;
    private readonly IFaceIndexer _faceIndexer;
    private readonly IFaceAnalyzer _faceAnalyzer;
    private readonly IGalleryQuery _galleryQuery;
    private readonly string _thumbnailCacheRoot;
    private readonly ILogger<PeopleViewModel> _logger;
    private readonly Action<Action> _marshal;

    private CancellationTokenSource? _cancellation;
    private int _loadedCount;
    private bool _loadingPage;

    public const int PageSize = 200;

    public PeopleViewModel(
        IPersonRepository personRepository,
        IFaceIndexer faceIndexer,
        IFaceAnalyzer faceAnalyzer,
        IGalleryQuery galleryQuery,
        IApplicationPaths applicationPaths,
        ILogger<PeopleViewModel> logger,
        Action<Action>? uiMarshal = null) : base("People")
    {
        _personRepository = personRepository ?? throw new ArgumentNullException(nameof(personRepository));
        _faceIndexer = faceIndexer ?? throw new ArgumentNullException(nameof(faceIndexer));
        _faceAnalyzer = faceAnalyzer ?? throw new ArgumentNullException(nameof(faceAnalyzer));
        _galleryQuery = galleryQuery ?? throw new ArgumentNullException(nameof(galleryQuery));
        _thumbnailCacheRoot = applicationPaths.ThumbnailCacheDirectory;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _marshal = uiMarshal ?? (action => action());

        ScanFacesCommand = new AsyncRelayCommand(ScanFacesAsync, () => !IsScanning);
        CancelScanCommand = new RelayCommand(CancelScan, () => IsScanning);
        CreatePersonCommand = new AsyncRelayCommand(CreatePersonAsync);
        StartRenameCommand = new RelayCommand(StartRename, () => SelectedPerson is not null);
        SaveRenameCommand = new AsyncRelayCommand(SaveRenameAsync, () => SelectedPerson is not null);
        CancelRenameCommand = new RelayCommand(CancelRename);
        DeletePersonCommand = new AsyncRelayCommand(DeletePersonAsync, () => SelectedPerson is not null);
        MergePersonCommand = new AsyncRelayCommand(MergePersonAsync, () => SelectedPerson is not null && SelectedMergeTarget is not null);
        SelectTileCommand = new RelayCommand<GalleryTileViewModel>(tile => SelectedTile = tile);
        LoadNextPageCommand = new AsyncRelayCommand(() => LoadNextPageAsync());
        DeselectPersonCommand = new RelayCommand(() => SelectedPerson = null);

        CheckModelAvailability();
    }

    public ObservableCollection<PersonSummaryViewModel> People { get; } = [];

    public ObservableCollection<GalleryRow> Rows { get; } = [];

    public IAsyncRelayCommand ScanFacesCommand { get; }

    public IRelayCommand CancelScanCommand { get; }

    public IAsyncRelayCommand CreatePersonCommand { get; }

    public IRelayCommand StartRenameCommand { get; }

    public IAsyncRelayCommand SaveRenameCommand { get; }

    public IRelayCommand CancelRenameCommand { get; }

    public IAsyncRelayCommand DeletePersonCommand { get; }

    public IAsyncRelayCommand MergePersonCommand { get; }

    public IRelayCommand<GalleryTileViewModel> SelectTileCommand { get; }

    public IAsyncRelayCommand LoadNextPageCommand { get; }

    public IRelayCommand DeselectPersonCommand { get; }

    [ObservableProperty]
    private PersonSummaryViewModel? _selectedPerson;

    [ObservableProperty]
    private PersonSummaryViewModel? _selectedMergeTarget;

    [ObservableProperty]
    private string _newPersonName = string.Empty;

    [ObservableProperty]
    private string _renamePersonName = string.Empty;

    [ObservableProperty]
    private bool _isRenaming;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private int _progressProcessed;

    [ObservableProperty]
    private int _progressTotal;

    [ObservableProperty]
    private int _progressFacesFound;

    [ObservableProperty]
    private string _currentScanningFileName = string.Empty;

    [ObservableProperty]
    private double _progressPercentage;

    [ObservableProperty]
    private string _statusMessage = "Find and group faces across your photo library.";

    [ObservableProperty]
    private string? _modelGuidance;

    [ObservableProperty]
    private GalleryTileViewModel? _selectedTile;

    partial void OnSelectedTileChanged(GalleryTileViewModel? oldValue, GalleryTileViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
        }

        if (newValue is not null)
        {
            newValue.IsSelected = true;
        }
    }

    [ObservableProperty]
    private int _columns = 6;

    [ObservableProperty]
    private int _totalCount;

    partial void OnIsScanningChanged(bool value)
    {
        ScanFacesCommand.NotifyCanExecuteChanged();
        CancelScanCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedPersonChanged(PersonSummaryViewModel? value)
    {
        IsRenaming = false;
        RenamePersonName = value?.Name ?? string.Empty;
        StartRenameCommand.NotifyCanExecuteChanged();
        SaveRenameCommand.NotifyCanExecuteChanged();
        DeletePersonCommand.NotifyCanExecuteChanged();
        MergePersonCommand.NotifyCanExecuteChanged();

        if (value is not null)
        {
            _ = ReloadFromOffsetZeroAsync();
        }
        else
        {
            _loadedCount = 0;
            TotalCount = 0;
            _marshal(() => Rows.Clear());
            SelectedTile = null;
        }
    }

    partial void OnSelectedMergeTargetChanged(PersonSummaryViewModel? value)
    {
        MergePersonCommand.NotifyCanExecuteChanged();
    }

    public void CheckModelAvailability()
    {
        var info = _faceAnalyzer.Describe();
        if (!info.IsAvailable)
        {
            ModelGuidance = "Face models not found. Place yunet.onnx and sface.onnx in the face-yunet-sface-onnx models folder (see Diagnostics).";
        }
        else
        {
            ModelGuidance = null;
        }
    }

    public async Task LoadPeopleAsync()
    {
        try
        {
            var summaries = await _personRepository.GetAllSummariesAsync();
            var viewModels = summaries.Select(s => new PersonSummaryViewModel(s, _thumbnailCacheRoot)).ToList();

            _marshal(() =>
            {
                ReplaceItems(People, viewModels);
                if (SelectedPerson is not null)
                {
                    SelectedPerson = People.FirstOrDefault(p => p.Id == SelectedPerson.Id);
                }
            });

            if (string.IsNullOrEmpty(StatusMessage) && summaries.Count == 0 && !IsScanning)
            {
                StatusMessage = "No people recognized yet. Click 'Scan & Group Faces' to analyze your library.";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load people summaries.");
            StatusMessage = "Could not read people — see logs.";
        }
    }

    private async Task ScanFacesAsync()
    {
        if (IsScanning)
        {
            return;
        }

        CheckModelAvailability();
        var info = _faceAnalyzer.Describe();
        if (!info.IsAvailable)
        {
            StatusMessage = "Face models not installed — see guidance above.";
            return;
        }

        _cancellation = new CancellationTokenSource();
        IsScanning = true;
        var runActive = true;

        _marshal(() =>
        {
            ProgressProcessed = 0;
            ProgressTotal = 0;
            ProgressFacesFound = 0;
            ProgressPercentage = 0.0;
            CurrentScanningFileName = string.Empty;
        });
        StatusMessage = "Starting face detection…";

        try
        {
            var progress = new MarshaledProgress<FaceIndexProgress>(report =>
            {
                if (!runActive)
                {
                    return;
                }

                ProgressProcessed = report.FilesProcessed;
                ProgressTotal = report.FilesToProcess;
                ProgressFacesFound = report.FacesFound;
                CurrentScanningFileName = report.CurrentFileName ?? string.Empty;
                ProgressPercentage = report.FilesToProcess > 0
                    ? Math.Round((double)report.FilesProcessed / report.FilesToProcess * 100.0, 1)
                    : 0.0;

                if (report.FilesToProcess > 0)
                {
                    var fileSuffix = !string.IsNullOrEmpty(report.CurrentFileName)
                        ? $" · {report.CurrentFileName}"
                        : string.Empty;
                    StatusMessage = $"Scanning faces… {report.FilesProcessed:N0} / {report.FilesToProcess:N0} ({ProgressPercentage:F1}%){fileSuffix} · {report.FacesFound:N0} face(s) found";
                }
            }, _marshal);

            var result = await _faceIndexer.IndexAllAsync(
                clusterThreshold: Core.Faces.FaceClusterer.DefaultThreshold,
                progress: progress,
                cancellationToken: _cancellation.Token);

            await LoadPeopleAsync();

            _marshal(() =>
            {
                if (result.IsCanceled)
                {
                    StatusMessage = $"Face scanning cancelled · {result.FacesFound:N0} face(s) found across {result.FilesIndexed + result.FilesReused:N0} photo(s) so far";
                }
                else if (!result.ModelAvailable)
                {
                    StatusMessage = $"Face scan skipped: {result.ModelUnavailableReason}";
                }
                else
                {
                    StatusMessage = $"Scan complete · {result.FacesFound:N0} face(s) found across {result.FilesIndexed + result.FilesReused:N0} photo(s) · {result.ClustersFormed:N0} person cluster(s) created";
                }
            });
        }
        catch (OperationCanceledException)
        {
            _marshal(() => StatusMessage = "Face scanning cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Face indexing failed.");
            _marshal(() => StatusMessage = "Face scanning failed — see logs.");
        }
        finally
        {
            runActive = false;
            IsScanning = false;
            CurrentScanningFileName = string.Empty;
            _cancellation?.Dispose();
            _cancellation = null;
        }
    }

    private void CancelScan()
    {
        _cancellation?.Cancel();
    }

    private async Task CreatePersonAsync()
    {
        if (string.IsNullOrWhiteSpace(NewPersonName))
        {
            StatusMessage = "Enter a name for the person first.";
            return;
        }

        try
        {
            var created = await _personRepository.CreateAsync(NewPersonName.Trim());
            StatusMessage = $"Created person '{created.Name}'.";
            NewPersonName = string.Empty;
            await LoadPeopleAsync();
        }
        catch (DuplicateEntityException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create person.");
            StatusMessage = "Could not create person — see logs.";
        }
    }

    private void StartRename()
    {
        if (SelectedPerson is not null)
        {
            RenamePersonName = SelectedPerson.Name;
            IsRenaming = true;
        }
    }

    private void CancelRename()
    {
        IsRenaming = false;
        RenamePersonName = SelectedPerson?.Name ?? string.Empty;
    }

    private async Task SaveRenameAsync()
    {
        if (SelectedPerson is null || string.IsNullOrWhiteSpace(RenamePersonName))
        {
            return;
        }

        try
        {
            var targetId = SelectedPerson.Id;
            var trimmedName = RenamePersonName.Trim();
            await _personRepository.RenameAsync(targetId, trimmedName);
            StatusMessage = $"Renamed to '{trimmedName}'.";
            IsRenaming = false;
            await LoadPeopleAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to rename person {Id}.", SelectedPerson.Id);
            StatusMessage = "Could not rename person — see logs.";
        }
    }

    private async Task DeletePersonAsync()
    {
        if (SelectedPerson is null)
        {
            return;
        }

        var personToDelete = SelectedPerson;
        try
        {
            await _personRepository.DeleteAsync(personToDelete.Id);
            StatusMessage = $"Removed person '{personToDelete.Name}'. Photos were not touched.";
            SelectedPerson = null;
            await LoadPeopleAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete person {Id}.", personToDelete.Id);
            StatusMessage = "Could not delete person — see logs.";
        }
    }

    private async Task MergePersonAsync()
    {
        if (SelectedPerson is null || SelectedMergeTarget is null || SelectedPerson.Id == SelectedMergeTarget.Id)
        {
            return;
        }

        var source = SelectedPerson;
        var target = SelectedMergeTarget;

        try
        {
            await _personRepository.MergePersonsAsync(source.Id, target.Id);
            StatusMessage = $"Merged '{source.Name}' into '{target.Name}'.";
            SelectedPerson = target;
            SelectedMergeTarget = null;
            await LoadPeopleAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to merge person {SourceId} into {TargetId}.", source.Id, target.Id);
            StatusMessage = "Could not merge people — see logs.";
        }
    }

    public void OnScrolledNearBottom()
    {
        if (!_loadingPage && _loadedCount < TotalCount)
        {
            _ = LoadNextPageAsync();
        }
    }

    private async Task ReloadFromOffsetZeroAsync()
    {
        _loadedCount = 0;
        _marshal(() => Rows.Clear());
        SelectedTile = null;
        await LoadNextPageCoreAsync();
    }

    private async Task LoadNextPageAsync()
    {
        if (SelectedPerson is null || _loadingPage || _loadedCount >= TotalCount)
        {
            return;
        }

        await LoadNextPageCoreAsync();
    }

    private async Task LoadNextPageCoreAsync()
    {
        if (SelectedPerson is null || _loadingPage)
        {
            return;
        }

        _loadingPage = true;
        try
        {
            var result = await _galleryQuery.QueryPersonPageAsync(
                SelectedPerson.Id,
                new GalleryPageRequest(_loadedCount, PageSize));

            var cacheRoot = _thumbnailCacheRoot;
            var freshTiles = result.Entries.Select(entry => new GalleryTileViewModel(entry, cacheRoot)).ToList();

            _loadedCount += freshTiles.Count;
            TotalCount = result.TotalCount;

            var columns = Columns;
            _marshal(() =>
            {
                var existing = Rows.SelectMany(row => row.Tiles).ToList();
                existing.AddRange(freshTiles);
                ReplaceRows(existing, columns);
            });

            StatusMessage = $"'{SelectedPerson.Name}' · {TotalCount:N0} photo(s)";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load person photos at offset {Offset}.", _loadedCount);
            StatusMessage = "Could not load photos — see logs.";
        }
        finally
        {
            _loadingPage = false;
        }
    }

    private void RebuildRows()
    {
        var existing = Rows.SelectMany(row => row.Tiles).ToList();
        ReplaceRows(existing, Columns);
    }

    partial void OnColumnsChanged(int value) => RebuildRows();

    private void ReplaceRows(IReadOnlyList<GalleryTileViewModel> tiles, int columns)
    {
        Rows.Clear();
        foreach (var row in GalleryViewModel.ChunkIntoRows(tiles, columns))
        {
            Rows.Add(new GalleryRow(row));
        }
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
