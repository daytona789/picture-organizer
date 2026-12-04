using PictureOrganizer.Core.Gallery;

namespace PictureOrganizer.Core.Abstractions;

/// <summary>
/// Structured search over the catalog (ADR 0012): free-text terms over file and folder
/// names combined with favorite/rating/tag filters. Results use the gallery projection
/// so tiles and details panels are shared with browsing.
/// </summary>
public interface ISearchQuery
{
    /// <summary>
    /// One page of matching entries for a library, ordered deterministically like the
    /// gallery (dated newest-first, undated last, id descending). Free text is matched
    /// as whitespace-separated terms that must all appear; hostile punctuation is
    /// sanitized away rather than interpreted as query syntax.
    /// </summary>
    Task<GalleryPageResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// One search request. All filters combine with AND; null/false filters are omitted.
/// An empty <see cref="Query"/> with no active filters returns the whole library.
/// When <see cref="SemanticText"/> is set (ADR 0017) the query matches by meaning
/// against indexed image embeddings instead of file/folder names; structured filters
/// still apply.
/// </summary>
public sealed record SearchRequest(
    long LibraryId,
    string Query,
    bool FavoritesOnly,
    int? MinRating,
    long? TagId,
    int Offset,
    int Limit,
    string? SemanticText = null);
