namespace PictureOrganizer.Core.Places;

/// <summary>Geographic latitude and longitude in decimal degrees.</summary>
public readonly record struct GeoCoordinates(double Latitude, double Longitude)
{
    public bool IsValid => Latitude is >= -90.0 and <= 90.0 && Longitude is >= -180.0 and <= 180.0;
}

/// <summary>Resolved geographical place information (resolved 100% offline).</summary>
public sealed record GeoPlace(
    string CountryCode,
    string CountryName,
    string? AdminRegion,
    string CityName)
{
    public string FormattedLocation => string.IsNullOrWhiteSpace(AdminRegion)
        ? $"{CityName}, {CountryName}"
        : $"{CityName}, {AdminRegion}, {CountryName}";
}

/// <summary>Summary of photos captured in a specific country or city.</summary>
public sealed record PlaceSummary(
    string CountryName,
    string? CityName,
    int PhotoCount,
    string? CoverThumbnailRelativePath);

/// <summary>Hierarchical grouping of a country and its child cities.</summary>
public sealed record PlaceHierarchy(
    string CountryName,
    IReadOnlyList<PlaceSummary> Cities,
    int TotalPhotos,
    string? CoverThumbnailRelativePath);
