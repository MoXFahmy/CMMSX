using System.Text.Json;
using FourC.Cmms.Core.Maps;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.42.0 Task 17: the sample organization carries positions on its assets, a linear asset with a line, a leak on it and a coating defect,
/// and has maps switched on; a second load makes none of it again and leaves the switch where an administrator put it.
/// </summary>
public class SampleMapsTests(ApiFixture fx) : IClassFixture<ApiFixture>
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
}
