using FourC.Cmms.Core.Assets;

namespace FourC.Cmms.Tests;

/// <summary>Equipment ratings (single, pair or range) and unit conversion (0.32.0; no database).</summary>
public class RatingTests
{
    private static Rating Parse(string text)
    {
        Assert.True(Rating.TryParse(text, out var r), text);
        return r;
    }

    [Theory]
    [InlineData("15", "15")] [InlineData(" 14.90 ", "14.9")] [InlineData("400/690", "400/690")] [InlineData("220/380/440", "220/380/440")]
    [InlineData("380-415", "380..415")] [InlineData("380–415", "380..415")] [InlineData("380..415", "380..415")] [InlineData("380 to 415", "380..415")]
    [InlineData("415-380", "380..415")] [InlineData("-20", "-20")] [InlineData("−20..40", "-20..40")] [InlineData("-20-40", "-20..40")]
    public void Parses_and_stores(string text, string stored)
    {
        Assert.True(Rating.TryParse(text, out var r));
        Assert.Equal(stored, r.ToStored());
    }

    [Fact]
    public void Parses_shapes()
    {
        Assert.Equal(RatingShape.Single, Parse("15").Shape);
        Assert.Equal(RatingShape.List, Parse("400/690").Shape);
        Assert.Equal(RatingShape.Range, Parse("380-415").Shape);
        Assert.Equal(RatingShape.Single, Parse("50-50").Shape);   // equal ends make a single value
        Assert.Equal([400m, 690m], Parse("400/690").Values);
        Assert.Equal([380m, 415m], Parse("415-380").Values);
    }

    [Theory] [InlineData("")] [InlineData("abc")] [InlineData("1/2/3/4")] [InlineData("14,9")] [InlineData("15 kW")]
    public void Rejects(string text) => Assert.False(Rating.TryParse(text, out _));

    [Fact]
    public void Rejects_null()
    {
        Assert.False(Rating.TryParse(null, out _));
        Assert.False(Rating.TryParse("   ", out _));
    }

    [Fact]
    public void Displays_with_unit()
    {
        Assert.Equal("400/690 V", Parse("400/690").ToDisplay("V"));
        Assert.Equal("380–415 V", Parse("380-415").ToDisplay("V"));
        Assert.Equal("14.9 kW", Parse("14.90").ToDisplay("kW"));
        Assert.Equal("14.9", Parse("14.9").ToDisplay(null));
        Assert.Equal("400/690", Parse("400/690").ToDisplay(null));
        Assert.Equal("380–415", Parse("380..415").ToDisplay(null));
        Assert.Equal("14.9", Parse("14.9").ToDisplay(" "));
    }

    [Fact]
    public void Sort_key_is_first_value_or_low_end()
    {
        Assert.Equal(400m, Parse("400/690").SortKey);
        Assert.Equal(380m, Parse("415-380").SortKey);
        Assert.Equal(15m, Parse("15").SortKey);
    }

    [Fact]
    public void Matches_any_value_or_overlap()
    {
        Assert.True(Parse("400/690").Matches(380, 415));       // 400 is inside
        Assert.True(Parse("400/690").Matches(600, 700));       // 690 is inside
        Assert.False(Parse("400/690").Matches(450, 650));      // between the two values
        Assert.True(Parse("380..415").Matches(400, 500));      // overlap
        Assert.True(Parse("380..415").Matches(415, 500));      // touching end
        Assert.False(Parse("380..415").Matches(416, 500));
        Assert.True(Parse("380..415").Matches(390, 400));      // filter inside the range
        Assert.False(Parse("15").Matches(16, 20));
        Assert.True(Parse("15").Matches(10, 15));
        Assert.True(Parse("15").Matches(null, null));          // open ends
        Assert.True(Parse("15").Matches(10, null));
        Assert.False(Parse("15").Matches(16, null));
        Assert.True(Parse("15").Matches(null, 15));
        Assert.False(Parse("15").Matches(null, 14));
        Assert.True(Parse("380..415").Matches(null, 380));
        Assert.False(Parse("380..415").Matches(null, 379));
        Assert.True(Parse("380..415").Matches(415, null));
        Assert.False(Parse("380..415").Matches(416, null));
    }

