using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PictureOrganizer.App.Services;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Gallery;

namespace PictureOrganizer.App.ViewModels;

/// <summary>A row inside the virtualized timeline: either a month header or a chunk of tiles.</summary>
public abstract record TimelineRow
{
    /// <summary>Chronological section header, e.g. "March 2024" or "Undated".</summary>
    public sealed record Header(string Title) : TimelineRow;

    /// <summary>One horizontally-laid-out chunk of tiles under a header.</summary>
    public sealed record Tiles(IReadOnlyList<GalleryTileViewModel> Items) : TimelineRow;
}

/// <summary>
/// Chronological browse: pages of gallery entries grouped into capture-month sections.
/// Implemented as one flat virtualized list of header/tile rows so WPF's stock
/// VirtualizingStackPanel keeps memory bounded even for huge months (ADR 0011).
/// </summary>
public sealed partial class TimelineViewModel : ViewModelBase
{
    private readonly IGalleryQuery _galleryQuery;

    private readonly ILibraryRepository _libraries;

    private readonly IMediaMetadataRepository? _mediaMetadataRepository;

    private readonly string _thumbnailCacheRoot;

    private readonly ILogger<TimelineViewModel> _logger;

    private readonly Action<Action> _marshal;

    private int _loadedCount;

    private bool _loadingPage;

    public const int PageSize = 200;

    public const double TileSizePixels = 180;

    public TimelineViewModel(
        IGalleryQuery galleryQuery,
        ILibraryRepository libraries,
        IApplicationPaths applicationPaths,
        ILogger<TimelineViewModel> logger,
        IMediaMetadataRepository? mediaMetadataRepository = null,
        Action<Action>? uiMarshal = null) : base("Timeline")
    {
        _galleryQuery = galleryQuery ?? throw new ArgumentNullException(nameof(galleryQuery));
        _libraries = libraries ?? throw new ArgumentNullException(nameof(libraries));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _mediaMetadataRepository = mediaMetadataRepository;
        _thumbnailCacheRoot = applicationPaths.ThumbnailCacheDirectory;
        _marshal = uiMarshal ?? (action => action());

        LoadNextPageCommand = new AsyncRelayCommand(() => LoadNextPageAsync());
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        FixDatesFromFilenamesCommand = new AsyncRelayCommand(FixDatesFromFilenamesAsync);
        CloseDetailsCommand = new RelayCommand(CloseDetails);
        SelectTileCommand = new RelayCommand<GalleryTileViewModel>(tile => SelectedTile = tile);
    }

    public ObservableCollection<LibraryEntryViewModel> Libraries { get; } = [];

    public ObservableCollection<TimelineRow> Rows { get; } = [];

    public IAsyncRelayCommand LoadNextPageCommand { get; }

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand FixDatesFromFilenamesCommand { get; }

    public IRelayCommand CloseDetailsCommand { get; }

    public IRelayCommand<GalleryTileViewModel> SelectTileCommand { get; }

    [ObservableProperty]
    private bool _isFixingDates;

    [ObservableProperty]
    private LibraryEntryViewModel? _selectedLibrary;

    [ObservableProperty]
    private int _columns = 6;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private string _statusMessage = "Choose a scanned library to browse it chronologically.";

    [ObservableProperty]
    private GalleryTileViewModel? _selectedTile;

    [ObservableProperty]
    private GalleryDetailsViewModel? _details;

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

        if (newValue is null)
        {
            Details = null;
            return;
        }

