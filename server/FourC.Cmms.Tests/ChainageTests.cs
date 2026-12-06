using FourC.Cmms.Core.Maps;

namespace FourC.Cmms.Tests;

/// <summary>0.42.0: chainage and line rules, no database.</summary>
public class ChainageTests
{
    private static readonly double[][] L3 = [[30.0, 31.0], [30.0, 31.01], [30.01, 31.01]];

    [Theory]
    [InlineData(0, 30.0, 31.0)]
    [InlineData(1, 30.0, 31.0053868)]
    [InlineData(2, 30.0006699, 31.01)]
    [InlineData(4, 30.01, 31.01)]
    public void Placement_along_a_three_point_line(int km, double lat, double lng)
    {
        var p = Chainage.Place(L3, 0m, 4m, km);
        Assert.NotNull(p);
        Assert.Equal(lat, p!.Value.Lat, 1e-6);
        Assert.Equal(lng, p.Value.Lng, 1e-6);
    }

    [Fact]
    public void A_segment_sits_at_its_middle_chainage()
    {
        var p = Chainage.WorkPlace(L3, 0m, 4m, 1m, 3m);
        Assert.Equal(30.0006699, p!.Value.Lat, 1e-6);
        Assert.Equal(31.01, p.Value.Lng, 1e-6);
        Assert.Equal(Chainage.Place(L3, 0m, 4m, 1m), Chainage.WorkPlace(L3, 0m, 4m, 1m, null));
    }

    [Fact]
    public void Placement_clamps_and_needs_a_line()
    {
        Assert.Equal((30.01, 31.01), Chainage.Place(L3, 0m, 4m, 9m));
        Assert.Equal((30.0, 31.0), Chainage.Place(L3, 0m, 4m, -3m));
        Assert.Null(Chainage.Place([[30.0, 31.0]], 0m, 4m, 1m));
        Assert.Null(Chainage.Place(L3, 4m, 4m, 4m));
    }

    [Fact]
    public void The_cards_case() => Assert.Equal(0.58, Chainage.Fraction(0m, 12.5m, 7.25m), 1e-12);

    [Theory]
    [InlineData(7.25, null, true, null)]
    [InlineData(13.0, null, true, "Chainage must be between 0.000 and 12.500 km.")]
    [InlineData(3.4, 3.1, true, "The end must be after the start.")]
    [InlineData(3.1, 3.1, true, "The end must be after the start.")]
    [InlineData(null, 3.4, true, "Enter From when you enter To.")]
    [InlineData(3.1, 3.4, true, null)]
    [InlineData(1.0, null, false, "Chainage is only for linear assets.")]
    public void Work_rules(double? from, double? to, bool linear, string? message)
    {
        var problems = Chainage.WorkProblems((decimal?)from, (decimal?)to, linear ? 0m : null, linear ? 12.5m : null);
        if (message is null) Assert.Empty(problems);
        else Assert.Equal(message, Assert.Single(problems).Message);
    }

    [Fact]
    public void Work_rules_without_chainage_say_nothing() => Assert.Empty(Chainage.WorkProblems(null, null, null, null));

    [Fact]
    public void Work_rules_name_the_field_that_is_wrong()
    {
        Assert.Equal("chainageFromKm", Assert.Single(Chainage.WorkProblems(13m, null, 0m, 12.5m)).Field);
        Assert.Equal("chainageToKm", Assert.Single(Chainage.WorkProblems(3m, 13m, 0m, 12.5m)).Field);
        Assert.Equal("chainageToKm", Assert.Single(Chainage.WorkProblems(3.4m, 3.1m, 0m, 12.5m)).Field);
    }

    [Theory]
    [InlineData(5.0, null, "Enter both the start and the end, or neither.")]
    [InlineData(5.0, 5.0, "The end must be after the start.")]
    [InlineData(-1.0, 2.0, "Chainage must be between 0.000 and 99999.999 km.")]
    [InlineData(0.0, 100000.0, "Chainage must be between 0.000 and 99999.999 km.")]
    [InlineData(0.0, 12.5, null)]
    [InlineData(null, null, null)]
    public void Asset_rules(double? start, double? end, string? message)
    {
        var problems = Chainage.AssetProblems((decimal?)start, (decimal?)end);
        if (message is null) Assert.Empty(problems);
        else Assert.Equal(message, Assert.Single(problems).Message);
    }

    [Fact]
    public void Lines()
    {
        Assert.Equal("A line needs 2 to 1,000 points.", Chainage.LineProblem([[30.0, 31.0]]));
        Assert.Equal("A line needs 2 to 1,000 points.", Chainage.LineProblem(Enumerable.Range(0, 1001).Select(i => new[] { 30.0, 31.0 + i / 100000.0 }).ToList()));
        Assert.Null(Chainage.LineProblem(Enumerable.Range(0, 1000).Select(i => new[] { 30.0, 31.0 + i / 100000.0 }).ToList()));
        Assert.Equal("Each line point needs a valid latitude and longitude.", Chainage.LineProblem([[0, 0], [30, 31]]));
        Assert.Equal("Each line point needs a valid latitude and longitude.", Chainage.LineProblem(Chainage.ParseLine("[[30,31,5],[30,31.01]]")));
        Assert.Null(Chainage.LineProblem(null));
        Assert.Null(Chainage.LineProblem(Chainage.ParseLine("[[30,31],[30,31.01]]")));

        Assert.Equal("[[30.123457,31.000000],[30.000000,-1.500000]]", Chainage.FormatLine([[30.1234567, 31.0], [30.0, -1.5]]));
        Assert.Equal("30.000000,31.000000; 30.000000,31.010000", Chainage.ImportText(Chainage.ParseImportLine("30.0,31.0; 30.0,31.01")!));
        Assert.Null(Chainage.ParseImportLine("30,31;x"));
        Assert.Null(Chainage.ParseImportLine("30;31"));
        Assert.Null(Chainage.ParseImportLine(" "));
        Assert.Equal(2, Chainage.ParseImportLine("30,31; 30,31.01;")!.Count);
        Assert.Null(Chainage.ParseLine("not json"));
        Assert.Null(Chainage.ParseLine(null));
        Assert.Null(Chainage.ParseLine("  "));
        Assert.Null(Chainage.ParseLine("""{"a":1}"""));
        Assert.Null(Chainage.ParseLine("""[["a","b"]]"""));
    }

    [Fact]
    public void A_stored_line_round_trips()
    {
        var back = Chainage.ParseLine(Chainage.FormatLine(L3))!;
        Assert.Equal(3, back.Count);
        Assert.Equal(L3[2], back[2]);
    }

    [Theory]
    [InlineData(7.25, null, "7.250")]
    [InlineData(3.1, 3.4, "3.100–3.400")]
    [InlineData(null, null, null)]
    public void List_text(double? from, double? to, string? expected) => Assert.Equal(expected, Chainage.ListText((decimal?)from, (decimal?)to));

    [Fact]
    public void Km_and_Round3_are_invariant()
    {
        Assert.Equal("12.500", Chainage.Km(12.5m));
        Assert.Equal(1.235m, Chainage.Round3(1.2345m));
        Assert.Null(Chainage.Round3(null));
    }
}