    [Fact]
    public void Outside_checks_every_value()
    {
        Assert.True(Parse("400/690").OutsideOf(null, 600));    // 690 is above
        Assert.False(Parse("400/690").OutsideOf(null, 700));
        Assert.True(Parse("400/690").OutsideOf(500, null));    // 400 is below
        Assert.True(Parse("380..415").OutsideOf(390, null));   // low end is below
        Assert.False(Parse("380..415").OutsideOf(380, 415));
        Assert.True(Parse("380..415").OutsideOf(null, 400));   // high end is above
        Assert.False(Parse("15").OutsideOf(null, null));
        Assert.False(Parse("15").OutsideOf(15, 15));
        Assert.True(Parse("15").OutsideOf(16, null));
    }

    [Fact]
    public void Map_converts_every_value()
    {
        var pair = Parse("400/690").Map(v => v / 1000m);
        Assert.Equal(RatingShape.List, pair.Shape);
        Assert.Equal("0.4/0.69", pair.ToStored());
        var range = Parse("380..415").Map(v => v + 1);
        Assert.Equal("381..416", range.ToStored());
        var reversed = Parse("10..20").Map(v => -v);          // a falling conversion keeps low..high
        Assert.Equal("-20..-10", reversed.ToStored());
    }

    [Theory]
    [InlineData(20, "hp", "kW", 14.9)] [InlineData(2.2, "kW", "kW", 2.2)] [InlineData(1, "MPa", "bar", 10)] [InlineData(100, "psi", "bar", 6.89)]
    [InlineData(60, "L/s", "m³/h", 216)] [InlineData(212, "°F", "°C", 100)] [InlineData(0.4, "kV", "V", 400)] [InlineData(5, "m³/min", "m³/h", 300)]
    public void Converts(double v, string from, string to, double expected)
    {
        Assert.True(Units.TryConvert((decimal)v, from, to, out var r));
        Assert.Equal((decimal)expected, r);
    }

    [Fact]
    public void Converts_through_aliases_and_back_to_temperature()
    {
        Assert.True(Units.TryConvert(100, "°C", "°F", out var f));
        Assert.Equal(212m, f);
        Assert.True(Units.TryConvert(10, "HP", "kw", out var kw));
        Assert.Equal(7.46m, kw);
    }

    [Fact]
    public void Will_not_convert_across_quantities()
    {
        Assert.False(Units.TryConvert(1, "kW", "V", out _));
        Assert.False(Units.TryConvert(1, "kW", "furlong", out _));
        Assert.False(Units.TryConvert(1, "%", "m/s", out _));   // identity-only units convert to themselves only
    }

    [Theory] [InlineData("KW", "kW")] [InlineData("r/min", "rpm")] [InlineData("1/min", "rpm")] [InlineData("min-1", "rpm")] [InlineData("m3/hr", "m³/h")]
    [InlineData("m^3/hr", "m³/h")] [InlineData("N.m", "N·m")] [InlineData("ltr", "L")] [InlineData("HP", "hp")] [InlineData("furlong", null)]
    public void Normalizes(string alias, string? symbol) => Assert.Equal(symbol, Units.Normalize(alias));

    [Fact]
    public void Normalizes_edge_cases()
    {
        Assert.Null(Units.Normalize(null));
        Assert.Null(Units.Normalize("  "));
        Assert.Equal("MW", Units.Normalize("mw"));
        Assert.Equal("MPa", Units.Normalize("mpa"));
        Assert.Equal("kW", Units.Normalize(" kW "));
    }

    [Theory] [InlineData(14.914, 14.9)] [InlineData(6.89476, 6.89)] [InlineData(1234, 1230)] [InlineData(0.012345, 0.0123)] [InlineData(-14.914, -14.9)] [InlineData(0, 0)]
    public void Rounds_to_three_significant_figures(double v, double expected) => Assert.Equal((decimal)expected, Units.Round3((decimal)v));
}
