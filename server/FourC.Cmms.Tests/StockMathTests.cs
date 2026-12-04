using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Tenancy;

namespace FourC.Cmms.Tests;

/// <summary>0.38.0: the stock-level arithmetic, with no database.</summary>
public class StockMathTests
{
    private static readonly StockSettings S = new();

    private static LeadTime Lt(decimal days, decimal spread = 0) => new(days, spread, LeadTimeSource.Default, 0);

    [Fact]
    public void Z_table()
    {
        Assert.Equal(1.6449m, StockMath.Z(95m));
        Assert.Equal(2.3263m, StockMath.Z(99m));
        Assert.Equal(new[] { 90m, 95m, 97.5m, 98m, 99m, 99.5m }, StockMath.ServiceLevelChoices);
        Assert.Throws<ArgumentOutOfRangeException>(() => StockMath.Z(96m));
        foreach (var choice in StockMath.ServiceLevelChoices) Assert.True(StockMath.Z(choice) > 0);
    }

    [Fact]
    public void Phi_pins()
    {
        Assert.Equal(0.5000, StockMath.Phi(0));
        Assert.Equal(0.9500, StockMath.Phi(1.6449));
        Assert.Equal(0.9900, StockMath.Phi(2.3263));
        Assert.Equal(0.1587, StockMath.Phi(-1));
    }

    [Fact]
    public void Rates_example()
    {
        var months = new[] { 10m, 12m, 8m, 10m, 10m, 10m, 10m, 10m, 10m, 10m, 10m, 10m }.Select(u => (30, u)).ToList();
        var d = StockMath.Rates(months);
        Assert.Equal(120m, d.Total);
        Assert.Equal(12, d.CountedMonths);
        Assert.Equal(360, d.CountedDays);
        Assert.Equal(12, d.MonthsWithUse);
        Assert.Equal(1m / 3m, d.Daily, 10);
        Assert.Equal(0.1480m, Math.Round(d.DailySpread, 4));
    }

    [Fact]
    public void Rates_edge_cases()
    {
        var none = StockMath.Rates(new List<(int, decimal)>());
        Assert.Equal(0, none.CountedMonths);
        Assert.Equal(0m, none.Daily);
        Assert.Equal(0m, none.DailySpread);
        Assert.Equal(0, none.MonthsWithUse);

        var neg = StockMath.Rates(new List<(int, decimal)> { (30, 5m), (30, -8m), (30, 0m) });
        Assert.Equal(-3m, neg.Total);
        Assert.Equal(0m, neg.Daily);
        Assert.Equal(1, neg.MonthsWithUse);
    }

    [Fact]
    public void Lead_actual_needs_three_samples()
    {
        var actual = StockMath.Lead(new[] { 10, 20, 30 }, 14, 7, 30);
        Assert.Equal(20m, actual.Days);
        Assert.Equal(8.165m, Math.Round(actual.Spread, 3));
        Assert.Equal(LeadTimeSource.Actual, actual.Source);
        Assert.Equal(3, actual.Samples);

        var cat = StockMath.Lead(new[] { 10, 20 }, 14, 7, 30);
        Assert.Equal(LeadTimeSource.Catalogue, cat.Source);
        Assert.Equal(14m, cat.Days);
        Assert.Equal(0m, cat.Spread);

        var part = StockMath.Lead(new List<int>(), null, 7, 30);
        Assert.Equal(LeadTimeSource.Part, part.Source);
        Assert.Equal(7m, part.Days);

        var dflt = StockMath.Lead(new List<int>(), null, null, 30);
        Assert.Equal(LeadTimeSource.Default, dflt.Source);
        Assert.Equal(30m, dflt.Days);
    }

    [Fact]
    public void Regular_example()
    {
        var l = StockMath.Regular(daily: 1m, dailySpread: 0.5m, lt: Lt(10), z: 1.6449m, unitCost: 10m, s: S, packSize: null, minPacks: null);
        Assert.Equal(new Levels(3m, 13m, 103m, 90m), l);
    }

    [Fact]
    public void Regular_rounds_order_to_the_pack()
    {
        var two = StockMath.Regular(daily: 1m, dailySpread: 0.5m, lt: Lt(10), z: 1.6449m, unitCost: 10m, s: S, packSize: 25m, minPacks: 2);
        Assert.Equal(100m, two.ReorderQuantity);
        Assert.Equal(113m, two.Max);
        var five = StockMath.Regular(daily: 1m, dailySpread: 0.5m, lt: Lt(10), z: 1.6449m, unitCost: 10m, s: S, packSize: 25m, minPacks: 5);
        Assert.Equal(125m, five.ReorderQuantity);
    }

