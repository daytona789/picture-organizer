namespace PictureOrganizer.Core.Places;

/// <summary>
/// Provides 100% offline reverse-geocoding from latitude and longitude coordinates
/// to human-readable city, region, and country names without any network requests.
/// </summary>
public interface IOfflineReverseGeocoder
{
    /// <summary>
    /// Finds the nearest known geographic place for the provided decimal coordinates.
    /// Returns null if coordinates are invalid or out of range.
    /// </summary>
    GeoPlace? FindNearestPlace(double latitude, double longitude);
}
