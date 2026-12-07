using FourC.Cmms.Core.Assets;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.43.0 Task 7: the sample data picks its records in a fixed order, so the help screenshots repeat from run to run.
/// The random picks (<c>new Random(seed)</c>) index into lists read from the database; without an <c>OrderBy</c> a different row order moves every pick.
/// </summary>
public class SampleDeterminismTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private sealed record Shown(string Assets, string Employees, string WorkOrders, string FirstJobAsset, string Permits, string Points);

    private async Task<Shown> SeedAndReadAsync()
    {
        var o = await OrgAsync(fx, emailOn: false);
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));
        return await DbAsync(fx, async db =>
        {
            var assets = await db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == o.Tenant).OrderBy(a => a.AssetNumber).Select(a => new { a.Id, a.AssetNumber, a.Name, a.Status }).ToListAsync();
            var employees = await db.Employees.IgnoreQueryFilters().Where(e => e.TenantId == o.Tenant).OrderBy(e => e.Code).Select(e => new { e.Code, e.FullName }).ToListAsync();
            var names = await db.WorkOrderAssignees.IgnoreQueryFilters().Where(x => db.WorkOrders.IgnoreQueryFilters().Any(w => w.Id == x.WorkOrderId && w.TenantId == o.Tenant)).Select(x => new { x.WorkOrderId, x.Employee!.FullName }).ToListAsync();
            var byWo = names.GroupBy(x => x.WorkOrderId).ToDictionary(g => g.Key, g => string.Join(", ", g.Select(x => x.FullName).Order(StringComparer.Ordinal)));
            var wos = await db.WorkOrders.IgnoreQueryFilters().Where(w => w.TenantId == o.Tenant).OrderBy(w => w.Number)
                .Select(w => new { w.Id, w.Number, w.Title, w.AssetId, w.Status, w.DueDate }).ToListAsync();
            var numberOf = assets.ToDictionary(a => a.Id, a => a.AssetNumber);
            string AssetNo(Guid? id) => id is { } g && numberOf.TryGetValue(g, out var n) ? n : "-";

            Assert.NotEmpty(assets);
            Assert.NotEmpty(wos);
            // The first sample job is the first one the seeding raised.
            var first = AssetNo(wos[0].AssetId);
            var sites = await db.Sites.IgnoreQueryFilters().Where(x => x.TenantId == o.Tenant).ToDictionaryAsync(x => x.Id, x => x.Code);
            var permits = await db.Permits.IgnoreQueryFilters().Where(p => p.TenantId == o.Tenant).OrderBy(p => p.Number).ToListAsync();
            var points = await db.IsolationPoints.IgnoreQueryFilters().Where(p => p.TenantId == o.Tenant).OrderBy(p => p.Code).ToListAsync();
            var woById = await db.WorkOrders.IgnoreQueryFilters().Where(w => w.TenantId == o.Tenant).Select(w => new { w.Id, w.Number, w.SiteId, w.AssetId }).ToDictionaryAsync(w => w.Id);
            Assert.NotEmpty(permits);
            // Each sample permit sits on its pump's site: the site of the isolation points' asset.
            var pumpSite = (await db.Assets.IgnoreQueryFilters().SingleAsync(x => x.Id == points[0].AssetId)).SiteId;
            Assert.All(permits, p => Assert.Equal(pumpSite, woById[p.WorkOrderId].SiteId));
            Assert.All(permits, p => Assert.Equal(pumpSite, p.SiteId));
            return new Shown(
                string.Join("\n", assets.Select(a => $"{a.AssetNumber}|{a.Name}")),
                string.Join("\n", employees.Select(e => $"{e.Code}|{e.FullName}")),
                string.Join("\n", wos.Select(w => $"{w.Number}|{w.Title}|{AssetNo(w.AssetId)}|{w.Status}|{w.DueDate}|{byWo.GetValueOrDefault(w.Id, "")}")),
                first,
                string.Join("\n", permits.Select(p => $"{p.Number}|{p.Status}|{woById[p.WorkOrderId].Number}|{AssetNo(woById[p.WorkOrderId].AssetId)}|{sites[p.SiteId]}")),
                string.Join("\n", points.Select(p => $"{p.Code}|{AssetNo(p.AssetId)}|{sites[p.SiteId]}")));
        });
    }

    [SkippableFact]
    public async Task Two_seedings_show_the_same_records()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var a = await SeedAndReadAsync();
        var b = await SeedAndReadAsync();
        Assert.Equal(a.Assets, b.Assets);
        Assert.Equal(a.Employees, b.Employees);
        Assert.Equal(a.WorkOrders, b.WorkOrders);
        Assert.Equal(a.FirstJobAsset, b.FirstJobAsset);
        Assert.Equal(a.Permits, b.Permits);
        Assert.Equal(a.Points, b.Points);
        Assert.Equal(3, a.Permits.Split('\n').Length);
    }
}
