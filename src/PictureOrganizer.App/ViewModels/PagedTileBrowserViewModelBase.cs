using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;
using PictureOrganizer.Core.Gallery;
using PictureOrganizer.Core.Media;
using PictureOrganizer.Core.Places;

namespace PictureOrganizer.App.ViewModels;

/// <summary>
/// Shared engine for paged tile browsers (gallery, search — ADR 0012): page loading,
/// viewport-driven row chunking, details panel, favorites/ratings/tags/albums editing.
/// Derived classes supply only the page source and user-facing wording. Timeline stays
/// separate because month headers interleave with tiles.
/// </summary>
public abstract partial class PagedTileBrowserViewModelBase : ViewModelBase
{
    private readonly IGalleryQuery _detailQuery;
    private readonly IMediaItemRepository _mediaItems;
    private readonly ITagRepository _tags;
    private readonly IAlbumRepository _albums;
    private readonly string _thumbnailCacheRoot;
    private readonly ILogger _logger;

    /// <summary>Marshals observable-collection mutations onto the UI thread. Defaults to inline execution; tests may pass a runner.</summary>
    private readonly Action<Action> _marshal;

    /// <summary>Same marshal, exposed to derived view models (progress/status ordering).</summary>
    protected Action<Action> Marshal => _marshal;

    /// <summary>Album repository accessible to derived view models.</summary>
    protected IAlbumRepository Albums => _albums;

    private int _loadedCount;

    private bool _loadingPage;

    public const int PageSize = 200;

    public const double TileSizePixels = 180;

    protected PagedTileBrowserViewModelBase(
        string title,
        IGalleryQuery detailQuery,
        ILibraryRepository libraries,
        IMediaItemRepository mediaItems,
        ITagRepository tags,
        IAlbumRepository albums,
        string thumbnailCacheRoot,
        ILogger logger,
        Action<Action>? uiMarshal,
        ILocalVisionAssistant? visionAssistant = null,
        IVisionSuggestionRepository? visionSuggestions = null,
        IPersonRepository? personRepository = null,
        IFaceAnalyzer? faceAnalyzer = null,
        IOcrRepository? ocrRepository = null,
        IOcrExtractor? ocrExtractor = null,
        IThumbnailGenerator? thumbnailGenerator = null,
        IOfflineReverseGeocoder? geocoder = null,
        IVideoPlayerService? videoPlayerService = null) : base(title)
    {
        _detailQuery = detailQuery ?? throw new ArgumentNullException(nameof(detailQuery));
        LibrariesSource = libraries ?? throw new ArgumentNullException(nameof(libraries));
        _mediaItems = mediaItems ?? throw new ArgumentNullException(nameof(mediaItems));
        _tags = tags ?? throw new ArgumentNullException(nameof(tags));
        _albums = albums ?? throw new ArgumentNullException(nameof(albums));
        _thumbnailCacheRoot = thumbnailCacheRoot;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _marshal = uiMarshal ?? (action => action());
        _visionAssistant = visionAssistant;
        _visionSuggestions = visionSuggestions;
        _personRepository = personRepository;
        _faceAnalyzer = faceAnalyzer;
        _ocrRepository = ocrRepository;
        _ocrExtractor = ocrExtractor;
        _thumbnailGenerator = thumbnailGenerator;
        _geocoder = geocoder;
        _videoPlayerService = videoPlayerService;

        LoadNextPageCommand = new AsyncRelayCommand(() => LoadNextPageAsync());
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        CloseDetailsCommand = new RelayCommand(CloseDetails);
        SelectTileCommand = new RelayCommand<GalleryTileViewModel>(SelectTile);
        ToggleTileSelectionCommand = new RelayCommand<GalleryTileViewModel>(ToggleTileSelection);
        SelectAllCommand = new RelayCommand(SelectAll);
        ClearSelectionCommand = new RelayCommand(ClearSelection);
        BatchToggleFavoriteCommand = new AsyncRelayCommand(BatchToggleFavoriteAsync, () => SelectedTiles.Count > 0 && !IsBatchRunning);
        BatchSetRatingCommand = new AsyncRelayCommand<int?>(BatchSetRatingAsync, _ => SelectedTiles.Count > 0 && !IsBatchRunning);
        BatchAddTagCommand = new AsyncRelayCommand(BatchAddTagAsync, () => SelectedTiles.Count > 0 && !string.IsNullOrWhiteSpace(BatchTagName) && !IsBatchRunning);
        BatchAddToAlbumCommand = new AsyncRelayCommand<AlbumSummary>(BatchAddToAlbumAsync, album => album is not null && SelectedTiles.Count > 0 && !IsBatchRunning);
        CancelBatchCommand = new RelayCommand(CancelBatch, () => IsBatchRunning && _batchCts is { IsCancellationRequested: false });
        PlayVideoTileCommand = new RelayCommand<GalleryTileViewModel>(tile =>
        {
            if (tile?.Entry.IsVideo == true)
            {
                _videoPlayerService?.OpenVideo(tile.Entry.DisplayPath, tile.FileName, tile.Entry.DurationSeconds);
            }
        });
        ToggleFavoriteCommand = new AsyncRelayCommand(ToggleFavoriteAsync);
        SetRatingCommand = new AsyncRelayCommand<int?>(SetRatingAsync);
        AddTagCommand = new AsyncRelayCommand<string?>(AddTagAsync);
        RemoveTagCommand = new AsyncRelayCommand<Tag>(RemoveTagAsync);
        AddToAlbumCommand = new AsyncRelayCommand<AlbumSummary>(AddToAlbumAsync);
        DescribeWithAiCommand = new AsyncRelayCommand(DescribeWithAiAsync, CanDescribeWithAi);
        ApplyAiModelCommand = new AsyncRelayCommand(ApplyAiModelAsync, () => !string.IsNullOrWhiteSpace(SelectedAiModel));
        AcceptSuggestionCommand = new AsyncRelayCommand<VisionSuggestionRowViewModel>(
            AcceptSuggestionAsync, row => row is not null && row.IsPending);
        RejectSuggestionCommand = new AsyncRelayCommand<VisionSuggestionRowViewModel>(
            RejectSuggestionAsync, row => row is not null && row.IsPending);
        AcceptAllSuggestionsCommand = new AsyncRelayCommand(AcceptAllSuggestionsAsync, () => HasPendingAiSuggestions);
        RejectAllSuggestionsCommand = new AsyncRelayCommand(RejectAllSuggestionsAsync, () => HasPendingAiSuggestions);
        DetectFacesCommand = new AsyncRelayCommand(DetectFacesInSelectedPhotoAsync, () => !_isDetectingFaces && SelectedTile is not null && _faceAnalyzer is not null);
        RemoveFaceCommand = new AsyncRelayCommand<FaceTagViewModel>(RemoveFaceAsync);
        UnassignFaceCommand = new AsyncRelayCommand<FaceTagViewModel>(UnassignFaceAsync);
        ExtractOcrCommand = new AsyncRelayCommand(ExtractOcrForSelectedPhotoAsync, () => !_isExtractingOcr && SelectedTile is not null && _ocrExtractor is not null);
    }

    private readonly ILocalVisionAssistant? _visionAssistant;

    private readonly IVisionSuggestionRepository? _visionSuggestions;

    private readonly IPersonRepository? _personRepository;

    private readonly IFaceAnalyzer? _faceAnalyzer;

    private readonly IOcrRepository? _ocrRepository;

    private readonly IOcrExtractor? _ocrExtractor;

    private readonly IThumbnailGenerator? _thumbnailGenerator;
    private readonly IOfflineReverseGeocoder? _geocoder;
    private readonly IVideoPlayerService? _videoPlayerService;

    /// <summary>Re-entrancy guard for the describe round trip.</summary>
    private bool _describingAi;

    private ILibraryRepository LibrariesSource { get; }

    public ObservableCollection<LibraryEntryViewModel> Libraries { get; } = [];

    public ObservableCollection<GalleryRow> Rows { get; } = [];

    public IAsyncRelayCommand LoadNextPageCommand { get; }

    public IAsyncRelayCommand RefreshCommand { get; }

    public IRelayCommand CloseDetailsCommand { get; }

    public IRelayCommand<GalleryTileViewModel> SelectTileCommand { get; }
    public IRelayCommand<GalleryTileViewModel> ToggleTileSelectionCommand { get; }
    public IRelayCommand SelectAllCommand { get; }
    public IRelayCommand ClearSelectionCommand { get; }
    public IAsyncRelayCommand BatchToggleFavoriteCommand { get; }
    public IAsyncRelayCommand<int?> BatchSetRatingCommand { get; }
    public IAsyncRelayCommand BatchAddTagCommand { get; }
    public IAsyncRelayCommand<AlbumSummary> BatchAddToAlbumCommand { get; }

