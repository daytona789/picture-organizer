using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Entities;
using PictureOrganizer.Core.Exceptions;
using PictureOrganizer.Core.Gallery;

namespace PictureOrganizer.App.ViewModels;

/**
 * Structured search (ADR 0012) plus meaning-based search (ADR 0017). Structured text
 * applies on Enter or the Search button; toggling a structured filter re-runs
 * immediately. In AI mode, searching first brings the library's embedding index up to
 * date (fast when already built), then ranks by cosine similarity to the query.
 */
public sealed partial class SearchViewModel : PagedTileBrowserViewModelBase
{
    private readonly ISearchQuery _searchQuery;

    private readonly ISemanticIndexer _semanticIndexer;

    private readonly ITagRepository _tags;

    private readonly ILogger<SearchViewModel> _logger;

    private bool _suppressFilterRerun;

    private bool _semanticRunInFlight;

    public SearchViewModel(
        ISearchQuery searchQuery,
        ISemanticIndexer semanticIndexer,
        IGalleryQuery detailQuery,
        ILibraryRepository libraries,
        IMediaItemRepository mediaItems,
        ITagRepository tags,
        IAlbumRepository albums,
        IApplicationPaths applicationPaths,
        ILogger<SearchViewModel> logger,
        Action<Action>? uiMarshal = null,
        ILocalVisionAssistant? visionAssistant = null,
        IVisionSuggestionRepository? visionSuggestions = null,
        IPersonRepository? personRepository = null,
        IFaceAnalyzer? faceAnalyzer = null,
        IOcrRepository? ocrRepository = null,
        IOcrExtractor? ocrExtractor = null,
        IThumbnailGenerator? thumbnailGenerator = null) : base(
            "Search",
            detailQuery,
            libraries,
            mediaItems,
            tags,
            albums,
            applicationPaths.ThumbnailCacheDirectory,
            logger,
            uiMarshal,
            visionAssistant,
            visionSuggestions,
            personRepository,
            faceAnalyzer,
            ocrRepository,
            ocrExtractor,
            thumbnailGenerator)
    {
        _searchQuery = searchQuery ?? throw new ArgumentNullException(nameof(searchQuery));
        _semanticIndexer = semanticIndexer ?? throw new ArgumentNullException(nameof(semanticIndexer));
        _tags = tags ?? throw new ArgumentNullException(nameof(tags));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        RunSearchCommand = new RelayCommand(RunSearch);
        SaveSearchAsSmartAlbumCommand = new AsyncRelayCommand(SaveSearchAsSmartAlbumAsync);
    }

    protected override string EmptyLibraryGuidance =>
        "Add and scan a library on the Library page, then search its file and folder names here.";

    protected override string LoadedStatusSuffix => "matching your search";

    /// <summary>Free-text terms; applied when the user presses Enter or clicks Search.</summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>When true, the search matches by meaning (local CLIP embeddings).</summary>
    [ObservableProperty]
    private bool _semanticMode;

    /// <summary>The natural-language query used in AI mode.</summary>
    [ObservableProperty]
    private string _semanticText = string.Empty;

    /// <summary>Show favorites only; re-runs the search immediately.</summary>
    [ObservableProperty]
    private bool _favoritesOnly;

    /// <summary>Minimum star rating, or null for any; re-runs the search immediately.</summary>
    [ObservableProperty]
    private int? _minRatingChoice;

    /// <summary>Selected tag filter, or null for any tag.</summary>
    [ObservableProperty]
    private Tag? _selectedTagFilter;

    public ObservableCollection<Tag> TagFilters { get; } = [];

    public IRelayCommand RunSearchCommand { get; }
    public IAsyncRelayCommand SaveSearchAsSmartAlbumCommand { get; }

    private void RunSearch()
    {
        if (SelectedLibrary is not null)
        {
            if (SemanticMode && !string.IsNullOrWhiteSpace(SemanticText))
            {
                _ = PrepareIndexAndRunAsync();
                return;
            }

            _ = ReloadFromOffsetZeroAsync();
        }
    }