    [Fact]
    public void Eoq_when_ordering_cost_is_set()
    {
        var s = new StockSettings { OrderingCost = 50m };
        var l = StockMath.Regular(daily: 1m, dailySpread: 0.5m, lt: Lt(10), z: 1.6449m, unitCost: 10m, s: s, packSize: null, minPacks: null);
        Assert.Equal(136m, l.ReorderQuantity);
    }

    [Fact]
    public void Insurance_levels()
    {
        Assert.Equal(new Levels(1, 0, 1, 1), StockMath.Insurance(1));
        Assert.Equal(new Levels(3, 2, 3, 1), StockMath.Insurance(3));
        Assert.Equal(new Levels(0, 0, 0, 0), StockMath.Stop);
    }

    [Fact]
    public void Insurance_floor()
    {
        Assert.Equal(new Levels(1, 0, 2, 2), StockMath.WithInsuranceFloor(new Levels(0, 0, 2, 2), 1));
        Assert.Equal(new Levels(3, 2, 4, 2), StockMath.WithInsuranceFloor(new Levels(0, 1, 3, 2), 3));
    }

    private static KindInput K(bool covered = false, bool everMoved = true, bool everUsed = true, int counted = 12, int withUse = 12,
        decimal daily = 1m, decimal onHand = 5m, int days = 10) =>
        new(covered, everMoved, everUsed, counted, withUse, daily, onHand, days, S);

    [Fact]
    public void Kinds()
    {
        Assert.Equal(StockKind.CriticalInsurance, StockMath.KindOf(K(covered: true, everMoved: false, everUsed: false, counted: 0, withUse: 0, daily: 0)));
        Assert.Equal(StockKind.CriticalInsurance, StockMath.KindOf(K(covered: true, daily: 0)));
        Assert.Equal(StockKind.CriticalInsurance, StockMath.KindOf(K(covered: true, counted: 2, withUse: 2)));
        Assert.Equal(StockKind.Regular, StockMath.KindOf(K(covered: true)));
        Assert.Equal(StockKind.New, StockMath.KindOf(K(everMoved: false, everUsed: false, counted: 0, withUse: 0, daily: 0, days: 0)));
        Assert.Equal(StockKind.New, StockMath.KindOf(K(everUsed: false, counted: 3, withUse: 0, daily: 0, days: 100)));
        Assert.Equal(StockKind.SlowMoving, StockMath.KindOf(K(everUsed: false, counted: 6, withUse: 0, daily: 0, days: 200)));
        Assert.Equal(StockKind.Obsolete, StockMath.KindOf(K(everUsed: false, counted: 12, withUse: 0, daily: 0, days: 800)));
        Assert.Equal(StockKind.NoUse, StockMath.KindOf(K(everUsed: false, counted: 6, withUse: 0, daily: 0, onHand: 0, days: 200)));
        Assert.Equal(StockKind.NotEnoughHistory, StockMath.KindOf(K(counted: 2, withUse: 2)));
        Assert.Equal(StockKind.Sporadic, StockMath.KindOf(K(withUse: 2)));
        Assert.Equal(StockKind.Regular, StockMath.KindOf(K(withUse: 3)));
        // No row matches: not covered, no use in the window, last use 10 days ago.
        Assert.Equal(StockKind.New, StockMath.KindOf(K(daily: 0, withUse: 0, days: 10)));
    }

    [Fact]
    public void Outlook_example()
    {
        var o = StockMath.Outlook(levels: new Levels(0, 5, 0, 10), daily: 1m, lt: Lt(10), dailySpread: 0.5m, onHand: 4m, unitCost: 10m);
        Assert.Equal(50m, o.AverageValue);
        Assert.Equal(36.5m, o.StockoutsPerYear);

        var notOrdered = StockMath.Outlook(levels: StockMath.Stop, daily: 1m, lt: Lt(10), dailySpread: 0.5m, onHand: 4m, unitCost: 10m);
        Assert.Equal(40m, notOrdered.AverageValue);
        Assert.Equal(12m, notOrdered.StockoutsPerYear);

        var noUse = StockMath.Outlook(levels: StockMath.Stop, daily: 0m, lt: Lt(10), dailySpread: 0m, onHand: 4m, unitCost: 10m);
        Assert.Null(noUse.StockoutsPerYear);
    }
}
