using PictureOrganizer.Core.Gallery;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Read-only gallery projections over the catalog: Present, displayable images ordered
/// by capture date (newest first), undated last, media id descending as tiebreak.
/// </summary>
public interface IGalleryQuery
{
    /// <summary>
    /// One page of gallery entries for a library. Pages are stable while the catalog
    /// does not change; rescans may shift offsets.
    /// </summary>
    Task<GalleryPageResult> QueryPageAsync(
        long libraryId,
        GalleryPageRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Full detail projection (including preview path + GPS) for one item, or null.</summary>
    Task<GalleryEntry?> FindDetailAsync(long mediaItemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of an album's members as gallery entries, newest membership first.
    /// Same filters and tiebreaks as the library gallery otherwise.
    /// </summary>
    Task<GalleryPageResult> QueryAlbumPageAsync(
        long albumId,
        GalleryPageRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of a person's photos as gallery entries, newest capture date first.
    /// Same filters and tiebreaks as the library gallery otherwise.
    /// </summary>
    Task<GalleryPageResult> QueryPersonPageAsync(
        long personId,
        GalleryPageRequest request,
        CancellationToken cancellationToken = default);
}
