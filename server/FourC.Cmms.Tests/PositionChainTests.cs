using FourC.Cmms.Core.Maps;

namespace FourC.Cmms.Tests;

/// <summary>0.42.0 (C5): where an asset, a location or a job is on the map, no database.</summary>
public class PositionChainTests
{
    private static readonly Guid Site = Guid.NewGuid();

    private static ChainAsset A(string number, double? lat = null, double? lng = null, Guid? parent = null, Guid? location = null,
        decimal? start = null, decimal? end = null, string? line = null, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), number, lat, lng, parent, location, Site, start, end, line);

    private static ChainLocation L(string name, double? lat, double? lng, params Guid[] pathIds) =>
        new(pathIds[^1], name, lat, lng, "/" + string.Concat(pathIds.Select(i => i.ToString("N") + "/")), Site);

    private static PositionChain Chain(IEnumerable<ChainAsset> assets, IEnumerable<ChainLocation>? locations = null, ChainSite? site = null) =>
        new(assets.ToDictionary(a => a.Id), (locations ?? []).ToDictionary(l => l.Id),
            new Dictionary<Guid, ChainSite> { [Site] = site ?? new ChainSite(Site, "Cairo plant", 30.05, 31.25) });

    [Fact]
    public void Own_position_wins()
    {
        var a = A("P-1", 30.1, 31.1);
        var p = Chain([a]).Asset(a.Id)!;
        Assert.Equal((30.1, 31.1, MapPointSource.Asset, (string?)null), (p.Lat, p.Lng, p.Source, p.From));
    }

    [Fact]
    public void Parent_chain_up_to_ten_levels()
    {
        // a chain of 12 assets: [0] is the child, [i] is the parent of [i-1]; only [10] and [11] have a position
        var ids = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()).ToArray();
        ChainAsset Level(int i, double? lat) => A("N" + i, lat, lat is null ? null : 31.0, i < 11 ? ids[i + 1] : null, null, id: ids[i]);

        var ten = Chain(Enumerable.Range(0, 12).Select(i => Level(i, i == 10 ? 30.2 : null))).Asset(ids[0])!;
        Assert.Equal((MapPointSource.ParentAsset, "N10", 30.2), (ten.Source, ten.From, ten.Lat));

        var eleven = Chain(Enumerable.Range(0, 12).Select(i => Level(i, i == 11 ? 30.3 : null))).Asset(ids[0])!;
        Assert.Equal((MapPointSource.Site, "Cairo plant"), (eleven.Source, eleven.From));

        Assert.Equal(MapPointSource.Site, Chain(Enumerable.Range(0, 12).Select(i => Level(i, i == 1 ? 30.4 : null))).Asset(ids[0], useParents: false)!.Source);
    }

    [Fact]
    public void A_parent_cycle_stops()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var hall = Guid.NewGuid();
        var chain = Chain([A("A", parent: b, location: hall, id: a), A("B", parent: a, id: b)], [L("Hall", 30.07, 31.07, hall)]);
        var p = chain.Asset(a)!;
        Assert.Equal((MapPointSource.Location, "Hall"), (p.Source, p.From));
    }

    [Fact]
    public void Nearest_positioned_location_ancestor()
    {
        var l1 = Guid.NewGuid();
        var l2 = Guid.NewGuid();
        var l3 = Guid.NewGuid();
        var locations = new[] { L("Plant", 30.01, 31.01, l1), L("Hall 2", 30.02, 31.02, l1, l2), L("Bay", null, null, l1, l2, l3) };
        var a = A("P-1", location: l3);

        var p = Chain([a], locations).Asset(a.Id)!;
        Assert.Equal((MapPointSource.Location, "Hall 2", 30.02), (p.Source, p.From, p.Lat));
        Assert.Equal("Hall 2", Chain([a], locations).Location(l3, Site)!.From);
    }

    [Fact]
    public void Site_last()
    {
        var a = A("P-1", location: Guid.NewGuid());
        var p = Chain([a]).Asset(a.Id)!;
        Assert.Equal((MapPointSource.Site, "Cairo plant", 30.05), (p.Source, p.From, p.Lat));
        Assert.Null(Chain([a], site: new ChainSite(Site, "No spot", null, null)).Asset(a.Id));
    }

    [Fact]
    public void Bad_values_are_skipped()
    {
        var parent = A("PAR", 30.3, 31.3);
        var child = A("CH", 0, 0, parent.Id);
        var p = Chain([parent, child]).Asset(child.Id)!;
        Assert.Equal((MapPointSource.ParentAsset, "PAR"), (p.Source, p.From));

        var hall = Guid.NewGuid();
        var a = A("P-2", 95, 31, location: hall);
        var q = Chain([a], [L("Hall", 95, 31, hall)]).Asset(a.Id)!;
        Assert.Equal(MapPointSource.Site, q.Source);
    }

    [Fact]
    public void Linear_asset_uses_its_first_line_point()
    {
        var a = A("PIPE", start: 0m, end: 4m, line: "[[30.0,31.0],[30.0,31.01]]");
        var p = Chain([a]).Asset(a.Id)!;
        Assert.Equal((MapPointSource.Asset, 30.0, 31.0), (p.Source, p.Lat, p.Lng));

        var own = A("PIPE2", 30.5, 31.5, start: 0m, end: 4m, line: "[[30.0,31.0],[30.0,31.01]]");
        Assert.Equal(30.5, Chain([own]).Asset(own.Id)!.Lat);

        var notLinear = A("X", start: 0m, end: null, line: "[[30.0,31.0],[30.0,31.01]]");
        Assert.Equal(MapPointSource.Site, Chain([notLinear]).Asset(notLinear.Id)!.Source);
    }

    [Fact]
    public void An_asset_the_person_cannot_see_is_unknown() => Assert.Null(Chain([]).Asset(Guid.NewGuid()));

    [Fact]
    public void Work_point_order()
    {
        var hall = Guid.NewGuid();
        var locations = new[] { L("Hall", 30.07, 31.07, hall) };
        var wm = A("WM-01", start: 0m, end: 4m, line: "[[30.0,31.0],[30.0,31.01],[30.01,31.01]]");
        var component = A("WM-01-A", parent: wm.Id);
        var own = A("PUMP", 30.2, 31.2);
        var chain = Chain([wm, component, own], locations);

        var spot = chain.Work(30.9, 31.9, own.Id, null, null, null, hall, Site)!;
        Assert.Equal((MapPointSource.Spot, 30.9, 31.9), (spot.Source, spot.Lat, spot.Lng));

        var chainage = chain.Work(null, null, wm.Id, 2m, null, null, hall, Site)!;
        Assert.Equal(MapPointSource.Chainage, chainage.Source);
        Assert.Equal(30.0006699, chainage.Lat, 1e-6);
        Assert.Equal(31.01, chainage.Lng, 1e-6);

        var segment = chain.Work(null, null, wm.Id, 1m, 3m, null, hall, Site)!;
        Assert.Equal(30.0006699, segment.Lat, 1e-6);

        // a spot of 0, 0 is not a spot; chainage on an asset that is not linear is ignored
        var skipped = chain.Work(0, 0, own.Id, 1m, null, null, hall, Site)!;
        Assert.Equal((MapPointSource.Asset, 30.2), (skipped.Source, skipped.Lat));

        var viaParent = chain.Work(null, null, component.Id, null, null, null, hall, Site)!;
        Assert.Equal((MapPointSource.ParentAsset, "WM-01", 30.0), (viaParent.Source, viaParent.From, viaParent.Lat)); // WM-01's first line point

        var location = chain.Work(null, null, null, null, null, null, hall, Site)!;
        Assert.Equal((MapPointSource.Location, "Hall"), (location.Source, location.From));

        var site = chain.Work(null, null, null, null, null, null, null, Site)!;
        Assert.Equal(MapPointSource.Site, site.Source);

        Assert.Null(Chain([], site: new ChainSite(Site, "Nowhere", null, null)).Work(null, null, null, null, null, null, null, Site));

        var round = chain.Work(null, null, null, null, null, own.Id, hall, Site)!;
        Assert.Equal((MapPointSource.Asset, 30.2), (round.Source, round.Lat));
    }

    [Fact]
    public void A_component_of_a_positioned_asset_is_a_parent_point()
    {
        var parent = A("PUMP", 30.2, 31.2);
        var child = A("PUMP-A", parent: parent.Id);
        var p = Chain([parent, child]).Work(null, null, child.Id, null, null, null, null, Site)!;
        Assert.Equal((MapPointSource.ParentAsset, "PUMP"), (p.Source, p.From));
    }
    [Theory]
    [InlineData("[[30.0],[30.0,31.01],[30.01,31.01]]")]
    [InlineData("[[30.0,31.0,5],[30.0,31.01]]")]
    [InlineData("[[30.0,31.0],[95.0,31.01]]")]
    [InlineData("[[30.0,31.0],[0,0]]")]
    public void A_malformed_stored_line_is_left_out_not_a_failure(string stored)
    {
        // Final review M-a: a stored point that isn't a valid pair once failed the whole map answer (an index past the point's end).
        var wm = A("WM-01", start: 0m, end: 4m, line: stored);
        var chain = Chain([wm]);
        var job = chain.Work(null, null, wm.Id, 2m, null, null, null, Site)!;
        Assert.Equal((MapPointSource.Site, "Cairo plant"), (job.Source, job.From));
        Assert.Equal(MapPointSource.Site, chain.Asset(wm.Id)!.Source);
    }
}
