using PictureOrganizer.Core.Places;
using Xunit;

namespace PictureOrganizer.Core.Tests.Places;

public sealed class GeoPlaceTests
{
    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(40.7128, -74.006, true)]
    [InlineData(-90, 180, true)]
    [InlineData(91, 0, false)]
    [InlineData(-91, 0, false)]
    [InlineData(0, 181, false)]
    [InlineData(0, -181, false)]
    public void GeoCoordinates_validates_range_correctly(double lat, double lon, bool expectedValid)
    {
        var coords = new GeoCoordinates(lat, lon);
        Assert.Equal(expectedValid, coords.IsValid);
    }

    [Fact]
    public void GeoPlace_formats_location_with_and_without_admin_region()
    {
        var withRegion = new GeoPlace("US", "United States", "California", "San Francisco");
        Assert.Equal("San Francisco, California, United States", withRegion.FormattedLocation);

        var withoutRegion = new GeoPlace("FR", "France", null, "Paris");
        Assert.Equal("Paris, France", withoutRegion.FormattedLocation);
    }
}
