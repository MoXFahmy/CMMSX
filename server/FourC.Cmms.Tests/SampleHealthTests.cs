using FourC.Cmms.Core.Assets;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.37.0 Task 10: the sample organization carries what asset health needs, so a demo shows scores, levels from the matrix and links.</summary>
public class SampleHealthTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    [SkippableFact]
    public async Task Sample_data_gives_health_something_to_show()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null)); // loading runs one calculation itself: no Recalculate now here

        await DbAsync(fx, async db =>
        {
            var categories = await db.AssetCategories.IgnoreQueryFilters().Where(c => c.TenantId == o.Tenant).ToListAsync();
            Assert.NotEmpty(categories);
            Assert.All(categories, c => Assert.True(c.ExpectedLifeYears > 0, $"{c.Code} has no expected life"));

            var assets = await db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == o.Tenant && !a.IsDeleted).ToListAsync();
            var assessed = assets.Where(Consequence.IsAssessed).ToList();
            Assert.True(assessed.Count >= 10, $"only {assessed.Count} assessed assets");
            Assert.All(assessed, a => Assert.Equal(CriticalityMatrix.LevelOf(CriticalityMatrix.Default, Consequence.Of(a), a.FailureLikelihood!.Value), a.Criticality));

            var links = await db.AssetLinks.IgnoreQueryFilters().Where(l => l.TenantId == o.Tenant).ToListAsync();
            Assert.Contains(links, l => l.Kind == AssetLinkKind.Feeds);
            Assert.Contains(links, l => l.Kind == AssetLinkKind.BacksUp);

            var scoredAssets = assets.Count(a => a.Status != AssetStatus.Disposed && (a.PartId == null || a.ParentAssetId != null));
            var scored = await db.AssetHealth.IgnoreQueryFilters().CountAsync(h => h.TenantId == o.Tenant && h.Health != null);
            Assert.True(scored >= scoredAssets * 0.8, $"{scored} of {scoredAssets} assets scored");
            Assert.True(await db.AssetHealthDays.IgnoreQueryFilters().AnyAsync(d => d.TenantId == o.Tenant), "no stored day for the trend");
            return 0;
        });
    }
}