        _ = LoadDetailsAsync(newValue.MediaItemId);
    }

    /// <summary>Loads the library list; selecting a library triggers the first page load.</summary>
    public async Task LoadLibrariesAsync()
    {
        try
        {
            var all = await _libraries.GetAllAsync();
            ReplaceItems(Libraries, all.Select(library => new LibraryEntryViewModel(library, 0)));

            if (Libraries.Count == 0)
            {
                StatusMessage = "Add and scan a library on the Library page to fill the timeline.";
                return;
            }

            if (SelectedLibrary is null || !Libraries.Any(l => l.Library.Id == SelectedLibrary.Library.Id))
            {
                SelectedLibrary = Libraries[0];
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load libraries for the timeline.");
            StatusMessage = "Could not read libraries — see logs.";
        }
    }

    partial void OnSelectedLibraryChanged(LibraryEntryViewModel? value)
    {
        if (value is not null)
        {
            _ = ReloadFromOffsetZeroAsync();
        }
    }

    partial void OnColumnsChanged(int value) => RebuildRows();

    public void OnScrolledNearBottom()
    {
        if (!_loadingPage && _loadedCount < TotalCount)
        {
            _ = LoadNextPageAsync();
        }
    }

    /// <summary>Deterministic month grouping used by RebuildRows; exposed for tests.</summary>
    public static IEnumerable<TimelineRow> GroupIntoRows(
        IReadOnlyList<GalleryTileViewModel> tiles,
        int columns)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);

        var index = 0;
        while (index < tiles.Count)
        {
            // Entries arrive newest-first, so each capture-month forms one contiguous run.
            var title = SectionTitleFor(tiles[index]);
            yield return new TimelineRow.Header(title);

            var runEnd = index + 1;
            while (runEnd < tiles.Count && SectionTitleFor(tiles[runEnd]) == title)
            {
                runEnd++;
            }

            // Chunks must never span a section boundary.
            for (var chunkStart = index; chunkStart < runEnd; chunkStart += columns)
            {
                var chunkCount = Math.Min(columns, runEnd - chunkStart);
                var chunk = new List<GalleryTileViewModel>(chunkCount);
                for (var i = 0; i < chunkCount; i++)
                {
                    chunk.Add(tiles[chunkStart + i]);
                }

                yield return new TimelineRow.Tiles(chunk);
            }

            index = runEnd;
        }
    }

    /// <summary>"March 2024" style captions; undated entries land in an explicit final bucket.</summary>
    public static string SectionTitleFor(GalleryTileViewModel tile) =>
        tile.Entry.DateTakenUtc?.ToString("MMMM yyyy") ?? "Undated";

    private async Task LoadDetailsAsync(long mediaItemId)
    {
        try
        {
            var entry = await _galleryQuery.FindDetailAsync(mediaItemId);
            if (entry is null || SelectedTile?.MediaItemId != mediaItemId)
            {
                return;
            }

            Details = new GalleryDetailsViewModel(entry, [], _thumbnailCacheRoot);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load details for media item {Id}.", mediaItemId);
        }
    }

    private void CloseDetails()
    {
        SelectedTile = null;
        Details = null;
    }

    private async Task ReloadFromOffsetZeroAsync()
    {
        _loadedCount = 0;
        _marshal(() =>
        {
            Rows.Clear();
            SelectedTile = null;
            Details = null;
        });

        await LoadNextPageCoreAsync();
    }

    private async Task RefreshAsync()
    {
        if (SelectedLibrary is not null)
        {
            await ReloadFromOffsetZeroAsync();
        }
    }

    public async Task FixDatesFromFilenamesAsync()
    {
        if (_mediaMetadataRepository is null || SelectedLibrary is null || IsFixingDates)
        {
            return;
        }

        IsFixingDates = true;
        StatusMessage = "Analyzing filenames and recovering capture dates...";
        try
        {
            var libraryId = SelectedLibrary.Library.Id;
            var updated = await _mediaMetadataRepository.RecoverDatesFromFilenamesAsync(libraryId);
            if (updated > 0)
            {
                await ReloadFromOffsetZeroAsync();
                StatusMessage = $"Successfully recovered {updated} photo date{(updated == 1 ? "" : "s")} from filenames!";
            }
            else
            {
                StatusMessage = "All photo capture dates are already up to date.";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to recover photo dates from filenames.");
            StatusMessage = "Failed to recover dates from filenames — see logs.";
        }
        finally
        {
            IsFixingDates = false;
        }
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

        _loadingPage = true;
        try
        {
            var result = await _galleryQuery.QueryPageAsync(
                SelectedLibrary.Library.Id,
                new GalleryPageRequest(_loadedCount, PageSize));

            var cacheRoot = _thumbnailCacheRoot;
            _loadedCount += result.Entries.Count;
            TotalCount = result.TotalCount;

            var columns = Columns;
            _marshal(() =>
            {
                // Merge fresh entries into loaded tiles, then regroup all rows.
                var existing = Rows.OfType<TimelineRow.Tiles>()
                    .SelectMany(row => row.Items)
                    .ToList();
                var knownIds = existing.Select(tile => tile.MediaItemId).ToHashSet();
                var all = existing.Concat(result.Entries
                        .Where(entry => !knownIds.Contains(entry.MediaItemId))
                        .Select(entry => new GalleryTileViewModel(entry, cacheRoot)))
                    .ToList();

                Rows.Clear();
                foreach (var row in GroupIntoRows(all, columns))
                {
                    Rows.Add(row);
                }
            });
            StatusMessage = $"{TotalCount:N0} pictures · showing {_loadedCount:N0} (grouped by capture month)";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load timeline page at offset {Offset}.", _loadedCount);
            StatusMessage = "Could not load pictures — see logs.";
        }
        finally
        {
            _loadingPage = false;
        }
    }

    private void RebuildRows()
    {
        var existing = Rows.OfType<TimelineRow.Tiles>()
            .SelectMany(row => row.Items)
            .ToList();
        var columns = Columns;
        Rows.Clear();
        foreach (var row in GroupIntoRows(existing, columns))
        {
            Rows.Add(row);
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
