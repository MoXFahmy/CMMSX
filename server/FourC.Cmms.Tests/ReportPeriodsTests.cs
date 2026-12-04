using FourC.Cmms.Api.Features.Dashboards;
using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Tests;

/// <summary>0.36.0: relative report periods, resolved on the organization's date. The rules match web/src/pages/reports/presets.ts.</summary>
public class ReportPeriodsTests
{
    private static readonly DateOnly Today = new(2026, 3, 15);

    [Theory]
    [InlineData("last7", "2026-03-09", "2026-03-15")]
    [InlineData("last30", "2026-02-14", "2026-03-15")]
    [InlineData("thisMonth", "2026-03-01", "2026-03-15")]
    [InlineData("lastMonth", "2026-02-01", "2026-02-28")]
    [InlineData("last90", "2025-12-16", "2026-03-15")]
    [InlineData("ytd", "2026-01-01", "2026-03-15")]
    [InlineData("last12", "2025-03-16", "2026-03-15")]
    [InlineData("lastYear", "2025-01-01", "2025-12-31")]
    public void A_preset_gives_its_dates(string preset, string from, string to) =>
        Assert.Equal((DateOnly.Parse(from), DateOnly.Parse(to)), ReportPeriods.Resolve(preset, null, null, Today));

    [Fact]
    public void Every_listed_key_resolves_and_the_list_has_no_extras()
    {
        Assert.Equal(8, ReportPeriods.Keys.Length);
        foreach (var key in ReportPeriods.Keys) ReportPeriods.Resolve(key, null, null, Today);
    }

    [Fact]
    public void A_preset_wins_over_fixed_dates() =>
        Assert.Equal((new DateOnly(2026, 3, 1), Today), ReportPeriods.Resolve("thisMonth", new DateOnly(2020, 1, 1), new DateOnly(2020, 2, 1), Today));

    [Fact]
    public void Fixed_dates_pass_through() =>
        Assert.Equal((new DateOnly(2026, 1, 5), new DateOnly(2026, 2, 6)), ReportPeriods.Resolve(null, new DateOnly(2026, 1, 5), new DateOnly(2026, 2, 6), Today));

    [Fact]
    public void An_open_end_is_today_and_an_open_start_is_a_year_back() =>
        Assert.Equal((new DateOnly(2025, 3, 16), Today), ReportPeriods.Resolve(null, null, null, Today));

    [Theory]
    [InlineData("last 7")]
    [InlineData("LAST7")]
    [InlineData("next")]
    public void An_unknown_preset_is_refused(string preset) =>
        Assert.Equal("Choose a period from the list.", Assert.Throws<DomainException>(() => ReportPeriods.Resolve(preset, null, null, Today)).Message);

    [Fact]
    public void Month_edges_hold()
    {
        // 31 March: last month is February, and the same day a year back clamps like the web's dayjs.
        Assert.Equal((new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28)), ReportPeriods.Resolve("lastMonth", null, null, new DateOnly(2026, 3, 31)));
        Assert.Equal((new DateOnly(2025, 3, 1), new DateOnly(2026, 2, 28)), ReportPeriods.Resolve("last12", null, null, new DateOnly(2026, 2, 28)));
        // January: last month is December of the year before.
        Assert.Equal((new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31)), ReportPeriods.Resolve("lastMonth", null, null, new DateOnly(2026, 1, 10)));
    }
}
