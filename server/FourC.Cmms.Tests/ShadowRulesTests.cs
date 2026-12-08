using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Imports;

namespace FourC.Cmms.Tests;

/// <summary>The pure rules of the 4CSQL shadow sync (D15, D16, D17): nightly timing, failure e-mails and room. No database.</summary>
public class ShadowRulesTests
{
    /// <summary>A moment in Cairo on December 2026 (UTC+2).</summary>
    private static DateTimeOffset Cairo(int day, int hour, int minute) => new(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(2));

    [Fact]
    public void Nightly_due_once_per_window()
    {
        var w = ImportWindow.Default; // 22:00 to 06:00 Cairo
        Assert.True(ShadowRules.NightlyDue(Cairo(7, 22, 5), Cairo(6, 22, 1), w));  // 22:05, last night's sync at 22:01
        Assert.False(ShadowRules.NightlyDue(Cairo(7, 23, 0), Cairo(7, 22, 5), w)); // this window already synced at 22:05
        Assert.False(ShadowRules.NightlyDue(Cairo(7, 21, 59), Cairo(6, 22, 1), w)); // before the window opens
        Assert.False(ShadowRules.NightlyDue(Cairo(8, 6, 0), Cairo(6, 22, 1), w));   // the window has closed
        Assert.True(ShadowRules.NightlyDue(Cairo(8, 1, 0), Cairo(7, 21, 0), w));  // 01:00, last sync before this window
    }

    [Fact]
    public void Nightly_due_honours_the_configured_window()
    {
        var late = ImportWindow.Default with { Start = new TimeOnly(23, 0) }; // 23:00 to 06:00 Cairo
        Assert.False(ShadowRules.NightlyDue(Cairo(7, 22, 30), Cairo(6, 22, 1), late)); // 22:30: before the configured start
        Assert.True(ShadowRules.NightlyDue(Cairo(7, 23, 5), Cairo(6, 22, 1), late));   // 23:05: due, last sync was the night before
        Assert.False(ShadowRules.NightlyDue(Cairo(8, 1, 0), Cairo(7, 23, 5), late));   // 01:00: this configured window already synced
        // The same instant under the default window is due, so the configured hours are what decides.
        Assert.True(ShadowRules.NightlyDue(Cairo(7, 22, 30), Cairo(6, 22, 1), ImportWindow.Default));
    }

    [Theory]
    [InlineData("FF", true)]
    [InlineData("FFD", true)]
    [InlineData("FFF", false)]
    [InlineData("FDF", false)]
    [InlineData("F", false)]
    [InlineData("FSF", false)]
    [InlineData("", false)]
    public void Failure_mail_once_per_streak(string newestFirst, bool expected) =>
        Assert.Equal(expected, ShadowRules.ShouldMailFailure(newestFirst.Select(c => c switch
        {
            'F' => LegacyJobStatus.Failed,
            'D' => LegacyJobStatus.Done,
            'S' => LegacyJobStatus.Stopped,
            _ => throw new ArgumentOutOfRangeException(nameof(newestFirst), c, null),
        }).ToList()));

    [Theory]
    [InlineData(8900, 9216, 100, true)]
    [InlineData(9200, 9216, 100, false)]
    [InlineData(9100, 9216, 2000, false)]
    public void Sync_room(long usedMb, long limitMb, long lastCheckMb, bool expected) =>
        Assert.Equal(expected, ShadowRules.SyncRoomOk(usedMb, limitMb, lastCheckMb));

    [Fact]
    public void A_check_is_large_above_the_configured_size()
    {
        var w = ImportWindow.Default; // 200 MB
        Assert.False(ShadowRules.Large(null, w));
        Assert.False(ShadowRules.Large(200, w));
        Assert.True(ShadowRules.Large(201, w));
        var raised = w with { LargeMb = 500 };
        Assert.False(ShadowRules.Large(201, raised));
        Assert.False(ShadowRules.Large(500, raised));
        Assert.True(ShadowRules.Large(501, raised));
    }
}
