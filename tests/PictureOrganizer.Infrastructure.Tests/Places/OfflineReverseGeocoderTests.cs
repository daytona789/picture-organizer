using PictureOrganizer.Infrastructure.Places;
using Xunit;

namespace PictureOrganizer.Infrastructure.Tests.Places;

public sealed class OfflineReverseGeocoderTests
{
    private readonly OfflineReverseGeocoder _geocoder = new();

    [Theory]
    [InlineData(48.8584, 2.2945, "France", "Paris")] // Eiffel Tower
    [InlineData(35.6586, 139.7454, "Japan", "Tokyo")] // Tokyo Tower
    [InlineData(40.7484, -73.9857, "United States", "New York")] // Empire State Building
    [InlineData(51.5007, -0.1246, "United Kingdom", "London")] // Big Ben
    [InlineData(-33.8568, 151.2153, "Australia", "Sydney")] // Sydney Opera House
    [InlineData(52.5163, 13.3777, "Germany", "Berlin")] // Brandenburg Gate
    [InlineData(41.8902, 12.4922, "Italy", "Rome")] // Colosseum
    public void Geocoder_resolves_famous_world_landmarks_accurately(
        double lat,
        double lon,
        string expectedCountry,
        string expectedCity)
    {
        var place = _geocoder.FindNearestPlace(lat, lon);

        Assert.NotNull(place);
        Assert.Equal(expectedCountry, place.CountryName);
        Assert.Equal(expectedCity, place.CityName);
    }

    [Theory]
    [InlineData(double.NaN, 0.0)]
    [InlineData(0.0, double.NaN)]
    [InlineData(95.0, 10.0)]
    [InlineData(-100.0, 10.0)]
    [InlineData(10.0, 190.0)]
    [InlineData(10.0, -190.0)]
    public void Geocoder_returns_null_for_invalid_coordinates(double lat, double lon)
    {
        var place = _geocoder.FindNearestPlace(lat, lon);
        Assert.Null(place);
    }
}
