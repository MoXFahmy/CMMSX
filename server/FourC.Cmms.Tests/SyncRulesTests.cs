using FourC.Cmms.Core.Identity;

namespace FourC.Cmms.Tests;

/// <summary>0.42.0: what the server notes of a phone's sync, no database.</summary>
public class SyncRulesTests
{
    [Theory]
    [InlineData("0.42.0", "0.42.0")]
    [InlineData("0.42", null)]
    [InlineData("1.2.3.4", null)]
    [InlineData("1000.0.0", null)]
    [InlineData(" 0.42.0", null)]
    [InlineData("0.42.0\n", null)]
    [InlineData(null, null)]
    public void View_version(string? header, string? expected) => Assert.Equal(expected, SyncRules.ViewVersion(header));

    [Theory]
    [InlineData("12", 12)]
    [InlineData("0", 0)]
    [InlineData("9999", 9999)]
    [InlineData("-1", null)]
    [InlineData("10000", null)]
    [InlineData("abc", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Pending(string? header, int? expected) => Assert.Equal((short?)expected, SyncRules.Pending(header));

    [Fact]
    public void App_version_from_the_user_agent()
    {
        Assert.Equal("0.42.0", SyncRules.AppVersion("Mozilla/5.0 (Linux; Android 14) 4CCMMS-Android/0.42.0"));
        Assert.Equal("0.42.0", SyncRules.AppVersion("4CCMMS-Android/0.42.0 Mozilla/5.0"));
        Assert.Null(SyncRules.AppVersion("Mozilla/5.0 (Windows NT 10.0) Chrome/120.0.0.0 Safari/537.36"));
        Assert.Null(SyncRules.AppVersion("4CCMMS-Android/x"));
        Assert.Null(SyncRules.AppVersion(null));
    }

    [Fact]
    public void Writes_every_5_minutes_or_on_change()
    {
        var at = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        var stored = new SyncState(at, "0.42.0", "0.42.0", 3);

        Assert.False(SyncRules.ShouldWrite(stored, SyncRules.Merge(stored, "0.42.0", "0.42.0", 3), at.AddMinutes(4).AddSeconds(59)));
        Assert.True(SyncRules.ShouldWrite(stored, SyncRules.Merge(stored, "0.42.0", "0.42.0", 3), at.AddMinutes(5)));
        Assert.True(SyncRules.ShouldWrite(stored, SyncRules.Merge(stored, "0.42.0", "0.42.0", 5), at.AddMinutes(1)));
        Assert.True(SyncRules.ShouldWrite(stored, SyncRules.Merge(stored, "0.43.0", null, null), at.AddMinutes(1)));
        Assert.False(SyncRules.ShouldWrite(stored, SyncRules.Merge(stored, null, SyncRules.ViewVersion("bad"), SyncRules.Pending("bad")), at.AddMinutes(1)));
        Assert.True(SyncRules.ShouldWrite(new SyncState(null, null, null, null), new SyncState(null, null, null, null), at));
    }

    [Fact]
    public void Merge_keeps_the_stored_value_for_a_missing_one()
    {
        var stored = new SyncState(null, "0.41.0", "0.41.0", 7);
        Assert.Equal(new SyncState(null, "0.42.0", "0.41.0", 7), SyncRules.Merge(stored, "0.42.0", null, null));
        Assert.Equal(new SyncState(null, "0.41.0", "0.41.0", 0), SyncRules.Merge(stored, null, null, 0));
    }
}
