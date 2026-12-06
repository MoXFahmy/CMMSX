using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Maps;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.42.0 Task 17: the sample organization carries positions on its assets, a linear asset with a line, a leak on it and a coating defect,
/// and has maps switched on; a second load makes none of it again and leaves the switch where an administrator put it. The sample works only on the
/// sites the load created: a real site that happens to have a sample code, and a real asset WM-01, are never touched (final review F1). On a server with
/// a map background (<see cref="MapsFixture"/>): without one the switch stays off (<see cref="SampleMapsNoBackgroundTests"/>).
/// </summary>
public class SampleMapsTests(MapsFixture fx) : IClassFixture<MapsFixture>
{
    private static async Task<JsonElement> MapsSettingAsync(HttpClient c) =>
        JsonDocument.Parse(await c.GetStringAsync("/api/settings")).RootElement.GetProperty("settings").GetProperty("maps").Clone();

    [SkippableFact]
    public async Task Sample_data_on_a_new_organization_turns_maps_on()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        // Sign-up already switches maps on; start from off so the sample's own switch is what is seen.
        await TestSettings.SetSettingsAsync(o.Admin, s => s["maps"]!["on"] = false);
        Assert.False((await MapsSettingAsync(o.Admin)).GetProperty("on").GetBoolean());

        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));

        var maps = await MapsSettingAsync(o.Admin);
        Assert.True(maps.GetProperty("on").GetBoolean());
        Assert.False(maps.GetProperty("checkIn").GetBoolean());

        await DbAsync(fx, async db =>
        {
            // The linear asset: 0 to 12.5 km, a 6-point line, at the first sample site.
            var main = await db.Assets.IgnoreQueryFilters().SingleAsync(a => a.TenantId == o.Tenant && a.AssetNumber == "WM-01");
            Assert.Equal("Water main WM-01", main.Name);
            Assert.Equal((0m, 12.5m), (main.StartChainageKm, main.EndChainageKm));
            var line = JsonDocument.Parse(main.LinePoints!).RootElement.EnumerateArray().Select(p => (p[0].GetDouble(), p[1].GetDouble())).ToList();
            Assert.Equal([(30.0444, 31.2357), (30.0460, 31.2500), (30.0480, 31.2650), (30.0500, 31.2800), (30.0520, 31.2950), (30.0540, 31.3100)], line);
            var site = await db.Sites.IgnoreQueryFilters().SingleAsync(s => s.Id == main.SiteId);
            Assert.Equal("CAI", site.Code);

            // The leak on it, open and corrective, at 7.250 km.
            var leak = await db.WorkOrders.IgnoreQueryFilters().SingleAsync(w => w.TenantId == o.Tenant && w.Title == "Leak at 7.250 km");
            Assert.Equal((WorkOrderStatus.Open, WorkType.Corrective, main.Id, main.SiteId), (leak.Status, leak.Type, leak.AssetId, leak.SiteId));
            Assert.Equal((7.250m, (decimal?)null), (leak.ChainageFromKm, leak.ChainageToKm));

            // The coating damage, a request along 3.100 to 3.400 km.
            var coating = await db.WorkRequests.IgnoreQueryFilters().SingleAsync(r => r.TenantId == o.Tenant && r.Title == "Coating damage");
            Assert.Equal((main.Id, main.SiteId), (coating.AssetId, coating.SiteId));
            Assert.Equal((3.100m, 3.400m), (coating.ChainageFromKm, coating.ChainageToKm));

            // Positions on the sample's assets, each within 300 m of its site; the sample's top-level assets all have one.
            var sites = (await db.Sites.IgnoreQueryFilters().Where(s => s.TenantId == o.Tenant && s.Latitude != null).ToListAsync()).ToDictionary(s => s.Id);
            var placed = await db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == o.Tenant && a.Latitude != null && a.AssetNumber != "WM-01").ToListAsync();
            Assert.NotEmpty(placed);
            Assert.All(placed, a =>
            {
                Assert.True(Geo.IsPosition(a.Latitude, a.Longitude));
                var s = sites[a.SiteId];
                Assert.InRange(Geo.DistanceM(s.Latitude!.Value, s.Longitude!.Value, a.Latitude!.Value, a.Longitude!.Value), 0, 300);
                Assert.Equal((PositionSource.Typed, (short?)null), (a.PositionSource, a.PositionAccuracyM));
                Assert.NotNull(a.PositionSetAt);
            });
            var topLevel = await db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == o.Tenant && a.ParentAssetId == null && a.PartId == null && a.AssetNumber.StartsWith("AST-")).ToListAsync();
            Assert.All(topLevel, a => Assert.NotNull(a.Latitude));
            // The parts of a machine are left to show the inheritance from it.
            var children = await db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == o.Tenant && a.ParentAssetId != null).ToListAsync();
            Assert.NotEmpty(children);
            Assert.All(children, a => Assert.Null(a.Latitude));
            return 0;
        });
    }

    [SkippableFact]
    public async Task A_second_run_changes_nothing_of_maps()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));
        Assert.True((await MapsSettingAsync(o.Admin)).GetProperty("on").GetBoolean());

        // An administrator switches maps off; loading the sample again makes no site, so the switch stays where it was put.
        await TestSettings.SetSettingsAsync(o.Admin, s => s["maps"]!["on"] = false);
        var before = await DbAsync(fx, db => db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == o.Tenant && a.Latitude != null).OrderBy(a => a.AssetNumber)
            .Select(a => new { a.AssetNumber, a.Latitude, a.Longitude }).ToListAsync());
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));

        Assert.False((await MapsSettingAsync(o.Admin)).GetProperty("on").GetBoolean());
        await DbAsync(fx, async db =>
        {
            Assert.Equal(1, await db.Assets.IgnoreQueryFilters().CountAsync(a => a.TenantId == o.Tenant && a.AssetNumber == "WM-01"));
            Assert.Equal(1, await db.WorkOrders.IgnoreQueryFilters().CountAsync(w => w.TenantId == o.Tenant && w.Title == "Leak at 7.250 km"));
            Assert.Equal(1, await db.WorkRequests.IgnoreQueryFilters().CountAsync(r => r.TenantId == o.Tenant && r.Title == "Coating damage"));
            var after = await db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == o.Tenant && a.Latitude != null).OrderBy(a => a.AssetNumber)
                .Select(a => new { a.AssetNumber, a.Latitude, a.Longitude }).ToListAsync();
            Assert.Equal(before, after);
            return 0;
        });
    }
    [SkippableFact]
    public async Task A_real_site_with_a_sample_code_keeps_its_assets_as_they_were()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        // The organization already has a site CAI, with a position, and an asset on it without one.
        var cai = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/sites", new { code = "CAI", name = "Our Cairo works", isActive = true, latitude = 30.06, longitude = 31.25 })));
        var real = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/assets", new { assetNumber = "REAL-1", name = "Our boiler", siteId = cai, status = "Active", criticality = "High", warrantyType = "None" })));

        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));

        await DbAsync(fx, async db =>
        {
            var asset = await db.Assets.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == real);
            Assert.Equal(((double?)null, (double?)null, (PositionSource?)null), (asset.Latitude, asset.Longitude, asset.PositionSource));
            // Nothing on the real site got a position, and the water main went to the first site the load made.
            Assert.All(await db.Assets.IgnoreQueryFilters().Where(a => a.SiteId == cai).ToListAsync(), a => Assert.Null(a.Latitude));
            var main = await db.Assets.IgnoreQueryFilters().SingleAsync(a => a.TenantId == o.Tenant && a.AssetNumber == "WM-01");
            Assert.Equal("ALX", (await db.Sites.IgnoreQueryFilters().SingleAsync(s => s.Id == main.SiteId)).Code);
            return 0;
        });
    }

    [SkippableFact]
    public async Task A_real_WM_01_on_another_site_gets_no_sample_leak_or_request()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        // A real asset WM-01, not linear, on the organization's own site.
        var real = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/assets", new { assetNumber = "WM-01", name = "Wash machine", siteId = o.Site, status = "Active", criticality = "Low", warrantyType = "None" })));

        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));

        await DbAsync(fx, async db =>
        {
            var asset = await db.Assets.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == real);
            Assert.Equal(("Wash machine", (decimal?)null, (string?)null, o.Site), (asset.Name, asset.StartChainageKm, asset.LinePoints, asset.SiteId));
            // The sample's leak and coating request are made nowhere (the pipeline needs its own WM-01), and nothing on the real one has chainage.
            Assert.Equal(0, await db.WorkOrders.IgnoreQueryFilters().CountAsync(w => w.TenantId == o.Tenant && (w.Title == "Leak at 7.250 km" || (w.AssetId == real && w.ChainageFromKm != null))));
            Assert.Equal(0, await db.WorkRequests.IgnoreQueryFilters().CountAsync(r => r.TenantId == o.Tenant && (r.Title == "Coating damage" || (r.AssetId == real && r.ChainageFromKm != null))));
            // The new sites' assets still got their positions.
            Assert.True(await db.Assets.IgnoreQueryFilters().AnyAsync(a => a.TenantId == o.Tenant && a.SiteId != o.Site && a.Latitude != null));
            return 0;
        });
    }

    [SkippableFact]
    public async Task Seeding_the_same_new_sites_twice_makes_nothing_twice()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));
        var newSites = await DbAsync(fx, db => db.Sites.IgnoreQueryFilters().Where(s => s.TenantId == o.Tenant && s.Id != o.Site).Select(s => s.Id).ToListAsync());
        Assert.Equal(3, newSites.Count);

        // As if the route reached SeedAsync again for the same sites (a retry after a dropped connection): nothing more is made.
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(o.Tenant));
        Assert.Equal(0, await SampleMaps.SeedAsync(db, newSites));
        Assert.Equal(0, await SampleMaps.SeedAsync(db, []));
        Assert.Equal(1, await db.Assets.IgnoreQueryFilters().CountAsync(a => a.TenantId == o.Tenant && a.AssetNumber == "WM-01"));
        Assert.Equal(1, await db.WorkOrders.IgnoreQueryFilters().CountAsync(w => w.TenantId == o.Tenant && w.Title == "Leak at 7.250 km"));
        Assert.Equal(1, await db.WorkRequests.IgnoreQueryFilters().CountAsync(r => r.TenantId == o.Tenant && r.Title == "Coating damage"));
    }
}

/// <summary>On a server without a map background the sample still makes its map data, but never switches maps on (the switch would be refused).</summary>
public class SampleMapsNoBackgroundTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    [SkippableFact]
    public async Task Sample_data_leaves_maps_off_when_the_server_has_no_map_background()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(o.Admin, s => s["maps"]!["on"] = false);

        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));

        var maps = JsonDocument.Parse(await o.Admin.GetStringAsync("/api/settings")).RootElement.GetProperty("settings").GetProperty("maps");
        Assert.False(maps.GetProperty("on").GetBoolean());
        Assert.Equal(1, await DbAsync(fx, db => db.Assets.IgnoreQueryFilters().CountAsync(a => a.TenantId == o.Tenant && a.AssetNumber == "WM-01")));
    }
}