    /// <summary>Cancels the running basket-wide batch; no-op once its write has committed.</summary>
    public IRelayCommand CancelBatchCommand { get; }

    public IRelayCommand<GalleryTileViewModel> PlayVideoTileCommand { get; }

    public IAsyncRelayCommand ToggleFavoriteCommand { get; }

    public IAsyncRelayCommand<int?> SetRatingCommand { get; }

    public IAsyncRelayCommand<string?> AddTagCommand { get; }

    public IAsyncRelayCommand<Tag> RemoveTagCommand { get; }

    public IAsyncRelayCommand<AlbumSummary> AddToAlbumCommand { get; }

    public IAsyncRelayCommand DescribeWithAiCommand { get; }

    /// <summary>Applies the picked model (persisted to vision.json) and continues the describe.</summary>
    public IAsyncRelayCommand ApplyAiModelCommand { get; }

    public IAsyncRelayCommand<VisionSuggestionRowViewModel> AcceptSuggestionCommand { get; }

    public IAsyncRelayCommand<VisionSuggestionRowViewModel> RejectSuggestionCommand { get; }

    public IAsyncRelayCommand AcceptAllSuggestionsCommand { get; }

    public IAsyncRelayCommand RejectAllSuggestionsCommand { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AcceptAllSuggestionsCommand))]
    [NotifyCanExecuteChangedFor(nameof(RejectAllSuggestionsCommand))]
    private bool _hasPendingAiSuggestions;

    public IAsyncRelayCommand DetectFacesCommand { get; }

    public IAsyncRelayCommand<FaceTagViewModel> RemoveFaceCommand { get; }

    public IAsyncRelayCommand<FaceTagViewModel> UnassignFaceCommand { get; }

    public IAsyncRelayCommand ExtractOcrCommand { get; }

    /// <summary>Advisory AI rows for the open details panel; pendings first (ADR 0019).</summary>
    public ObservableCollection<VisionSuggestionRowViewModel> AiSuggestions { get; } = [];

    /// <summary>The human-accepted caption for the open picture, or null.</summary>
    [ObservableProperty]
    private string? _aiCaption;

    [ObservableProperty]
    private bool _isDescribingAi;

    /// <summary>Setup/failure guidance shown next to the AI section; null hides it.</summary>
    [ObservableProperty]
    private string? _aiGuidance;

    /// <summary>Model ids reported by the local server; empty hides the picker row.</summary>
    public ObservableCollection<string> AvailableAiModels { get; } = [];

    [ObservableProperty]
    private string? _selectedAiModel;

    partial void OnSelectedAiModelChanged(string? value) => ApplyAiModelCommand.NotifyCanExecuteChanged();

    partial void OnIsDescribingAiChanged(bool value)
    {
        DescribeWithAiCommand.NotifyCanExecuteChanged();
    }

    [ObservableProperty]
    private LibraryEntryViewModel? _selectedLibrary;

    [ObservableProperty]
    private int _columns = 6;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _newTagName = string.Empty;

    /// <summary>ComboBox selection for the rating editor: 1–5 set, -1 clears, null resets.</summary>
    [ObservableProperty]
    private int? _ratingChoice;

    [ObservableProperty]
    private GalleryTileViewModel? _selectedTile;

    /// <summary>
    /// Incremented on every selection change. Async detail loaders capture the value they started
    /// under and discard their result when it no longer matches, so a slow load for a picture the
    /// user has already left (or re-entered) cannot overwrite the current panel (ADR 0047).
    /// </summary>
    private int _selectionVersion;

    [ObservableProperty]
    private GalleryDetailsViewModel? _details;

    /// <summary>Albums available for "add to album", refreshed on every details open.</summary>
    public ObservableCollection<AlbumSummary> AvailableAlbums { get; } = [];

    [ObservableProperty]
    private AlbumSummary? _selectedAlbumToAdd;

    partial void OnSelectedAlbumToAddChanged(AlbumSummary? value)
    {
        if (value is not null)
        {
            if (AddToAlbumCommand.CanExecute(value))
            {
                _ = AddToAlbumCommand.ExecuteAsync(value);
            }

            SelectedAlbumToAdd = null;
        }
    }

    /// <summary>Active multi-selection set of tiles across pages.</summary>
    public ObservableCollection<GalleryTileViewModel> SelectedTiles { get; } = [];

    [ObservableProperty]
    private int _selectedCount;

    [ObservableProperty]
    private bool _isMultiSelectActive;

    /// <summary>True while a basket-wide batch command is applying its change.</summary>
    [ObservableProperty]
    private bool _isBatchRunning;

    /// <summary>Set while no batch runs; binds the batch controls' IsEnabled in one place.</summary>
    public bool IsBatchIdle => !IsBatchRunning;

    /// <summary>Backs cooperative cancel of the running batch; one batch at a time.</summary>
    private CancellationTokenSource? _batchCts;

    /// <summary>Photos the running batch targets; also the progress bar's maximum.</summary>
    [ObservableProperty]
    private int _batchTotal;

    /// <summary>Photos refreshed so far in the running batch.</summary>
    [ObservableProperty]
    private int _batchProcessed;

    /// <summary>True while the single atomic write runs and progress cannot be itemized.</summary>
    [ObservableProperty]
    private bool _isBatchWritePhase;

    /// <summary>Bound to the bar's progress label ("Applying…", "Refreshing 3 of 12…").</summary>
    [ObservableProperty]
    private string _batchProgressText = string.Empty;

    /// <summary>Names of skipped or unrefreshed photos, kept after the run until the next one.</summary>
    [ObservableProperty]
    private string _batchOutcomeText = string.Empty;

    public bool HasBatchOutcome => !string.IsNullOrEmpty(BatchOutcomeText);

    partial void OnBatchOutcomeTextChanged(string value) => OnPropertyChanged(nameof(HasBatchOutcome));

    partial void OnIsBatchRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(IsBatchIdle));
        IsMultiSelectActive = SelectedCount > 0 || value; // Keep the bar (and its Cancel) visible.
        UpdateBatchCommandStates();
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BatchAddTagCommand))]
    private string _batchTagName = string.Empty;

    [ObservableProperty]
    private int? _batchRatingChoice;

    partial void OnBatchRatingChoiceChanged(int? value)
    {
        if (value is null or 0)
        {
            return;
        }

        _ = BatchSetRatingAsync(value == -1 ? null : value);
        _ = ResetBatchRatingChoiceAfterApplyAsync();
    }

    private async Task ResetBatchRatingChoiceAfterApplyAsync()
    {
        await Task.Delay(1);
        BatchRatingChoice = null;
    }

    [ObservableProperty]
    private AlbumSummary? _batchSelectedAlbumToAdd;

    partial void OnBatchSelectedAlbumToAddChanged(AlbumSummary? value)
    {
        if (value is not null)
        {
            if (BatchAddToAlbumCommand.CanExecute(value))
            {
                _ = BatchAddToAlbumCommand.ExecuteAsync(value);
            }

            BatchSelectedAlbumToAdd = null;
        }
    }

    /// <summary>Detected faces for the open picture in the details panel (ADR 0022).</summary>
    public ObservableCollection<FaceTagViewModel> DetectedFaces { get; } = [];

    /// <summary>People available for assigning to a face.</summary>
    public ObservableCollection<PersonSummary> AvailablePeople { get; } = [];

    [ObservableProperty]
    private bool _isDetectingFaces;

    /// <summary>Setup/failure guidance shown next to the faces section; null hides it.</summary>
    [ObservableProperty]
    private string? _faceGuidance;

    partial void OnIsDetectingFacesChanged(bool value)
    {
        DetectFacesCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Text recognized by OCR inside the open photograph (ADR 0024).</summary>
    [ObservableProperty]
    private string? _extractedOcrText;

    [ObservableProperty]
    private bool _isExtractingOcr;

    /// <summary>Setup/failure guidance shown next to the OCR section; null hides it.</summary>
    [ObservableProperty]
    private string? _ocrGuidance;

    partial void OnIsExtractingOcrChanged(bool value)
    {
        ExtractOcrCommand.NotifyCanExecuteChanged();
    }

    partial void OnRatingChoiceChanged(int? value)
    {
        if (value is null or 0)
        {
            return;
        }

        _ = SetRatingAsync(value == -1 ? null : value);
        _ = ResetRatingChoiceAfterApplyAsync();
    }

    private async Task ResetRatingChoiceAfterApplyAsync()
    {
        await Task.Delay(1); // Let the command run first; then drop the picker back to placeholder.
        RatingChoice = null;
    }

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

        DescribeWithAiCommand.NotifyCanExecuteChanged();
        DetectFacesCommand.NotifyCanExecuteChanged();
        ExtractOcrCommand.NotifyCanExecuteChanged();

        // Every change gets its own version, even when the same picture is selected again.
        var selectionVersion = ++_selectionVersion;

        if (newValue is null)
        {
            Details = null;
            return;
        }

        _ = LoadDetailsAsync(newValue.MediaItemId, selectionVersion);
        _ = RefreshAvailableAlbumsAsync();
        _ = LoadAiStateAsync(newValue.MediaItemId, selectionVersion);
        _ = LoadFacesAsync(newValue.MediaItemId, selectionVersion);
        _ = RefreshAvailablePeopleAsync();
        _ = LoadOcrAsync(newValue.MediaItemId, selectionVersion);
    }

    /// <summary>True while the given picture is still selected under the same selection version.</summary>
    private bool IsCurrentSelection(long mediaItemId, int selectionVersion) =>
        selectionVersion == _selectionVersion && SelectedTile?.MediaItemId == mediaItemId;

    partial void OnSelectedLibraryChanged(LibraryEntryViewModel? value)
    {
        if (value is not null)
        {
            _ = ActivateLibraryAsync();
        }
    }

    private async Task ActivateLibraryAsync()
    {
        await OnLibraryActivatedAsync();
        await ReloadFromOffsetZeroAsync();
    }

    /// <summary>Hook for derived classes when a library becomes active, before page one loads.</summary>
    protected virtual Task OnLibraryActivatedAsync() => Task.CompletedTask;

    /// <summary>Re-chunks loaded tiles into rows for the current column count.</summary>
    partial void OnColumnsChanged(int value) => RebuildRows();

    private void RebuildRows()
    {
        var existing = Rows.SelectMany(row => row.Tiles).ToList();
        ReplaceRows(existing, Columns);
    }

    /// <summary>Guidance shown when no scanned library exists yet.</summary>
    protected abstract string EmptyLibraryGuidance { get; }

    /// <summary>Suffix appended to the "N pictures · showing M" status line.</summary>
    protected abstract string LoadedStatusSuffix { get; }

    /// <summary>The derived class's page source over the current filter state.</summary>
    protected abstract Task<GalleryPageResult> FetchPageAsync(int offset, int limit);

    /// <summary>Status line while nothing is loaded yet.</summary>
    protected virtual string IdleStatusMessage => "Choose a scanned library to browse its pictures.";

    /// <summary>Loads the library list; selects the first one and opens its first page.</summary>
    public async Task LoadLibrariesAsync()
    {
        try
        {
            var all = await LibrariesSource.GetAllAsync();
            ReplaceItems(Libraries, all.Select(library => new LibraryEntryViewModel(library, 0)));

            if (Libraries.Count == 0)
            {
                StatusMessage = EmptyLibraryGuidance;
                return;
            }

            if (SelectedLibrary is null || !Libraries.Any(l => l.Library.Id == SelectedLibrary.Library.Id))
            {
                // Assigning the property triggers OnSelectedLibraryChanged, which loads page one.
                SelectedLibrary = Libraries[0];
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load libraries for {Viewer}.", DisplayName);
            StatusMessage = "Could not read libraries — see logs.";
        }
    }

    /// <summary>Called by the page's ScrollViewer when it approaches the bottom.</summary>
    public void OnScrolledNearBottom()
    {
        if (!_loadingPage && _loadedCount < TotalCount)
        {
            _ = LoadNextPageAsync();
        }
    }

    /// <summary>Deterministic row chunking used by RebuildRows; exposed for tests.</summary>
    public static IEnumerable<IReadOnlyList<GalleryTileViewModel>> ChunkIntoRows(
        IReadOnlyList<GalleryTileViewModel> tiles,
        int columns)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);

        for (var index = 0; index < tiles.Count; index += columns)
        {
            var count = Math.Min(columns, tiles.Count - index);
            var row = new GalleryTileViewModel[count];
            for (var i = 0; i < count; i++)
            {
                row[i] = tiles[index + i];
            }

            yield return row;
        }
    }

    protected async Task ReloadFromOffsetZeroAsync()
    {
        _loadedCount = 0;
        _marshal?.Invoke(() =>
        {
            Rows.Clear();
            SelectedTile = null;
            ClearSelection();
            Details = null;
            AiSuggestions.Clear();
            AiCaption = null;
            HasPendingAiSuggestions = false;
        });

        await LoadNextPageCoreAsync();
    }

    private async Task RefreshAsync()
    {
        if (SelectedLibrary is null)
        {
            return;
        }

        await ReloadFromOffsetZeroAsync();
    }

    private async Task LoadNextPageAsync()
    {
        if (SelectedLibrary is null || _loadingPage || _loadedCount >= TotalCount)
        {
            return;
        }

        await LoadNextPageCoreAsync();
    }

    private async Task LoadNextPageCoreAsync()
    {
        if (SelectedLibrary is null || _loadingPage)
        {
            return;
        }

        // Guard against concurrent page loads triggered by scroll events.
        _loadingPage = true;
        try
        {
            var result = await FetchPageAsync(_loadedCount, PageSize);

            var cacheRoot = _thumbnailCacheRoot;
            var freshTiles = result.Entries.Select(entry => new GalleryTileViewModel(entry, cacheRoot)).ToList();

            _loadedCount += freshTiles.Count;
            TotalCount = result.TotalCount;

            var existing = Rows.SelectMany(row => row.Tiles).ToList();
            existing.AddRange(freshTiles);
            var columns = Columns;
            _marshal(() =>
            {
                ReplaceRows(existing, columns);
            });
            StatusMessage = $"{TotalCount:N0} pictures · showing {_loadedCount:N0} {LoadedStatusSuffix}";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load page at offset {Offset} for {Viewer}.", _loadedCount, DisplayName);
            StatusMessage = "Could not load pictures — see logs.";
        }
        finally
        {
            _loadingPage = false;
        }
    }

    private async Task LoadDetailsAsync(long mediaItemId, int selectionVersion)
    {
        try
        {
            var entry = await _detailQuery.FindDetailAsync(mediaItemId);
            if (entry is null || !IsCurrentSelection(mediaItemId, selectionVersion))
            {
                return;
            }

            var tags = await _tags.GetForMediaItemAsync(mediaItemId);
            if (!IsCurrentSelection(mediaItemId, selectionVersion))
            {
                return;
            }

            Details = new GalleryDetailsViewModel(entry, tags, _thumbnailCacheRoot, _geocoder, _videoPlayerService);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load details for media item {Id}.", mediaItemId);
        }
    }

    /// <summary>
    /// Reloads the "add to album" picker on every details open. Albums can be created or
    /// deleted on their own page at any time, so nothing may be cached between selections.
    /// </summary>
    private async Task RefreshAvailableAlbumsAsync()
    {
        try
        {
            var summaries = (await _albums.GetAllSummariesAsync())
                .Where(a => !a.IsSmart)
                .ToList();
            ReplaceItems(AvailableAlbums, summaries);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load albums for the details panel.");
        }
    }

    private async Task ToggleFavoriteAsync()
    {
        if (SelectedTile is null)
        {
            return;
        }

        try
        {
            var newValue = !SelectedTile.Entry.IsFavorite;
            await _mediaItems.SetFavoriteAsync(SelectedTile.MediaItemId, newValue);
            StatusMessage = newValue ? "Added to favorites." : "Removed from favorites.";
            await RefreshItemAsync(SelectedTile.MediaItemId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to toggle favorite for item {Id}.", SelectedTile.MediaItemId);
            StatusMessage = "Could not update favorite — see logs.";
        }
    }

    private async Task SetRatingAsync(int? rating)
    {
        if (SelectedTile is null)
        {
            return;
        }

        try
        {
            await _mediaItems.SetRatingAsync(SelectedTile.MediaItemId, rating);
            StatusMessage = rating is null ? "Rating cleared." : $"Rated {rating} star(s).";
            await RefreshItemAsync(SelectedTile.MediaItemId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set rating for item {Id}.", SelectedTile.MediaItemId);
            StatusMessage = "Could not set rating — see logs.";
        }
    }

    private async Task AddTagAsync(string? tagName)
    {
        if (SelectedTile is null || string.IsNullOrWhiteSpace(tagName))
        {
            return;
        }

        try
        {
            // Create-if-missing keeps the flow one-step for the user.
            var tag = await EnsureTagAssignedAsync(tagName.Trim(), SelectedTile.MediaItemId);
            StatusMessage = $"Tagged '{tag.Name}'.";
            NewTagName = string.Empty;
            await RefreshItemAsync(SelectedTile.MediaItemId);
        }
        catch (DuplicateEntityException)
        {
            StatusMessage = $"'{tagName.Trim()}' is already on this picture.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to add tag '{Tag}' to item {Id}.", tagName, SelectedTile.MediaItemId);
            StatusMessage = "Could not add tag — see logs.";
        }
    }

    private async Task RemoveTagAsync(Tag? tag)
    {
        if (SelectedTile is null || tag is null)
        {
            return;
        }

        try
        {
            await _tags.RemoveFromMediaItemAsync(SelectedTile.MediaItemId, tag.Id);
            StatusMessage = $"Removed tag '{tag.Name}'.";
            await RefreshItemAsync(SelectedTile.MediaItemId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove tag {Id} from item {ItemId}.", tag.Id, SelectedTile.MediaItemId);
            StatusMessage = "Could not remove tag — see logs.";
        }
    }

    private async Task AddToAlbumAsync(AlbumSummary? album)
    {
        if (SelectedTile is null || album is null)
        {
            return;
        }

        try
        {
            await _albums.AddItemAsync(album.Id, SelectedTile.MediaItemId);
            StatusMessage = $"Added to album '{album.Name}'.";
            await RefreshAvailableAlbumsAsync(); // Counts changed.
        }
        catch (DuplicateEntityException)
        {
            StatusMessage = $"Already in album '{album.Name}'.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to add item {Id} to album {AlbumId}.", SelectedTile.MediaItemId, album.Id);
            StatusMessage = "Could not add to album — see logs.";
        }
    }

    /// <summary>Reloads one item's projection into its tile and the open details panel.</summary>
    protected async Task RefreshItemAsync(long mediaItemId)
    {
        var entry = await _detailQuery.FindDetailAsync(mediaItemId);
        if (entry is null)
        {
            return;
        }

        foreach (var row in Rows)
        {
            foreach (var tile in row.Tiles.Where(tile => tile.MediaItemId == mediaItemId))
            {
                tile.UpdateFrom(entry);
            }
        }

        if (SelectedTile?.MediaItemId == mediaItemId)
        {
            var tags = await _tags.GetForMediaItemAsync(mediaItemId);
            Details = new GalleryDetailsViewModel(entry, tags, _thumbnailCacheRoot, _geocoder, _videoPlayerService);
        }
    }

    public void SelectTile(GalleryTileViewModel? tile)
    {
        if (tile is null)
        {
            SelectedTile = null;
            return;
        }

        bool isCtrlPressed = false;
        try
        {
            isCtrlPressed = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0;
        }
        catch
        {
            // Fallback for non-WPF headless test runners
            isCtrlPressed = false;
        }

        if (isCtrlPressed)
        {
            ToggleTileSelection(tile);
            return;
        }

        // Normal single click: if multi-selection is active, we can either clear or keep.
        // Standard Windows Photos UX: single click selects tile and opens details, clearing multi-selection unless Ctrl is held.
        if (SelectedTiles.Count > 0)
        {
            ClearSelection();
        }

        SelectedTile = tile;
    }

    public void ToggleTileSelection(GalleryTileViewModel? tile)
    {
        if (tile is null)
        {
            return;
        }

        if (SelectedTiles.Contains(tile))
        {
            tile.IsSelected = false;
            SelectedTiles.Remove(tile);
        }
        else
        {
            tile.IsSelected = true;
            SelectedTiles.Add(tile);
        }

        UpdateMultiSelectState();
    }

    public void SelectAll()
    {
        var allTiles = Rows.SelectMany(r => r.Tiles).ToList();
        SelectedTiles.Clear();
        foreach (var tile in allTiles)
        {
            tile.IsSelected = true;
            SelectedTiles.Add(tile);
        }

        UpdateMultiSelectState();
    }

    public void ClearSelection()
    {
        foreach (var tile in SelectedTiles)
        {
            tile.IsSelected = false;
        }

        SelectedTiles.Clear();
        UpdateMultiSelectState();
    }

    private void UpdateMultiSelectState()
    {
        SelectedCount = SelectedTiles.Count;
        IsMultiSelectActive = SelectedCount > 0 || IsBatchRunning;
        if (IsMultiSelectActive)
        {
            _ = RefreshAvailableAlbumsAsync();
        }
        else
        {
            BatchOutcomeText = string.Empty; // Nothing is selected, so no stale result to show.
        }

        UpdateBatchCommandStates();
    }

    private void UpdateBatchCommandStates()
    {
        BatchToggleFavoriteCommand.NotifyCanExecuteChanged();
        BatchSetRatingCommand.NotifyCanExecuteChanged();
        BatchAddTagCommand.NotifyCanExecuteChanged();
        BatchAddToAlbumCommand.NotifyCanExecuteChanged();
        CancelBatchCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Starts a cancellable batch; callers must call <see cref="CompleteBatch"/> in a finally block.</summary>
    private CancellationToken BeginBatch(int total)
    {
        _batchCts?.Dispose();
        _batchCts = new CancellationTokenSource();
        BatchTotal = total;
        BatchProcessed = 0;
        IsBatchWritePhase = true;
        BatchProgressText = $"Applying the change to {total:N0} photo(s)…";
        BatchOutcomeText = string.Empty;
        IsBatchRunning = true;
        UpdateBatchCommandStates();
        return _batchCts.Token;
    }

    private void CompleteBatch()
    {
        IsBatchRunning = false;
        BatchProgressText = string.Empty;
        BatchProcessed = 0;
        BatchTotal = 0;
        IsBatchWritePhase = false;
        _batchCts?.Dispose();
        _batchCts = null;
        UpdateBatchCommandStates();
    }

    /// <summary>Switches the progress bar from the atomic write to the per-item read-back.</summary>
    private void BeginBatchRefresh(int itemCount)
    {
        IsBatchWritePhase = false;
        BatchProcessed = 0;
        BatchTotal = itemCount;
        BatchProgressText = $"Refreshing 0 of {itemCount:N0}…";
    }

    private void AdvanceBatchRefresh(int processed, int total)
    {
        BatchProcessed = processed;
        BatchProgressText = $"Refreshing {processed:N0} of {total:N0}…";
    }

    private void CancelBatch()
    {
        if (_batchCts is { IsCancellationRequested: false } cts)
        {
            cts.Cancel();
            StatusMessage = "Cancelling batch operation…";
        }
    }

    /// <summary>
    /// Refreshes the affected tiles one by one, observing cancellation between items. A single
    /// unreadable projection is logged and skipped so one bad row cannot hide the rest.
    /// </summary>
    private async Task<IReadOnlyList<long>> RefreshBatchItemsAsync(
        IReadOnlyList<long> ids,
        CancellationToken cancellationToken)
    {
        var notRefreshed = new List<long>();
        for (int index = 0; index < ids.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await RefreshItemAsync(ids[index]);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Batch refresh failed for media item {MediaItemId}.", ids[index]);
                notRefreshed.Add(ids[index]);
            }

            AdvanceBatchRefresh(index + 1, ids.Count);
        }

        return notRefreshed;
    }

    /// <summary>
    /// A cancel before the atomic write committed changed nothing; a cancel during the
    /// read-back refresh leaves the write durably applied but the view only partly synced.
    /// </summary>
    private void ReportBatchCancelled(int itemCount, bool writeCommitted)
    {
        StatusMessage = writeCommitted
            ? $"Batch applied to {itemCount:N0} item(s); the view refresh was interrupted. Reload the view to see the result."
            : "Batch cancelled — no photos were changed.";
    }

    /// <summary>Remembers file names at batch start so outcome text stays stable mid-run.</summary>
    private static IReadOnlyDictionary<long, string> SnapshotFileNames(IEnumerable<GalleryTileViewModel> tiles)
    {
        var names = new Dictionary<long, string>();
        foreach (var tile in tiles)
        {
            names[tile.MediaItemId] = tile.FileName;
        }

        return names;
    }

    /// <summary>Names up to three ids, then summarizes the remainder.</summary>
    private static string DescribeItems(IReadOnlyList<long> ids, IReadOnlyDictionary<long, string> names)
    {
        const int maxShown = 3;
        var labels = ids
            .Select(id => names.TryGetValue(id, out var name) ? name : $"#{id}")
            .ToList();
        var shown = string.Join(", ", labels.Take(maxShown));
        return labels.Count > maxShown ? $"{shown} (+{labels.Count - maxShown:N0} more)" : shown;
    }

    /// <summary>
    /// Publishes the batch result: counts in the status line, and the affected file names in
    /// the floating bar so skipped or unrefreshed photos are identifiable, not just countable.
    /// </summary>
    private void ReportBatchOutcome(
        string baseMessage,
        BulkWriteResult writeResult,
        string skipReason,
        IReadOnlyList<long> notRefreshed,
        IReadOnlyDictionary<long, string> names)
    {
        var status = writeResult.ChangedCount == 0 && writeResult.SkippedCount > 0
            ? $"Nothing changed — {writeResult.SkippedCount:N0} photo(s) skipped ({skipReason})."
            : baseMessage;

        if (writeResult.SkippedCount > 0 && writeResult.ChangedCount > 0)
        {
            status += $" {writeResult.SkippedCount:N0} skipped ({skipReason}).";
        }

        if (notRefreshed.Count > 0)
        {
            status += $" {notRefreshed.Count:N0} tile(s) not refreshed — see logs.";
        }

        StatusMessage = status;

        var parts = new List<string>();
        if (writeResult.SkippedCount > 0)
        {
            parts.Add($"Skipped: {DescribeItems(writeResult.SkippedIds, names)}");
        }

        if (notRefreshed.Count > 0)
        {
            parts.Add($"Not refreshed: {DescribeItems(notRefreshed, names)}");
        }

        BatchOutcomeText = string.Join(" · ", parts);
    }

    private async Task BatchToggleFavoriteAsync()
    {
        if (SelectedTiles.Count == 0 || IsBatchRunning)
        {
            return;
        }

        var ids = SelectedTiles.Select(t => t.MediaItemId).Distinct().ToList();
        var names = SnapshotFileNames(SelectedTiles);
        bool targetFavorite = SelectedTiles.Any(t => !t.IsFavorite);
        var cancellationToken = BeginBatch(ids.Count);
        var writeCommitted = false;

        try
        {
            var writeResult = await _mediaItems.SetFavoritesAsync(ids, targetFavorite, cancellationToken);
            writeCommitted = true;
            BeginBatchRefresh(writeResult.ChangedCount);

            var notRefreshed = await RefreshBatchItemsAsync(writeResult.ChangedIds, cancellationToken);

            ReportBatchOutcome(
                targetFavorite
                    ? $"Marked {writeResult.ChangedCount:N0} item(s) as favorite."
                    : $"Removed {writeResult.ChangedCount:N0} item(s) from favorites.",
                writeResult,
                "no longer in the catalog",
                notRefreshed,
                names);
        }
        catch (OperationCanceledException)
        {
            ReportBatchCancelled(ids.Count, writeCommitted);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to batch toggle favorites for {Count} items.", ids.Count);
            StatusMessage = "Could not update favorites for batch — see logs.";
        }
        finally
        {
            CompleteBatch();
        }
    }

    private async Task BatchSetRatingAsync(int? rating)
    {
        if (SelectedTiles.Count == 0 || IsBatchRunning)
        {
            return;
        }

        var ids = SelectedTiles.Select(t => t.MediaItemId).Distinct().ToList();
        var names = SnapshotFileNames(SelectedTiles);
        var cancellationToken = BeginBatch(ids.Count);
        var writeCommitted = false;

        try
        {
            var writeResult = await _mediaItems.SetRatingsAsync(ids, rating, cancellationToken);
            writeCommitted = true;
            BeginBatchRefresh(writeResult.ChangedCount);

            var notRefreshed = await RefreshBatchItemsAsync(writeResult.ChangedIds, cancellationToken);

            ReportBatchOutcome(
                rating is null
                    ? $"Cleared rating for {writeResult.ChangedCount:N0} item(s)."
                    : $"Rated {writeResult.ChangedCount:N0} item(s) {rating} star(s).",
                writeResult,
                "no longer in the catalog",
                notRefreshed,
                names);
        }
        catch (OperationCanceledException)
        {
            ReportBatchCancelled(ids.Count, writeCommitted);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to batch set rating for {Count} items.", ids.Count);
            StatusMessage = "Could not set rating for batch — see logs.";
        }
        finally
        {
            CompleteBatch();
        }
    }

    private async Task BatchAddTagAsync()
    {
        if (SelectedTiles.Count == 0 || string.IsNullOrWhiteSpace(BatchTagName) || IsBatchRunning)
        {
            return;
        }

        var tagName = BatchTagName.Trim();
        var ids = SelectedTiles.Select(t => t.MediaItemId).Distinct().ToList();
        var names = SnapshotFileNames(SelectedTiles);
        var cancellationToken = BeginBatch(ids.Count);
        var writeCommitted = false;

        try
        {
            var existing = (await _tags.GetAllAsync(cancellationToken)).FirstOrDefault(
                candidate => string.Equals(candidate.Name, tagName, StringComparison.OrdinalIgnoreCase));
            var tag = existing ?? await _tags.CreateAsync(tagName, cancellationToken);

            // Cancellation before assignment rolls back cleanly; a just-created empty tag is
            // harmless and deliberately not deleted (deletes are never automatic).
            cancellationToken.ThrowIfCancellationRequested();
            var writeResult = await _tags.AssignToMediaItemsAsync(ids, tag.Id, cancellationToken);
            writeCommitted = true;
            BeginBatchRefresh(writeResult.ChangedCount);

            var notRefreshed = await RefreshBatchItemsAsync(writeResult.ChangedIds, cancellationToken);

            ReportBatchOutcome(
                $"Tagged {writeResult.ChangedCount:N0} item(s) with '{tag.Name}'.",
                writeResult,
                "already tagged or no longer in the catalog",
                notRefreshed,
                names);
            BatchTagName = string.Empty;
        }
        catch (OperationCanceledException)
        {
            ReportBatchCancelled(ids.Count, writeCommitted);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to batch add tag '{Tag}' to {Count} items.", tagName, ids.Count);
            StatusMessage = "Could not add tag to batch — see logs.";
        }
        finally
        {
            CompleteBatch();
        }
    }

    private async Task BatchAddToAlbumAsync(AlbumSummary? album)
    {
        if (SelectedTiles.Count == 0 || album is null || IsBatchRunning)
        {
            return;
        }

        var ids = SelectedTiles.Select(t => t.MediaItemId).Distinct().ToList();
        var names = SnapshotFileNames(SelectedTiles);
        var cancellationToken = BeginBatch(ids.Count);
        var writeCommitted = false;

        try
        {
            var writeResult = await _albums.AddItemsAsync(album.Id, ids, cancellationToken);
            writeCommitted = true;
            BatchProgressText = "Updating the album list…";

            ReportBatchOutcome(
                $"Added {writeResult.ChangedCount:N0} item(s) to album '{album.Name}'.",
                writeResult,
                "already in the album or no longer in the catalog",
                [],
                names);
            await RefreshAvailableAlbumsAsync();
        }
        catch (OperationCanceledException)
        {
            ReportBatchCancelled(ids.Count, writeCommitted);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to batch add items to album {AlbumId}.", album.Id);
            StatusMessage = "Could not add batch to album — see logs.";
        }
        finally
        {
            CompleteBatch();
        }
    }

    /// <summary>Finds-or-creates a tag by name and assigns it; returns the tag.</summary>
    private async Task<Tag> EnsureTagAssignedAsync(string tagName, long mediaItemId)
    {
        var existing = (await _tags.GetAllAsync()).FirstOrDefault(
            candidate => string.Equals(candidate.Name, tagName, StringComparison.OrdinalIgnoreCase));
        var tag = existing ?? await _tags.CreateAsync(tagName);
        await _tags.AssignToMediaItemAsync(mediaItemId, tag.Id);
        return tag;
    }

    private bool CanDescribeWithAi() =>
        !_describingAi && SelectedTile is not null && _visionAssistant is not null;

    private async Task DescribeWithAiAsync()
    {
        var assistant = _visionAssistant;
        var repository = _visionSuggestions;
        if (assistant is null || repository is null || _describingAi)
        {
            return;
        }

        var tile = SelectedTile;
        if (tile is null)
        {
            return;
        }

        var mediaItemId = tile.MediaItemId;
        var fileName = tile.FileName;

        // Cheap facts first: never build a preview or round-trip when unconfigured.
        var info = assistant.Describe();
        if (!info.IsAvailable)
        {
            StatusMessage = "Local AI not detected — start LM Studio on this PC (see Diagnostics).";
            AiGuidance = "LM Studio was not detected on this PC. Start it (Developer mode server on port 1234) and try again.";
            Marshal(() =>
            {
                AvailableAiModels.Clear();
                SelectedAiModel = null;
            });
            return;
        }

        if (string.IsNullOrEmpty(info.SelectedModelId))
        {
            StatusMessage = $"AI server detected. Choose a model: set \"modelId\" in vision.json (loaded: {string.Join(", ", info.ModelIds)}).";
            AiGuidance = "Server detected, but no model selected yet. Pick one of your loaded models below and press Use — the choice is saved to vision.json.";
            Marshal(() =>
            {
                ReplaceItems(AvailableAiModels, info.ModelIds);
                SelectedAiModel = null;
            });
            return;
        }

        AiGuidance = null;
        Marshal(() =>
        {
            ReplaceItems(AvailableAiModels, info.ModelIds);
            SelectedAiModel = info.SelectedModelId;
        });

        _describingAi = true;
        IsDescribingAi = true;
        StatusMessage = $"Asking the local AI about '{fileName}'…";
        try
        {
            var fullPath = Details?.FullPath ?? tile.Entry.DisplayPath;
            var result = await assistant.AnalyzeImageAsync(fullPath);
            if (SelectedTile?.MediaItemId != mediaItemId)
            {
                return; // The user moved to another picture mid-flight.
            }

            if (!result.Success)
            {
                StatusMessage = $"AI describe failed: {result.Error}";
                AiGuidance = $"Describe failed: {result.Error}";
                return;
            }

            await repository.ReplacePendingAsync(mediaItemId, result.Caption, result.TagSuggestions, info.SelectedModelId);
            await LoadAiStateAsync(mediaItemId, _selectionVersion);
            var suffix = result.TagSuggestions.Count == 1 ? string.Empty : "s";
            StatusMessage = $"AI suggested {result.TagSuggestions.Count} tag{suffix} — accept or reject below.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AI describe failed for item {Id}.", mediaItemId);
            StatusMessage = "AI describe failed unexpectedly — see logs.";
        }
        finally
        {
            _describingAi = false;
            IsDescribingAi = false;
        }
    }

    private async Task ApplyAiModelAsync()
    {
        var assistant = _visionAssistant;
        var modelId = SelectedAiModel;
        if (assistant is null || string.IsNullOrWhiteSpace(modelId))
        {
            return;
        }

        try
        {
            assistant.SelectModel(modelId);
            StatusMessage = $"Using AI model '{modelId}'.";
            AiGuidance = null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to select AI model {Model}.", modelId);
            StatusMessage = "Could not save the model choice — see logs.";
            return;
        }

        // Continue what the user originally asked for.
        await DescribeWithAiAsync();
    }

    private async Task AcceptSuggestionAsync(VisionSuggestionRowViewModel? row)
    {
        var repository = _visionSuggestions;
        if (row is null || !row.IsPending || repository is null || SelectedTile is null)
        {
            return;
        }

        try
        {
            if (row.Kind == VisionSuggestionKind.Tag)
            {
                // The only path from advisory to approved: explicit human acceptance.
                await EnsureTagAssignedAsync(row.Content, SelectedTile.MediaItemId);
                StatusMessage = $"'{row.Content}' added.";
            }
            else
            {
                StatusMessage = "Caption accepted.";
            }

            var updated = await repository.DecideAsync(row.Id, VisionSuggestionStatus.Accepted);
            row.UpdateFrom(updated);
            await LoadAiStateAsync(updated.MediaItemId, _selectionVersion);
            if (row.Kind == VisionSuggestionKind.Tag && SelectedTile?.MediaItemId == updated.MediaItemId)
            {
                await RefreshItemAsync(updated.MediaItemId); // Tag chips reflect the new tag.
            }
        }
        catch (DuplicateEntityException)
        {
            // Already tagged: record the decision anyway.
            var updated = await repository.DecideAsync(row.Id, VisionSuggestionStatus.Accepted);
            row.UpdateFrom(updated);
            StatusMessage = $"'{row.Content}' is already on this picture — suggestion accepted.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to accept suggestion {Id}.", row.Id);
            StatusMessage = "Could not accept suggestion — see logs.";
        }
    }

    private async Task RejectSuggestionAsync(VisionSuggestionRowViewModel? row)
    {
        var repository = _visionSuggestions;
        if (row is null || !row.IsPending || repository is null)
        {
            return;
        }

        try
        {
            var updated = await repository.DecideAsync(row.Id, VisionSuggestionStatus.Rejected);
            row.UpdateFrom(updated);
            HasPendingAiSuggestions = AiSuggestions.Any(s => s.IsPending);
            StatusMessage = $"Dismissed '{row.Content}'.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to dismiss suggestion {Id}.", row.Id);
            StatusMessage = "Could not dismiss suggestion — see logs.";
        }
    }

    private async Task AcceptAllSuggestionsAsync()
    {
        var pendings = AiSuggestions.Where(s => s.IsPending).ToList();
        foreach (var row in pendings)
        {
            await AcceptSuggestionAsync(row);
        }

        HasPendingAiSuggestions = AiSuggestions.Any(s => s.IsPending);
    }

    private async Task RejectAllSuggestionsAsync()
    {
        var pendings = AiSuggestions.Where(s => s.IsPending).ToList();
        foreach (var row in pendings)
        {
            await RejectSuggestionAsync(row);
        }

        HasPendingAiSuggestions = AiSuggestions.Any(s => s.IsPending);
    }

    /// <summary>Test hook: reloads AI rows for a picture without a selection change.</summary>
    internal Task LoadAiStateForTestsAsync(long mediaItemId) => LoadAiStateAsync(mediaItemId, _selectionVersion);

    /// <summary>Reloads AI rows and the accepted caption for one picture onto the UI thread.</summary>
    private async Task LoadAiStateAsync(long mediaItemId, int selectionVersion)
    {
        var repository = _visionSuggestions;
        if (repository is null)
        {
            return;
        }

        try
        {
            var suggestions = await repository.GetForMediaItemAsync(mediaItemId);
            var caption = await repository.GetAcceptedCaptionAsync(mediaItemId);

            if (!IsCurrentSelection(mediaItemId, selectionVersion))
            {
                return;
            }

            Marshal(() =>
            {
                AiSuggestions.Clear();
                foreach (var suggestion in suggestions)
                {
                    AiSuggestions.Add(new VisionSuggestionRowViewModel(suggestion));
                }

                HasPendingAiSuggestions = suggestions.Any(s => s.Status == VisionSuggestionStatus.Pending);
                AiCaption = caption;
                AiGuidance = null;
            });
        }
        catch (Exception ex)
        {
            // This runs fire-and-forget from the selection change; a failure must never surface
            // as an unobserved task exception.
            _logger.LogError(ex, "Failed to load AI suggestions for media item {Id}.", mediaItemId);
        }
    }

    public async Task AssignFaceAsync(FaceTagViewModel? face, PersonSummary? person)
    {
        var repo = _personRepository;
        if (face is null || person is null || repo is null)
        {
            return;
        }

        try
        {
            await repo.AssignFaceAsync(person.Id, face.FaceId);
            face.PersonId = person.Id;
            face.PersonName = person.Name;
            StatusMessage = $"Assigned face to '{person.Name}'.";
            await RefreshAvailablePeopleAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to assign face {FaceId} to person {PersonId}.", face.FaceId, person.Id);
            StatusMessage = "Could not assign face — see logs.";
        }
    }

    public async Task UnassignFaceAsync(FaceTagViewModel? face)
    {
        var repo = _personRepository;
        if (face is null || repo is null)
        {
            return;
        }

        try
        {
            await repo.UnassignFaceAsync(face.FaceId);
            face.PersonId = null;
            face.PersonName = null;
            StatusMessage = "Unassigned face.";
            await RefreshAvailablePeopleAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to unassign face {FaceId}.", face.FaceId);
            StatusMessage = "Could not unassign face — see logs.";
        }
    }

    public async Task RemoveFaceAsync(FaceTagViewModel? face)
    {
        var repo = _personRepository;
        if (face is null || repo is null)
        {
            return;
        }

        try
        {
            await repo.DeleteFaceAsync(face.FaceId);
            Marshal(() => DetectedFaces.Remove(face));
            StatusMessage = "Removed face detection.";

            if (!string.IsNullOrWhiteSpace(_thumbnailCacheRoot))
            {
                var cropPath = Path.Combine(_thumbnailCacheRoot, "faces", $"{face.FaceId}.jpg");
                if (File.Exists(cropPath))
                {
                    try
                    {
                        File.Delete(cropPath);
                    }
                    catch
                    {
                    }
                }
            }

            await RefreshAvailablePeopleAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete face {FaceId}.", face.FaceId);
            StatusMessage = "Could not remove face — see logs.";
        }
    }

    public async Task CreatePersonAndAssignFaceAsync(FaceTagViewModel? face, string? newPersonName)
    {
        var repo = _personRepository;
        if (face is null || string.IsNullOrWhiteSpace(newPersonName) || repo is null)
        {
            return;
        }

        try
        {
            var person = await repo.CreateAsync(newPersonName.Trim());
            await repo.AssignFaceAsync(person.Id, face.FaceId);
            face.PersonId = person.Id;
            face.PersonName = person.Name;
            StatusMessage = $"Created person '{person.Name}' and assigned face.";
            await RefreshAvailablePeopleAsync();
        }
        catch (DuplicateEntityException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create person and assign face.");
            StatusMessage = "Could not create person — see logs.";
        }
    }

    private async Task DetectFacesInSelectedPhotoAsync()
    {
        var analyzer = _faceAnalyzer;
        var repo = _personRepository;
        if (analyzer is null || repo is null || IsDetectingFaces || SelectedTile is null)
        {
            return;
        }

        var tile = SelectedTile;
        var mediaItemId = tile.MediaItemId;

        var info = analyzer.Describe();
        if (!info.IsAvailable)
        {
            StatusMessage = "Face models not found (see Diagnostics).";
            FaceGuidance = "Face model pack not found. Place yunet.onnx and sface.onnx in the models folder.";
            return;
        }

        FaceGuidance = null;
        IsDetectingFaces = true;
        StatusMessage = $"Detecting faces in '{tile.FileName}'…";

        try
        {
            var fullPath = Details?.FullPath ?? tile.Entry.DisplayPath;
            var result = await analyzer.AnalyzeAsync(fullPath);
            if (SelectedTile?.MediaItemId != mediaItemId)
            {
                return;
            }

            if (!result.Success)
            {
                StatusMessage = $"Face detection failed: {result.Error}";
                FaceGuidance = result.Error;
                return;
            }

            var fileInfo = new FileInfo(fullPath);
            var sizeBytes = fileInfo.Exists ? fileInfo.Length : 0L;
            var lastWriteUtc = fileInfo.Exists ? fileInfo.LastWriteTimeUtc : DateTimeOffset.UtcNow;
            await repo.StoreFacesForMediaItemAsync(mediaItemId, sizeBytes, lastWriteUtc, result.Faces);
            await LoadFacesAsync(mediaItemId, _selectionVersion);
            var count = result.Faces.Count;
            StatusMessage = count == 0 ? "No faces detected in this photo." : $"Found {count} face{(count == 1 ? string.Empty : "s")} in photo.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Face detection failed for item {Id}.", mediaItemId);
            StatusMessage = "Face detection failed unexpectedly — see logs.";
        }
        finally
        {
            IsDetectingFaces = false;
        }
    }

    internal Task LoadFacesForTestsAsync(long mediaItemId) => LoadFacesAsync(mediaItemId, _selectionVersion);

    private async Task LoadFacesAsync(long mediaItemId, int selectionVersion)
    {
        var repo = _personRepository;
        if (repo is null)
        {
            return;
        }

        try
        {
            var faces = await repo.GetFacesForMediaItemAsync(mediaItemId);
            if (!IsCurrentSelection(mediaItemId, selectionVersion))
            {
                return;
            }

            var sortedFaces = faces.OrderBy(f => f.X).ToList();

            var faceVms = new List<FaceTagViewModel>(sortedFaces.Count);
            for (var i = 0; i < sortedFaces.Count; i++)
            {
                var face = sortedFaces[i];
                var hint = DeterminePositionHint(i, sortedFaces.Count);
                string? initialThumb = null;
                if (!string.IsNullOrWhiteSpace(_thumbnailCacheRoot))
                {
                    var cachedPath = Path.Combine(_thumbnailCacheRoot, "faces", $"{face.Id}.jpg");
                    if (File.Exists(cachedPath))
                    {
                        initialThumb = cachedPath;
                    }
                }

                faceVms.Add(new FaceTagViewModel(face, i + 1, hint, initialThumb));
            }

            Marshal(() =>
            {
                DetectedFaces.Clear();
                foreach (var vm in faceVms)
                {
                    DetectedFaces.Add(vm);
                }
            });

            if (_thumbnailGenerator is not null && !string.IsNullOrWhiteSpace(_thumbnailCacheRoot))
            {
                var missingCropVms = faceVms.Where(v => v.ThumbnailPath is null).ToList();
                if (missingCropVms.Count > 0)
                {
                    var sourcePath = Details?.FullPath ?? SelectedTile?.Entry.DisplayPath;
                    if (string.IsNullOrWhiteSpace(sourcePath))
                    {
                        var item = await _mediaItems.FindByIdAsync(mediaItemId);
                        sourcePath = item?.DisplayPath;
                    }

                    if (!string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath))
                    {
                        _ = Task.Run(async () =>
                        {
                            var facesDir = Path.Combine(_thumbnailCacheRoot, "faces");
                            foreach (var faceVm in missingCropVms)
                            {
                                try
                                {
                                    var cropPath = Path.Combine(facesDir, $"{faceVm.FaceId}.jpg");
                                    if (!File.Exists(cropPath))
                                    {
                                        await _thumbnailGenerator.GenerateCropAsync(
                                            sourcePath,
                                            cropPath,
                                            faceVm.X,
                                            faceVm.Y,
                                            faceVm.Width,
                                            faceVm.Height,
                                            maxEdgePixels: 96);
                                    }

                                    if (File.Exists(cropPath))
                                    {
                                        Marshal(() => faceVm.ThumbnailPath = cropPath);
                                    }
                                }
                                catch (Exception ex)
                                {
                                    _logger.LogDebug(ex, "Failed to generate thumbnail crop for face {FaceId}.", faceVm.FaceId);
                                }
                            }
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load faces for item {Id}.", mediaItemId);
        }
    }

    private static string DeterminePositionHint(int index, int totalCount)
    {
        if (totalCount <= 1)
        {
            return string.Empty;
        }

        if (totalCount == 2)
        {
            return index == 0 ? "Left" : "Right";
        }

        if (totalCount == 3)
        {
            return index switch
            {
                0 => "Left",
                1 => "Center",
                _ => "Right",
            };
        }

        if (totalCount == 4)
        {
            return index switch
            {
                0 => "Far Left",
                1 => "Center-Left",
                2 => "Center-Right",
                _ => "Far Right",
            };
        }

        var fraction = (double)index / (totalCount - 1);
        return fraction switch
        {
            < 0.2 => "Far Left",
            < 0.4 => "Left",
            < 0.6 => "Center",
            < 0.8 => "Right",
            _ => "Far Right",
        };
    }

    private async Task RefreshAvailablePeopleAsync()
    {
        var repo = _personRepository;
        if (repo is null)
        {
            return;
        }

        try
        {
            var people = await repo.GetAllSummariesAsync();
            Marshal(() => ReplaceItems(AvailablePeople, people));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to refresh available people.");
        }
    }

    private async Task LoadOcrAsync(long mediaItemId, int selectionVersion)
    {
        ExtractedOcrText = null;
        OcrGuidance = null;
        var repo = _ocrRepository;
        if (repo is null)
        {
            return;
        }

        try
        {
            var record = await repo.FindByMediaItemIdAsync(mediaItemId);
            if (IsCurrentSelection(mediaItemId, selectionVersion))
            {
                ExtractedOcrText = record?.FullText;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load OCR text for media item {Id}.", mediaItemId);
        }
    }

    private async Task ExtractOcrForSelectedPhotoAsync()
    {
        var extractor = _ocrExtractor;
        var repo = _ocrRepository;
        if (extractor is null || repo is null || IsExtractingOcr || SelectedTile is null)
        {
            return;
        }

        var tile = SelectedTile;
        var mediaItemId = tile.MediaItemId;

        var info = extractor.Describe();
        if (!info.IsAvailable)
        {
            StatusMessage = "OCR models not found (see Diagnostics).";
            OcrGuidance = "OCR model pack not found. Place det.onnx, rec.onnx, and keys.txt in the models folder.";
            return;
        }

        OcrGuidance = null;
        IsExtractingOcr = true;
        StatusMessage = $"Extracting text from '{tile.FileName}'…";

        try
        {
            var fullPath = Details?.FullPath ?? tile.Entry.DisplayPath;
            var result = await extractor.ExtractTextAsync(fullPath);
            if (SelectedTile?.MediaItemId != mediaItemId)
            {
                return;
            }

            if (!result.Success)
            {
                StatusMessage = $"OCR extraction failed: {result.Error}";
                OcrGuidance = result.Error;
                return;
            }

            var fileInfo = new FileInfo(fullPath);
            var sizeBytes = fileInfo.Exists ? fileInfo.Length : 0L;
            var lastWriteUtc = fileInfo.Exists ? fileInfo.LastWriteTimeUtc : DateTimeOffset.UtcNow;
            var wordCount = result.Lines.Sum(l => l.Words.Count);

            await repo.StoreAsync(mediaItemId, result.FullText, result.Lines.Count, wordCount, sizeBytes, lastWriteUtc);
            ExtractedOcrText = result.FullText;

            StatusMessage = string.IsNullOrWhiteSpace(result.FullText)
                ? "No text detected in this photo."
                : $"Extracted {result.Lines.Count} line(s) ({wordCount} word(s)) in photo.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "OCR extraction failed for item {Id}.", mediaItemId);
            StatusMessage = "OCR extraction failed — see logs.";
        }
        finally
        {
            IsExtractingOcr = false;
        }
    }

    /// <summary>Helper method for unit tests to verify OCR loading.</summary>
    public async Task LoadOcrForTestsAsync(long mediaItemId) => await LoadOcrAsync(mediaItemId, _selectionVersion);

    protected void CloseDetails()
    {
        SelectedTile = null;
        Details = null;
        AiSuggestions.Clear();
        AiCaption = null;
        HasPendingAiSuggestions = false;
        DetectedFaces.Clear();
        AvailablePeople.Clear();
        FaceGuidance = null;
        ExtractedOcrText = null;
        OcrGuidance = null;
    }

    protected void ReplaceRows(IReadOnlyList<GalleryTileViewModel> tiles, int columns)
    {
        var rows = ChunkIntoRows(tiles, columns)
            .Select(row => new GalleryRow(row))
            .ToList();

        Rows.Clear();
        foreach (var row in rows)
        {
            Rows.Add(row);
        }
    }

    protected static void ReplaceItems<T>(ObservableCollection<T> collection, IEnumerable<T> items)
    {
        collection.Clear();
        foreach (var item in items)
        {
            collection.Add(item);
        }
    }
}

/// <summary>One gallery cell: an image item plus its resolved Grid-thumbnail path.</summary>
public sealed partial class GalleryTileViewModel : ObservableObject
{
    private const string NotAvailable = "—";

    [ObservableProperty]
    private bool _isSelected;

    public GalleryTileViewModel(GalleryEntry entry, string thumbnailCacheRoot)
    {
        Entry = entry;
        var relative = entry.GridThumbnailRelativePath;
        GridThumbnailPath = relative is null ? null : Path.Combine(thumbnailCacheRoot, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    public GalleryEntry Entry { get; private set; }

    public long MediaItemId => Entry.MediaItemId;

    public string FileName => Entry.FileName;

    public string Extension => Entry.Extension;

    public bool HasThumbnail => GridThumbnailPath is not null;

    /// <summary>Absolute cache path of the Grid variant, or null when not generated.</summary>
    public string? GridThumbnailPath { get; }

    public bool IsFavorite => Entry.IsFavorite;

    public string DateTakenText => Entry.DateTakenUtc?.ToString("yyyy-MM-dd") ?? NotAvailable;

    public bool IsVideo => Entry.IsVideo;

    public string? DurationText => Entry.DurationFormatted;

    /// <summary>Replaces the projected facts after an edit (favorite/rating/tag changes).</summary>
    public void UpdateFrom(GalleryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.MediaItemId != MediaItemId)
        {
            throw new ArgumentException("Entry belongs to a different media item.", nameof(entry));
        }

        Entry = entry;
    }

    public override string ToString() => FileName;
}

/// <summary>One virtualized row of gallery tiles.</summary>
public sealed class GalleryRow(IReadOnlyList<GalleryTileViewModel> tiles)
{
    public IReadOnlyList<GalleryTileViewModel> Tiles { get; } = tiles;

    public override string ToString() => $"Row of {Tiles.Count}";
}

/// <summary>The details panel content for one selected picture.</summary>
public sealed class GalleryDetailsViewModel
{
    private const string NotAvailable = "—";

    private readonly GalleryEntry _entry;

    private readonly string _thumbnailCacheRoot;

    private readonly IOfflineReverseGeocoder? _geocoder;

    private readonly IVideoPlayerService? _videoPlayerService;

    public GalleryDetailsViewModel(
        GalleryEntry entry,
        IReadOnlyList<Tag> tags,
        string thumbnailCacheRoot,
        IOfflineReverseGeocoder? geocoder = null,
        IVideoPlayerService? videoPlayerService = null)
    {
        _entry = entry;
        Tags = [.. tags];
        _thumbnailCacheRoot = thumbnailCacheRoot;
        _geocoder = geocoder;
        _videoPlayerService = videoPlayerService;

        PlayVideoCommand = new RelayCommand(PlayVideo, () => IsVideo && !string.IsNullOrWhiteSpace(FullPath));
    }

    public IRelayCommand PlayVideoCommand { get; }

    public bool CanPlayVideo => IsVideo && !string.IsNullOrWhiteSpace(FullPath);

    private void PlayVideo()
    {
        _videoPlayerService?.OpenVideo(FullPath, FileName, Entry.DurationSeconds);
    }

    public GalleryEntry Entry => _entry;

    public IReadOnlyList<Tag> Tags { get; }

    public long MediaItemId => Entry.MediaItemId;

    public string FileName => Entry.FileName;

    public string Folder => Entry.DirectoryPath;

    public string FullPath => Entry.DisplayPath;

    public bool IsVideo => Entry.IsVideo;

    public string Duration => Entry.DurationFormatted ?? (IsVideo ? "Unknown" : NotAvailable);

    public string? PreviewPath => Entry.PreviewThumbnailRelativePath is null
        ? null
        : Path.Combine(_thumbnailCacheRoot, Entry.PreviewThumbnailRelativePath.Replace('/', Path.DirectorySeparatorChar));

    public string Camera => string.IsNullOrWhiteSpace(Entry.CameraMake) && string.IsNullOrWhiteSpace(Entry.CameraModel)
        ? "Unknown camera"
        : string.Join(" ", new[] { Entry.CameraMake, Entry.CameraModel }.Where(part => !string.IsNullOrWhiteSpace(part)));

    public string DateTaken => Entry.DateTakenUtc?.ToString("yyyy-MM-dd HH:mm") ?? "Not recorded";

    public string Dimensions => Entry.WidthPx is null || Entry.HeightPx is null
        ? "Not analyzed"
        : $"{Entry.WidthPx} × {Entry.HeightPx} px";

    public bool HasGps => Entry.GpsLatitude.HasValue && Entry.GpsLongitude.HasValue;

    public string Gps => Entry.GpsLatitude is null || Entry.GpsLongitude is null
        ? "No GPS data"
        : $"{Entry.GpsLatitude.Value:F5}, {Entry.GpsLongitude.Value:F5}";

    public string PlaceName => (Entry.GpsLatitude.HasValue && Entry.GpsLongitude.HasValue && _geocoder is not null)
        ? (_geocoder.FindNearestPlace(Entry.GpsLatitude.Value, Entry.GpsLongitude.Value)?.FormattedLocation ?? "Recorded location")
        : (HasGps ? "Location recorded" : "No GPS data");
}

/// <summary>One AI suggestion row in the details panel; decisions update it in place.</summary>
public sealed class VisionSuggestionRowViewModel
{
    public VisionSuggestionRowViewModel(VisionSuggestion suggestion) => Source = suggestion;

    public VisionSuggestion Source { get; private set; }

    public long Id => Source.Id;

    public VisionSuggestionKind Kind => Source.Kind;

    /// <summary>Tag name or caption text.</summary>
    public string Content => Source.Content;

    public bool IsPending => Source.Status == VisionSuggestionStatus.Pending;

    public string StatusText => Source.Status switch
    {
        VisionSuggestionStatus.Pending => string.Empty,
        VisionSuggestionStatus.Accepted or VisionSuggestionStatus.Edited => "✓ accepted",
        VisionSuggestionStatus.Rejected => "✕ dismissed",
        _ => string.Empty,
    };

    public void UpdateFrom(VisionSuggestion suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        if (suggestion.Id != Id)
        {
            throw new ArgumentException("Belongs to a different suggestion.", nameof(suggestion));
        }

        Source = suggestion;
    }
}
