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
    private sealed record Shown(string Assets, string Employees, string WorkOrders, string FirstJobAsset, bool FirstJobAssetIsCandidate);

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
            // The first sample job is the first one the seeding raised; its asset is one the seeding could pick: a not-disposed asset of the organization
            // (the "candidate assets" of SampleOperations are exactly these, sorted by AssetNumber then Id before any pick).
            var candidates = assets.Where(a => a.Status != AssetStatus.Disposed).Select(a => a.AssetNumber).ToHashSet();
            var first = AssetNo(wos[0].AssetId);
            return new Shown(
                string.Join("\n", assets.Select(a => $"{a.AssetNumber}|{a.Name}")),
                string.Join("\n", employees.Select(e => $"{e.Code}|{e.FullName}")),
                string.Join("\n", wos.Select(w => $"{w.Number}|{w.Title}|{AssetNo(w.AssetId)}|{w.Status}|{w.DueDate}|{byWo.GetValueOrDefault(w.Id, "")}")),
                first, candidates.Contains(first));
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
        Assert.True(a.FirstJobAssetIsCandidate && b.FirstJobAssetIsCandidate);
    }
}
