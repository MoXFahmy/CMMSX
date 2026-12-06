using FourC.Cmms.Core.Maps;

namespace FourC.Cmms.Tests;

/// <summary>0.42.0: the pure position rules, no database. The distances are the shared values the web and the phone tests use too.</summary>
public class GeoTests
{
    [Theory]
    [InlineData(30.0444, 31.2357, 31.2001, 29.9187, 179_984.6, 0.1)]
    [InlineData(30.0, 31.0, 30.0, 31.01, 962.98, 0.01)]
    [InlineData(30.0, 31.01, 30.01, 31.01, 1_111.95, 0.01)]
    [InlineData(30.0, 31.0, 30.0009, 31.0, 100.08, 0.01)]
    public void Distance_matches_the_shared_cases(double lat1, double lng1, double lat2, double lng2, double metres, double tolerance) =>
        Assert.Equal(metres, Geo.DistanceM(lat1, lng1, lat2, lng2), tolerance);

    [Theory]
    [InlineData(0.0, 0.0, false)]
    [InlineData(null, 31.0, false)]
    [InlineData(91.0, 31.0, false)]
    [InlineData(30.0, 181.0, false)]
    [InlineData(double.NaN, 31.0, false)]
    [InlineData(30.0444, 31.2357, true)]
    [InlineData(-90.0, 180.0, true)]
    public void Is_position(double? lat, double? lng, bool expected)
    {
        Assert.Equal(expected, Geo.IsPosition(lat, lng));
        Assert.Equal(expected, Geo.Point(lat, lng) is not null);
    }

    [Fact]
    public void Changed_is_an_exact_comparison()
    {
        Assert.False(Geo.Changed(30.5, 31.5, 30.5, 31.5));
        Assert.False(Geo.Changed(null, null, null, null));
        Assert.True(Geo.Changed(30.5, 31.5, 30.5000001, 31.5));
        Assert.True(Geo.Changed(null, null, 30.5, 31.5));
        Assert.True(Geo.Changed(30.5, 31.5, null, null));
    }

    [Fact]
    public void Problems()
    {
        Assert.Equal([("latitude", "Enter both latitude and longitude, or neither.")], Geo.Problems(30, null));
        Assert.Equal([("latitude", "0, 0 is in the sea. Leave the position empty if you don't know it.")], Geo.Problems(0, 0));
        Assert.Equal([("latitude", "Latitude must be between -90 and 90.")], Geo.Problems(91, 31));
        Assert.Equal([("longitude", "Longitude must be between -180 and 180.")], Geo.Problems(30, -181));
        Assert.Empty(Geo.Problems(91, 31, ranges: false));
        Assert.Empty(Geo.Problems(null, null));
        Assert.Empty(Geo.Problems(30.0444, 31.2357));
    }

    [Fact]
    public void Gps_accuracy()
    {
        Assert.Null(Geo.GpsProblem(100));
        Assert.Equal("Your phone's position is only good to 101 m. Try outside, or pick on the map.", Geo.GpsProblem(101));
    }

    [Fact]
    public void Round5()
    {
        Assert.Equal(30.04444, Geo.Round5(30.0444449));
        Assert.Equal(31.12346, Geo.Round5(31.123456));
    }

    [Fact]
    public void Box_is_a_square_of_degrees()
    {
        var b = Geo.Box(30, 31, 0.01);
        Assert.Equal((29.99, 30.01, 30.99, 31.01), b);
    }
}
