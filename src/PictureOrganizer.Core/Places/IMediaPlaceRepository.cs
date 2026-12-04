namespace PictureOrganizer.Core.Places;

/// <summary>Represents the resolved geographical location for a cataloged media item.</summary>
public sealed record MediaPlace(
    long MediaItemId,
    string CountryCode,
    string CountryName,
    string? AdminRegion,
    string CityName,
    double Latitude,
    double Longitude)
{
    public string FormattedLocation => string.IsNullOrWhiteSpace(AdminRegion)
        ? $"{CityName}, {CountryName}"
        : $"{CityName}, {AdminRegion}, {CountryName}";
}

/// <summary>Persistence for resolved media places.</summary>
public interface IMediaPlaceRepository
{
    Task UpsertAsync(MediaPlace place, CancellationToken cancellationToken = default);
    Task<MediaPlace?> FindByMediaItemIdAsync(long mediaItemId, CancellationToken cancellationToken = default);
    Task<int> SyncUnindexedPlacesAsync(CancellationToken cancellationToken = default);
}
