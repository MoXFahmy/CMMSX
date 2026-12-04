using FourC.Cmms.Api.Features.Dashboards;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Tests;

/// <summary>KpiService.TrendAsync refuses a count of KPIs or a span of months its callers (the endpoint, a dashboard widget, a scheduled report) should never send; no database needed.</summary>
public class KpiTrendGuardTests
{
    private static KpiService Service() => new(
        new CmmsDbContext(new DbContextOptionsBuilder<CmmsDbContext>().UseSqlServer("Server=none;Database=none").Options, new FixedTenantContext(null)),
        new MemoryCache(new MemoryCacheOptions()), new FixedTenantContext(null));

    private static readonly DateOnly Today = new(2026, 12, 4);

    [Fact]
    public async Task Keys_outside_one_to_ten_are_refused()
    {
        var s = Service();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => s.TrendAsync([], 6, null, Today, default));
        var eleven = Enumerable.Range(0, 11).Select(i => $"k{i}").ToList();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => s.TrendAsync(eleven, 6, null, Today, default));
    }

    [Fact]
    public async Task Months_outside_three_to_twentyfour_are_refused()
    {
        var s = Service();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => s.TrendAsync(["wo-raised"], 2, null, Today, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => s.TrendAsync(["wo-raised"], 25, null, Today, default));
    }
}
