using FourC.Cmms.Core.Inventory;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: ABC classing rules, no database.</summary>
public class AbcRuleTests
{
    private static readonly Guid[] Ids = Enumerable.Range(1, 8).Select(n => new Guid(n, 0, 0, new byte[8])).ToArray();

    private static AbcLevel Level(int n, decimal value, AbcClass? pinned = null) => new(Ids[n - 1], value, pinned);

    private static List<AbcClass> Classes(IReadOnlyDictionary<Guid, AbcClass> result, params int[] levels) => levels.Select(n => result[Ids[n - 1]]).ToList();

    [Fact]
    public void Top_value_is_A_even_when_it_alone_passes_the_A_share()
    {
        var r = Abc.Classify([Level(1, 900), Level(2, 60), Level(3, 40)], 80, 15);

        Assert.Equal([AbcClass.A, AbcClass.B, AbcClass.C], Classes(r, 1, 2, 3));
    }

    [Fact]
    public void Cumulative_shares_split_80_15_5()
    {
        // 50, 30 | 10, 5 | 3, 2 of a total of 100: the value above each is 0, 50, 80, 90, 95, 98.
        var r = Abc.Classify([Level(1, 50), Level(2, 30), Level(3, 10), Level(4, 5), Level(5, 3), Level(6, 2)], 80, 15);

        Assert.Equal([AbcClass.A, AbcClass.A, AbcClass.B, AbcClass.B, AbcClass.C, AbcClass.C], Classes(r, 1, 2, 3, 4, 5, 6));
    }

    [Fact]
    public void Equal_values_share_one_class()
    {
        // Four equal lines: the first would be A and the rest B or C one by one, but they are one group, so all are A.
        var r = Abc.Classify([Level(1, 25), Level(2, 25), Level(3, 25), Level(4, 25)], 80, 15);

        Assert.Equal([AbcClass.A, AbcClass.A, AbcClass.A, AbcClass.A], Classes(r, 1, 2, 3, 4));
        // Equal values after a bigger one stay together too.
        var s = Abc.Classify([Level(1, 80), Level(2, 10), Level(3, 10)], 80, 15);
        Assert.Equal([AbcClass.A, AbcClass.B, AbcClass.B], Classes(s, 1, 2, 3));
    }

    [Fact]
    public void Zero_usage_or_cost_is_C()
    {
        var r = Abc.Classify([Level(1, 10), Level(2, 0), Level(3, -4)], 80, 15);
        Assert.Equal([AbcClass.A, AbcClass.C, AbcClass.C], Classes(r, 1, 2, 3));

        var none = Abc.Classify([Level(1, 0), Level(2, 0)], 80, 15);
        Assert.Equal([AbcClass.C, AbcClass.C], Classes(none, 1, 2));
        Assert.Empty(Abc.Classify([], 80, 15));
    }

    [Fact]
    public void Pinned_levels_keep_their_class()
    {
        var r = Abc.Classify([Level(1, 100, AbcClass.C), Level(2, 0, AbcClass.A), Level(3, 20)], 80, 15);

        Assert.Equal([AbcClass.C, AbcClass.A], Classes(r, 1, 2));
        // The pinned line still takes its place in the ranking: the next one is B (the 100 above it is 83% of 120, past the A share), not A.
        Assert.Equal(AbcClass.B, r[Ids[2]]);
    }

    [Fact]
    public void Window_is_12_months_to_yesterday()
    {
        var (from, to) = Abc.Window(new DateOnly(2026, 12, 3));

        Assert.Equal(new DateOnly(2025, 12, 3), from);
        Assert.Equal(new DateOnly(2026, 12, 2), to);
        Assert.Equal(new DateOnly(2023, 2, 28), Abc.Window(new DateOnly(2024, 2, 29)).From);
    }
}
