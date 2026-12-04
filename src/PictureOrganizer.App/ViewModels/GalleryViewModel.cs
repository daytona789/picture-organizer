using Microsoft.Extensions.Logging;
using PictureOrganizer.Core.Abstractions;
using PictureOrganizer.Core.Gallery;

namespace PictureOrganizer.App.ViewModels;

/// <summary>
/// Paged, virtualized gallery (ADR 0010): every Present image of one library, newest
/// capture date first. Paging, chunking, details, and organization editing live in
/// <see cref="PagedTileBrowserViewModelBase"/>; this class only supplies the page source.
/// </summary>
public sealed class GalleryViewModel : PagedTileBrowserViewModelBase
{
    private readonly IGalleryQuery _galleryQuery;

    public GalleryViewModel(
        IGalleryQuery galleryQuery,
        ILibraryRepository libraries,
        IMediaItemRepository mediaItems,
        ITagRepository tags,
        IAlbumRepository albums,
        IApplicationPaths applicationPaths,
        ILogger<GalleryViewModel> logger,
        Action<Action>? uiMarshal = null,
        ILocalVisionAssistant? visionAssistant = null,
        IVisionSuggestionRepository? visionSuggestions = null,
        IPersonRepository? personRepository = null,
        IFaceAnalyzer? faceAnalyzer = null,
        IOcrRepository? ocrRepository = null,
        IOcrExtractor? ocrExtractor = null,
        IThumbnailGenerator? thumbnailGenerator = null) : base(
            "Gallery",
            galleryQuery,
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
        _galleryQuery = galleryQuery ?? throw new ArgumentNullException(nameof(galleryQuery));
    }

    protected override string EmptyLibraryGuidance =>
        "Add and scan a library on the Library page to fill the gallery.";

    protected override string LoadedStatusSuffix => "(newest capture date first)";

    protected override Task<GalleryPageResult> FetchPageAsync(int offset, int limit) =>
        _galleryQuery.QueryPageAsync(
            SelectedLibrary!.Library.Id,
            new GalleryPageRequest(offset, limit));
}
