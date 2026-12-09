using FourC.Cmms.Migration;

namespace FourC.Cmms.Tests;

/// <summary>The removal guard of a 4CSQL mirror sync (D7, D8, D9): when a sync may remove records. Pure: no database.</summary>
public class MirrorGuardTests
{
    [Theory]
    [InlineData(100, 90, 10, false, false, MirrorHold.None)]
    [InlineData(100, 70, 30, false, false, MirrorHold.TooMany)]
    [InlineData(15, 0, 15, false, false, MirrorHold.Empty)]
    [InlineData(15, 0, 15, false, true, MirrorHold.None)]
    [InlineData(100, 0, 100, true, true, MirrorHold.Skipped)]
    [InlineData(1000, 900, 100, false, false, MirrorHold.None)]
    [InlineData(1000, 899, 101, false, false, MirrorHold.TooMany)]
    [InlineData(150, 130, 20, false, false, MirrorHold.None)]
    [InlineData(0, 0, 0, true, false, MirrorHold.None)]
    public void Decide_holds_removals_like_the_guard_says(int cmxCount, int sourceCount, int removals, bool sourceSkipped, bool applyRemovals, MirrorHold expected) =>
        Assert.Equal(expected, MirrorGuard.Decide(cmxCount, sourceCount, removals, sourceSkipped, applyRemovals));
}
