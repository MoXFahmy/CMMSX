using FourC.Cmms.Core.Maps;

namespace FourC.Cmms.Tests;

/// <summary>0.42.0: the check-in rules, no database.</summary>
public class CheckInRulesTests
{
    [Fact]
    public void Near_allows_for_the_phones_own_uncertainty()
    {
        Assert.True(CheckInRules.Near(100, 10, 100));
        Assert.False(CheckInRules.Near(100, 10, 89));
        Assert.True(CheckInRules.Near(100, 10, 90));
    }

    [Fact]
    public void A_repeat_is_within_five_minutes_either_side()
    {
        var at = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        Assert.True(CheckInRules.Repeat(at, at.AddMinutes(4).AddSeconds(59)));
        Assert.False(CheckInRules.Repeat(at, at.AddMinutes(5)));
        Assert.True(CheckInRules.Repeat(at, at.AddMinutes(-4).AddSeconds(-59)));
        Assert.False(CheckInRules.Repeat(at, at.AddMinutes(-5)));
    }

    [Fact]
    public void The_radius_bounds_are_50_to_2000() => Assert.Equal((50, 2000), (CheckInRules.RadiusMin, CheckInRules.RadiusMax));
}