    /// <summary>
    /// AI-mode pipeline: refresh embeddings incrementally (near-instant once built), then
    /// rank results by meaning. A missing model pack surfaces setup guidance instead of
    /// an error; concurrent runs are folded into the in-flight one.
    /// </summary>
    private async Task PrepareIndexAndRunAsync()
    {
        if (_semanticRunInFlight || SelectedLibrary is null)
        {
            return;
        }

        _semanticRunInFlight = true;
        try
        {
            StatusMessage = "Preparing AI index…";
            var progress = new MarshaledProgress<SemanticIndexProgress>(report =>
            {
                if (report.FilesToProcess > 0)
                {
                    StatusMessage = $"Building AI index… {report.FilesProcessed:N0} / {report.FilesToProcess:N0} pictures embedded";
                }
            }, Marshal);

            var result = await _semanticIndexer.IndexAsync(SelectedLibrary.Library.Id, progress);
            if (!result.ModelAvailable)
            {
                StatusMessage = "AI search needs a local model pack — setup steps in docs/decisions/0016.";
                return;
            }

            await ReloadFromOffsetZeroAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Semantic search preparation failed.");
            StatusMessage = "Could not prepare AI search — see logs.";
        }
        finally
        {
            _semanticRunInFlight = false;
        }
    }

    partial void OnFavoritesOnlyChanged(bool value) => RunSearch();

    partial void OnMinRatingChoiceChanged(int? value)
    {
        if (value is 0)
        {
            return; // Placeholder index of the "Any rating" entry, not a real rating.
        }

        RunSearch();
    }

    partial void OnSelectedTagFilterChanged(Tag? value)
    {
        if (!_suppressFilterRerun)
        {
            RunSearch();
        }
    }

    protected override Task<GalleryPageResult> FetchPageAsync(int offset, int limit)
    {
        var semantic = SemanticMode && !string.IsNullOrWhiteSpace(SemanticText)
            ? SemanticText
            : null;
        return _searchQuery.SearchAsync(new SearchRequest(
            SelectedLibrary!.Library.Id,
            SemanticMode ? string.Empty : SearchText,
            FavoritesOnly,
            MinRatingChoice,
            SelectedTagFilter?.Id,
            offset,
            limit,
            semantic));
    }

    protected override async Task OnLibraryActivatedAsync()
    {
        try
        {
            var allTags = await _tags.GetAllAsync();

            // Suppress the rerun while refreshing: swapping the list (and clearing the
            // selection) is bookkeeping, not a user filter change.
            _suppressFilterRerun = true;
            try
            {
                ReplaceItems(TagFilters, allTags);
                SelectedTagFilter = null;
            }
            finally
            {
                _suppressFilterRerun = false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load tag filters for search.");
        }
    }

    public async Task SaveSearchAsSmartAlbumAsync()
    {
        var criteria = new SmartAlbumCriteria
        {
            FavoritesOnly = FavoritesOnly,
            MinRating = MinRatingChoice,
            TagId = SelectedTagFilter?.Id,
            TagName = SelectedTagFilter?.Name,
            TextQuery = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(),
            LibraryId = SelectedLibrary?.Library.Id
        };

        string baseName;
        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            baseName = $"Search: {SearchText.Trim()}";
        }
        else if (SelectedTagFilter is not null)
        {
            baseName = $"Tag: {SelectedTagFilter.Name}";
        }
        else if (FavoritesOnly && MinRatingChoice.HasValue)
        {
            baseName = $"Favorites ({MinRatingChoice.Value}★+)";
        }
        else if (FavoritesOnly)
        {
            baseName = "Favorites";
        }
        else if (MinRatingChoice.HasValue)
        {
            baseName = $"Rated {MinRatingChoice.Value}★+";
        }
        else
        {
            baseName = "Smart Album";
        }

        try
        {
            var album = await Albums.CreateSmartAlbumAsync(baseName, criteria);
            StatusMessage = $"Saved smart album '{album.Name}'. View it in Albums.";
        }
        catch (DuplicateEntityException)
        {
            try
            {
                var uniqueName = $"{baseName} ({DateTime.Now:MMM d, HH:mm:ss})";
                var album = await Albums.CreateSmartAlbumAsync(uniqueName, criteria);
                StatusMessage = $"Saved smart album '{album.Name}'. View it in Albums.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save smart album '{Name}'.", baseName);
                StatusMessage = "Could not save smart album — see logs.";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save smart album '{Name}'.", baseName);
            StatusMessage = "Could not save smart album — see logs.";
        }
    }
}
