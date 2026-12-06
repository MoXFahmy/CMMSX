using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Maps;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>Maps 0.42.0, the model: positions and chainage on assets, check-ins on work orders, and the maps switch in the settings.</summary>
public class MapsModelTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    [Fact]
    public void Enum_values_are_fixed()
    {
        Assert.Equal(4, (int)PositionSource.Import);
        Assert.Equal(6, (int)MapPointSource.Site);
        Assert.Equal(1, (int)MapPointSource.Spot);
    }

    private Task<int> SaveAssetAsync(Loop.Org org, double? lat, double? lng, decimal? start = null, decimal? end = null) => DbAsync(fx, db =>
    {
        db.Assets.Add(new Asset
        {
            TenantId = org.Tenant, AssetNumber = "M-" + Guid.NewGuid().ToString("N")[..10], Name = "Mapped", SiteId = org.Site,
            Latitude = lat, Longitude = lng, StartChainageKm = start, EndChainageKm = end,
        });
        return db.SaveChangesAsync();
    });

    [SkippableFact]
    public async Task An_asset_position_needs_both_halves()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAssetAsync(org, 30, null));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAssetAsync(org, null, 31));
        Assert.True(await SaveAssetAsync(org, 30, 31) > 0);
        Assert.True(await SaveAssetAsync(org, null, null) > 0);
    }

    [SkippableFact]
    public async Task Asset_chainage_needs_both_ends_in_order()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAssetAsync(org, null, null, 5m, 5m));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAssetAsync(org, null, null, 5m, null));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAssetAsync(org, null, null, null, 5m));
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAssetAsync(org, null, null, 6m, 5m));
        Assert.True(await SaveAssetAsync(org, null, null, 0.000m, 12.500m) > 0);
        var read = await DbAsync(fx, db => db.Assets.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == org.Tenant && a.EndChainageKm != null).Select(a => new { a.StartChainageKm, a.EndChainageKm }).SingleAsync());
        Assert.Equal(0.000m, read.StartChainageKm);
        Assert.Equal(12.500m, read.EndChainageKm);
    }

    private static Task<string> SettingsTextAsync(CmmsDbContext db, Guid tenant) =>
        db.Database.SqlQueryRaw<string>("SELECT Settings AS [Value] FROM Tenants WHERE Id = {0}", tenant).SingleAsync();

    [SkippableFact]
    public async Task The_switch_sql_writes_maps_off_and_nothing_else()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var a = await OrgAsync(fx, emailOn: false);
        var b = await OrgAsync(fx, emailOn: false);
        var c = await OrgAsync(fx, emailOn: false);
        // A: no maps key at all (an organization from before 0.42.0). B: maps on, and a stock setting off its default. C: as signed up.
        await DbAsync(fx, db => db.Database.ExecuteSqlRawAsync("UPDATE Tenants SET Settings = JSON_MODIFY(Settings, '$.maps', NULL) WHERE Id = {0}", a.Tenant));
        await DbAsync(fx, db => db.Database.ExecuteSqlRawAsync(
            "UPDATE Tenants SET Settings = JSON_MODIFY(JSON_MODIFY(Settings, '$.maps', JSON_QUERY('{{\"on\":true,\"checkIn\":true,\"checkInRadiusM\":500}}')), '$.stock.needsApproval', CAST(0 AS bit)) WHERE Id = {0}", b.Tenant));
        var orgs = new[] { a, b, c };
        var before = new Dictionary<Guid, string>();
        foreach (var o in orgs) before[o.Tenant] = await DbAsync(fx, db => SettingsTextAsync(db, o.Tenant));
        Assert.DoesNotContain("\"maps\"", before[a.Tenant]);
        Assert.Contains("\"stock\"", before[b.Tenant]);

        // EF formats raw SQL, so the braces of the JSON are doubled here; a migration runs the text as it is.
        await DbAsync(fx, db => db.Database.ExecuteSqlRawAsync(MapsMigrationSql.Sql.Replace("{", "{{").Replace("}", "}}")));

        foreach (var o in orgs)
        {
            var after = await DbAsync(fx, db => SettingsTextAsync(db, o.Tenant));
            var maps = JsonDocument.Parse(await DbAsync(fx, db => db.Database.SqlQueryRaw<string>("SELECT JSON_QUERY(Settings, '$.maps') AS [Value] FROM Tenants WHERE Id = {0}", o.Tenant).SingleAsync()));
            Assert.Equal("""{"on":false,"checkIn":false,"checkInRadiusM":200}""", maps.RootElement.GetRawText().Replace(" ", ""));
            // Nothing else changed: take the maps key out of both and they are the same text.
            var rest = (string s) => DbAsync(fx, db => db.Database.SqlQueryRaw<string>("SELECT JSON_MODIFY({0}, '$.maps', NULL) AS [Value]", s).SingleAsync());
            Assert.Equal(await rest(before[o.Tenant]), await rest(after));
            var read = await DbAsync(fx, db => db.Tenants.AsNoTracking().Where(t => t.Id == o.Tenant).Select(t => t.Settings).SingleAsync());
            Assert.False(read.Maps.On);
            Assert.False(read.Maps.CheckIn);
            Assert.Equal(200, read.Maps.CheckInRadiusM);
        }
        // B's other setting survived.
        Assert.False((await DbAsync(fx, db => db.Tenants.AsNoTracking().Where(t => t.Id == b.Tenant).Select(t => t.Settings).SingleAsync())).Stock.NeedsApproval);
    }

    [Fact]
    public void A_settings_block_without_maps_reads_off()
    {
        var s = JsonSerializer.Deserialize<TenantSettings>("""{"health":{}}""", Json)!;
        Assert.False(s.Maps.On);
        Assert.False(s.Maps.CheckIn);
        Assert.Equal(200, s.Maps.CheckInRadiusM);
    }

    [Fact]
    public void Guards_are_placed()
    {
        Assert.Equal("WorkOrder", AuditScope.ParentTypeOf(typeof(WorkOrderCheckIn)));
        Assert.False(AuditScope.IsRecorded(typeof(UserSession)));
        Assert.Contains((typeof(WorkOrderCheckIn), "EmployeeName", (string?)null), NameColumns.All);
        // A check-in never holds where a person was.
        Assert.DoesNotContain(typeof(WorkOrderCheckIn).GetProperties(), p => p.Name.Contains("Latitude", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Longitude", StringComparison.OrdinalIgnoreCase));
    }

    [SkippableFact]
    public async Task Check_ins_follow_their_work_order()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var s2 = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second", isActive = true })));
        var wo1 = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "At S1", siteId = org.Site, type = "Corrective", priority = "Low" })));
        var wo2 = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "At S2", siteId = s2, type = "Corrective", priority = "Low" })));
        await DbAsync(fx, db =>
        {
            foreach (var wo in new[] { wo1, wo2 })
                db.WorkOrderCheckIns.Add(new WorkOrderCheckIn
                {
                    TenantId = org.Tenant, WorkOrderId = wo, EmployeeId = Guid.NewGuid(), EmployeeName = "Tech One", At = DateTimeOffset.UtcNow, DistanceM = 120, AccuracyM = 15,
                    Near = true, PointSource = MapPointSource.Asset, CreatedAt = DateTimeOffset.UtcNow,
                });
            return db.SaveChangesAsync();
        });
        var seen = await DbAsync(fx, async db =>
        {
            var options = db.GetService<DbContextOptions<CmmsDbContext>>();
            await using var limited = new CmmsDbContext(options, new FixedTenantContext(org.Tenant, null, "Limited", "Web", siteIds: [org.Site]));
            return await limited.WorkOrderCheckIns.AsNoTracking().Select(x => x.WorkOrderId).ToListAsync();
        });
        Assert.Equal([wo1], seen);
        var all = await DbAsync(fx, async db =>
        {
            var options = db.GetService<DbContextOptions<CmmsDbContext>>();
            await using var open = new CmmsDbContext(options, new FixedTenantContext(org.Tenant));
            return await open.WorkOrderCheckIns.AsNoTracking().CountAsync();
        });
        Assert.Equal(2, all);
    }
}
