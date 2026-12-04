using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.38.0 Task 1: the stock settings, the approval permission, the new tables' site filters and what removing a store level keeps.</summary>
public class StockOptimisationModelTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static void AssertDefaults(StockSettings s)
    {
        Assert.Equal(12, s.HistoryMonths);
        Assert.Equal(30, s.DefaultLeadTimeDays);
        Assert.Equal(90, s.OrderCoverDays);
        Assert.Null(s.OrderingCost);
        Assert.Equal(20, s.HoldingRatePercent);
        Assert.Equal(180, s.SlowMovingDays);
        Assert.Equal(730, s.ObsoleteDays);
        Assert.Equal(1, s.CriticalSpareMinimum);
        Assert.Equal(Criticality.Medium, s.UnlinkedClass);
        Assert.True(s.NeedsApproval);
        Assert.Equal([(Criticality.Low, 90m), (Criticality.Medium, 95m), (Criticality.High, 97.5m), (Criticality.Critical, 99m)],
            s.ServiceLevels.OrderBy(x => x.Key).Select(x => (x.Key, x.Value)).ToList());
    }

    [SkippableFact]
    public async Task New_orgs_have_default_stock_settings()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var stock = (await Ok(await o.Admin.GetAsync("/api/settings"))).GetProperty("settings").GetProperty("stock");
        AssertDefaults(stock.Deserialize<StockSettings>(Json)!);
        // The service levels are keyed by the class's name, and the two fixed values are not saved settings.
        Assert.Equal(["Critical", "High", "Low", "Medium"], stock.GetProperty("serviceLevels").EnumerateObject().Select(p => p.Name).Order().ToList());
        Assert.False(stock.TryGetProperty("minHistoryMonths", out _));
        Assert.False(stock.TryGetProperty("leadTimeSamplesNeeded", out _));
        Assert.Equal((3, 3), (StockSettings.MinHistoryMonths, StockSettings.LeadTimeSamplesNeeded));
    }

    [Fact]
    public void Settings_stored_before_stock_deserialize_to_the_defaults() =>
        AssertDefaults(JsonSerializer.Deserialize<TenantSettings>("""{"defaultLanguage":"ar"}""", Json)!.Stock);

    private Task<StockSettings> StoredStockAsync(Guid tenant) =>
        DbAsync(fx, async db => (await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenant)).Settings.Stock);

    [SkippableFact]
    public async Task Saving_general_settings_keeps_stock_settings()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        // Task 4 sets this through PUT /api/settings/stock; until then, straight in the database.
        await DbAsync(fx, async db =>
        {
            var t = await db.Tenants.SingleAsync(x => x.Id == o.Tenant);
            var copy = JsonSerializer.Deserialize<TenantSettings>(JsonSerializer.Serialize(t.Settings, Json), Json)!;
            copy.Stock.HistoryMonths = 18;
            t.Settings = copy;
            return await db.SaveChangesAsync();
        });
        Assert.Equal(18, (await StoredStockAsync(o.Tenant)).HistoryMonths);

        var stored = (await Ok(await o.Admin.GetAsync("/api/settings"))).GetProperty("settings");
        // The page sends everything back with its own edit, stock left out...
        var leftOut = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(stored.GetRawText())!;
        leftOut.Remove("stock");
        await Ok(await o.Admin.PutAsJsonAsync("/api/settings", new { name = "Loop Co", settings = leftOut }));
        Assert.Equal(18, (await StoredStockAsync(o.Tenant)).HistoryMonths);

        // ... or with different values.
        var different = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(stored.GetRawText())!;
        different["stock"] = JsonSerializer.SerializeToElement(new { historyMonths = 6, needsApproval = false });
        await Ok(await o.Admin.PutAsJsonAsync("/api/settings", new { name = "Loop Co", settings = different }));
        var after = await StoredStockAsync(o.Tenant);
        Assert.Equal((18, true), (after.HistoryMonths, after.NeedsApproval));
    }

    [SkippableFact]
    public async Task Maintenance_manager_of_a_new_org_can_approve_levels()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        Assert.Equal("inventory.approveLevels", Permissions.InventoryApproveLevels);
        var o = await OrgAsync(fx, emailOn: false);
        var listed = (await Ok(await o.Admin.GetAsync("/api/roles/permissions"))).EnumerateArray().Single(p => p.GetProperty("code").GetString() == Permissions.InventoryApproveLevels);
        Assert.Equal(("Inventory", "Approve stock level changes"), (listed.GetProperty("group").GetString(), listed.GetProperty("name").GetString()));

        var roles = (await Ok(await o.Admin.GetAsync("/api/roles"))).EnumerateArray().ToList();
        List<string?> Perms(string role) => roles.Single(r => r.GetProperty("name").GetString() == role).GetProperty("permissions").EnumerateArray().Select(p => p.GetString()).ToList();
        Assert.Contains(Permissions.InventoryApproveLevels, Perms("Maintenance Manager"));
        Assert.Contains(Permissions.InventoryApproveLevels, Perms("Administrator"));
        Assert.DoesNotContain(Permissions.InventoryApproveLevels, Perms("Technician"));
        Assert.DoesNotContain(Permissions.InventoryApproveLevels, Perms("Viewer"));
        Assert.Contains(Permissions.InventoryApproveLevels, TenantProvisioning.DefaultRoles.Single(r => r.Name == "Maintenance Manager").Permissions);
    }

    // ---------------- Seeding ----------------

    private async Task<T> InTenantAsync<T>(Guid tenant, Func<CmmsDbContext, Task<T>> work, IReadOnlyList<Guid>? sites = null)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant, siteIds: sites));
        return await work(db);
    }

    private static async Task<Guid> StoreAsync(HttpClient c, Guid site, string code) => Id(await Ok(await c.PostAsJsonAsync("/api/stores", new { code, name = $"Store {code}", siteId = site })));

    private static object PartBody(params Guid[] stores) => new
    {
        partNumber = "SO-1", name = "Seal", unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = false, allowNegativeStock = false,
        levels = stores.Select(s => new { storeId = s, bin = "A1", minLevel = 1, reorderLevel = 2, maxLevel = 5, reorderQuantity = 3 }),
    };

    private static StockRecommendation Recommendation(StockLevel l) => new()
    {
        TenantId = l.TenantId, StockLevelId = l.Id, PartId = l.PartId, StoreId = l.StoreId, CalculatedOn = Today, Kind = StockKind.Regular, Class = Criticality.Medium,
        ServiceLevel = 95m, DailyUse = 1m, DailySpread = 0.5m, LeadTimeDays = 10m, LeadTimeSpread = 0m, LeadTimeSource = LeadTimeSource.Default, LeadTimeSamples = 0,
        MinLevel = 3, ReorderLevel = 13, MaxLevel = 103, ReorderQuantity = 90, ValueBefore = 100m, ValueAfter = 80m, ExcessValue = 20m, StockoutsBefore = 1.5m, StockoutsAfter = 0.2m,
        Facts = "{}",
    };

    private static StockLevelChangeLine Line(StockLevel l) => new()
    {
        TenantId = l.TenantId, StockLevelId = l.Id, PartId = l.PartId, StoreId = l.StoreId,
        OldMin = l.MinLevel, OldReorder = l.ReorderLevel, OldMax = l.MaxLevel, OldReorderQuantity = l.ReorderQuantity,
        NewMin = 3, NewReorder = 13, NewMax = 103, NewReorderQuantity = 90, ValueBefore = 100m, ValueAfter = 80m,
    };

    private static StockLevelChange Change(Guid tenant, string number, params StockLevelChangeLine[] lines) => new()
    {
        TenantId = tenant, Number = number, ProposedById = Guid.NewGuid(), ProposedByName = "Store Keeper", ProposedAt = DateTimeOffset.UtcNow, LineCount = lines.Length, Lines = [.. lines],
    };

    [SkippableFact]
    public async Task Site_filters_hide_other_sites_rows()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var siteB = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second", isActive = true })));
        var storeA = await StoreAsync(o.Admin, o.Site, "A");
        var storeB = await StoreAsync(o.Admin, siteB, "B");
        var part = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/parts", PartBody(storeA, storeB))));
        var seeded = await InTenantAsync(o.Tenant, async db =>
        {
            var levels = await db.StockLevels.Where(l => l.PartId == part).ToListAsync();
            var a = levels.Single(l => l.StoreId == storeA);
            var b = levels.Single(l => l.StoreId == storeB);
            db.StockRecommendations.AddRange(Recommendation(a), Recommendation(b));
            var lineA = Line(a);
            var both = Change(o.Tenant, "SLC-000001", lineA, Line(b));
            var onlyB = Change(o.Tenant, "SLC-000002", Line(b));
            db.StockLevelChanges.AddRange(both, onlyB);
            await db.SaveChangesAsync();
            return (LevelA: a.Id, LineA: lineA.Id, Both: both.Id);
        });

        var all = await InTenantAsync(o.Tenant, async db =>
            (await db.StockRecommendations.CountAsync(), await db.StockLevelChangeLines.CountAsync(), await db.StockLevelChanges.CountAsync()));
        Assert.Equal((2, 3, 2), all);

        var siteA = await InTenantAsync(o.Tenant, async db => (
            Recommendations: await db.StockRecommendations.Select(r => r.StockLevelId).ToListAsync(),
            Lines: await db.StockLevelChangeLines.Select(l => l.Id).ToListAsync(),
            Changes: await db.StockLevelChanges.Select(c => c.Id).ToListAsync()), [o.Site]);
        Assert.Equal([seeded.LevelA], siteA.Recommendations);
        Assert.Equal([seeded.LineA], siteA.Lines);
        Assert.Equal([seeded.Both], siteA.Changes); // the change with a site-A line, not the one with only a site-B line
    }

    [SkippableFact]
    public async Task Removing_a_level_keeps_change_lines_and_drops_its_recommendation()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var keep = await StoreAsync(o.Admin, o.Site, "MAIN");
        var drop = await StoreAsync(o.Admin, o.Site, "SAT");
        var part = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/parts", PartBody(keep, drop))));
        var levels = await InTenantAsync(o.Tenant, db => db.StockLevels.AsNoTracking().Where(l => l.PartId == part).ToListAsync());
        var dropped = levels.Single(l => l.StoreId == drop);
        var kept = levels.Single(l => l.StoreId == keep);
        var lines = await InTenantAsync(o.Tenant, async db =>
        {
            db.StockRecommendations.AddRange(Recommendation(dropped), Recommendation(kept));
            var (a, b) = (Line(dropped), Line(kept));
            db.StockLevelChanges.Add(Change(o.Tenant, "SLC-000001", a, b));
            await db.SaveChangesAsync();
            return new[] { a.Id, b.Id };
        });
        Task<(bool Level, bool Recommendation, int Lines)> StateAsync(Guid level) => InTenantAsync(o.Tenant, async db =>
            (await db.StockLevels.AnyAsync(l => l.Id == level), await db.StockRecommendations.AnyAsync(r => r.StockLevelId == level),
             await db.StockLevelChangeLines.CountAsync(l => lines.Contains(l.Id))));

        // The part edit removes the level: its recommendation goes with it, the change's line stays (approval will mark it gone).
        await Ok(await o.Admin.PutAsJsonAsync($"/api/parts/{part}", PartBody(keep)));
        Assert.Equal((false, false, 2), await StateAsync(dropped.Id));
        Assert.Equal((true, true, 2), await StateAsync(kept.Id));

        // A store with no levels left, and the part itself, can still be deleted: lines point at them, and both are only marked deleted.
        Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/stores/{drop}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/parts/{part}")).StatusCode);
        Assert.Equal((false, false, 2), await StateAsync(kept.Id));
    }
}
