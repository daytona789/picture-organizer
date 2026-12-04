using PictureOrganizer.Core.Gallery;

namespace PictureOrganizer.Core.Places;

/// <summary>
/// Aggregates and queries geotagged media items by country, city, and location hierarchy.
/// </summary>
public interface IPlacesQuery
{
    /// <summary>Returns the complete hierarchy of countries and cities with counts and covers.</summary>
    Task<IReadOnlyList<PlaceHierarchy>> GetPlacesHierarchyAsync(long libraryId, CancellationToken cancellationToken = default);

    /// <summary>Returns country-level summaries with photo counts and cover thumbnails.</summary>
    Task<IReadOnlyList<PlaceSummary>> GetCountriesAsync(long libraryId, CancellationToken cancellationToken = default);

    /// <summary>Returns city-level summaries within a specific country.</summary>
    Task<IReadOnlyList<PlaceSummary>> GetCitiesAsync(long libraryId, string countryName, CancellationToken cancellationToken = default);

    /// <summary>Queries a paged gallery of photos taken in a specific country and optional city.</summary>
    Task<GalleryPageResult> QueryPlacePhotosAsync(
        long libraryId,
        string? countryName,
        string? cityName,
        int limit,
        int offset,
        CancellationToken cancellationToken = default);

    /// <summary>Returns the total count of media items in the library with valid GPS coordinates.</summary>
    Task<int> GetGeotaggedCountAsync(long libraryId, CancellationToken cancellationToken = default);
}
