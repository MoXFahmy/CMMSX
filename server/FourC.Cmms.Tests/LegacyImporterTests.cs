using System.Text.Json;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Migration;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>The 4CSQL importer as a library (0.29.7), run against the synthetic 4CSQL database.</summary>
public class LegacyImporterTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    /// <summary>The app's options for the test database (scoped: the test keeps <paramref name="scope"/> open while it uses them).</summary>
    private static DbContextOptions<CmmsDbContext> Options(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();

    /// <summary>A new, empty organization to import into, made the way the command line's --create-tenant makes one.</summary>
    private static async Task<Guid> TenantAsync(DbContextOptions<CmmsDbContext> options)
    {
        var tenantId = Guid.CreateVersion7();
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        await TenantProvisioning.CreateAsync(db, new PasswordHasher<AppUser>(), tenantId, "Synthetic Co", "Admin", Addr("admin"), "Passw0rd!x", seedCategories: false);
        return tenantId;
    }

    /// <summary>Builds the synthetic database, imports it into a new organization and drops it again.</summary>
    private static async Task<(Guid Tenant, LegacyReport Report)> ImportAsync(DbContextOptions<CmmsDbContext> options, IProgress<LegacyProgress>? progress = null)
    {
        var tenantId = await TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Environment.GetEnvironmentVariable("CMMS_TEST_SQL")!);
        try
        {
            await using var legacy = new SqlConnection(source);
            await legacy.OpenAsync();
            var report = await LegacyImporter.RunAsync(legacy, options, tenantId, new LegacyImportOptions("Test import"), progress, CancellationToken.None);
            return (tenantId, report);
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    /// <summary>Reports on the calling thread, in order (<see cref="Progress{T}"/> posts to the thread pool).</summary>
    private sealed class Recorder : IProgress<LegacyProgress>
    {
        public List<LegacyProgress> Seen { get; } = [];
        public void Report(LegacyProgress value) => Seen.Add(value);
    }

    [SkippableFact]
    public async Task Imports_the_synthetic_database()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var (tenantId, report) = await ImportAsync(Options(scope));

        Assert.Equal(120, report.Counts["Asset"].Created);
        Assert.Equal(300, report.Counts["Work order"].Created);
        Assert.Equal(150, report.Counts["Work request"].Created);
        Assert.Equal("6.108.1.1", report.LegacyVersion);
        // Every table and column the importer reads is there, so no query was skipped.
        Assert.DoesNotContain(report.Warnings, w => w.Contains("Legacy query skipped"));
        // The round across both sites became one schedule per site.
        Assert.Contains(report.Warnings, w => w.Contains("its assets are in 2 sites"));

        await using var db = new CmmsDbContext(Options(scope), new FixedTenantContext(tenantId));
        // W0001 was raised at L1 for asset A002, which sits at L2: it keeps both.
        var wo = await db.WorkOrders.SingleAsync(w => w.Number == "W0001");
        var asset = await db.Assets.SingleAsync(a => a.AssetNumber == "A002");
        var l1 = await db.Locations.SingleAsync(l => l.Code == "L1");
        Assert.Equal(asset.Id, wo.AssetId);
        Assert.Equal(l1.Id, wo.LocationId);
        Assert.NotEqual(asset.LocationId, wo.LocationId);
        // Arabic text comes across intact.
        Assert.Equal("مضخة مياه رئيسية", (await db.Assets.SingleAsync(a => a.AssetNumber == "A003")).Name);
        // A request raised into a work order is linked both ways.
        var request = await db.WorkRequests.SingleAsync(r => r.Number == "R0001");
        var raised = await db.WorkOrders.SingleAsync(w => w.Number == "W0101");
        Assert.Equal(raised.Id, request.WorkOrderId);
        Assert.Equal(request.Id, raised.WorkRequestId);
    }

    [SkippableFact]
    public async Task Progress_reports_every_stage_in_order()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var progress = new Recorder();
        using var scope = fx.Factory!.Services.CreateScope();
        await ImportAsync(Options(scope), progress);

        var stages = new List<string>();
        foreach (var p in progress.Seen)
            if (stages.Count == 0 || stages[^1] != p.Stage) stages.Add(p.Stage);
        Assert.Equal(["Reading 4CSQL", "Sites and locations", "Assets", "Transfers", "People and requests", "Work orders", "Work order details",
            "PM", "PM steps", "Parts and stock", "PM parts", "Lists"], LegacyImporter.Stages);
        Assert.Equal(LegacyImporter.Stages, stages);
        Assert.All(progress.Seen, p =>
        {
            Assert.Equal(12, p.Steps);
            Assert.Equal(LegacyImporter.Stages[p.Step - 1], p.Stage);
            Assert.True(p.Done >= 0 && (p.Total == 0 || p.Done <= p.Total), $"{p.Stage}: {p.Done} of {p.Total}");
        });
        // The big stages report their batches, not only their start.
        Assert.Contains(progress.Seen, p => p.Stage == "Work orders" && p.Done == 300);
    }

    [Fact]
    public void Report_round_trips_through_json()
    {
        var report = new LegacyReport { LegacyVersion = "6.108.1.1", Seconds = 12.5 };
        report.Created("Asset");
        report.Created("Asset");
        report.Updated("Asset");
        report.Created("Work order");
        report.Warn("PM PM10: its assets are in 2 sites; imported as PM10-S1, PM10-S2.");

        var back = JsonSerializer.Deserialize<LegacyReport>(JsonSerializer.Serialize(report))!;

        Assert.Equal(new LegacyCount(2, 1), back.Counts["Asset"]);
        Assert.Equal(new LegacyCount(1, 0), back.Counts["Work order"]);
        Assert.Equal(["Asset", "Work order"], back.Counts.Keys);
        Assert.Equal(report.Warnings, back.Warnings);
        Assert.Equal("6.108.1.1", back.LegacyVersion);
        Assert.Equal(12.5, back.Seconds);
    }
}
