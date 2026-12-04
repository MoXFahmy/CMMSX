using System.Data.Common;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Work;
using FourC.Cmms.Migration;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>The 4CSQL importer as a library (0.29.7), run against the synthetic 4CSQL database.</summary>
public class LegacyImporterTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string AdminPassword = "Passw0rd!x";
    private static string Sql => Environment.GetEnvironmentVariable("CMMS_TEST_SQL")!;

    /// <summary>The app's options for the test database (scoped: the test keeps <paramref name="scope"/> open while it uses them).</summary>
    private static DbContextOptions<CmmsDbContext> Options(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();

    /// <summary>A new, empty organization to import into, made the way the command line's --create-tenant makes one.</summary>
    private static async Task<Guid> TenantAsync(DbContextOptions<CmmsDbContext> options, string? adminEmail = null)
    {
        var tenantId = Guid.CreateVersion7();
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        await TenantProvisioning.CreateAsync(db, new PasswordHasher<AppUser>(), tenantId, "Synthetic Co", "Admin", adminEmail ?? Addr("admin"), AdminPassword, seedCategories: false);
        // Into setup, as the import machine puts an organization before it imports: the test server's automatic jobs (PM generation, notices)
        // leave it alone, so only the import writes to it (on CI the PM job once ran mid-test and added 83 activity lines).
        await db.Tenants.Where(t => t.Id == tenantId).ExecuteUpdateAsync(s => s.SetProperty(t => t.SetupSince, DateTimeOffset.UtcNow));
        return tenantId;
    }

    /// <summary>One import of the 4CSQL database at <paramref name="source"/> into <paramref name="tenantId"/>.</summary>
    private static async Task<LegacyReport> ImportAsync(string source, DbContextOptions<CmmsDbContext> options, Guid tenantId, int batchSize = ImportBatch.Size,
        IProgress<LegacyProgress>? progress = null, CancellationToken ct = default)
    {
        await using var legacy = new SqlConnection(source);
        await legacy.OpenAsync(ct);
        return await LegacyImporter.RunAsync(legacy, options, tenantId, new LegacyImportOptions("Test import", batchSize), progress, ct);
    }

    /// <summary>Builds the synthetic database, imports it into a new organization and drops it again.</summary>
    private static async Task<(Guid Tenant, LegacyReport Report)> ImportAsync(DbContextOptions<CmmsDbContext> options, IProgress<LegacyProgress>? progress = null)
    {
        var tenantId = await TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            return (tenantId, await ImportAsync(source, options, tenantId, progress: progress));
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    /// <summary>The organization's rows, by table (deleted records included).</summary>
    private static async Task<Dictionary<string, int>> CountsAsync(DbContextOptions<CmmsDbContext> options, Guid tenantId)
    {
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        return await OrganizationEraser.CountsAsync(db, tenantId, CancellationToken.None);
    }

    /// <summary>Reports on the calling thread, in order (<see cref="Progress{T}"/> posts to the thread pool).</summary>
    private sealed class Recorder : IProgress<LegacyProgress>
    {
        public List<LegacyProgress> Seen { get; } = [];
        public void Report(LegacyProgress value) => Seen.Add(value);
    }

    /// <summary>Stops the import (as the console's Stop does) once <paramref name="stage"/> has saved its first batch.</summary>
    private sealed class StopIn(string stage, CancellationTokenSource stop) : IProgress<LegacyProgress>
    {
        public void Report(LegacyProgress value)
        {
            if (value.Stage == stage && value.Done > 0) stop.Cancel();
        }
    }

    /// <summary>The rows each save writes: entries added, changed or removed when it starts.</summary>
    private sealed class SaveCounter : SaveChangesInterceptor
    {
        public List<int> Rows { get; } = [];

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            Rows.Add(eventData.Context!.ChangeTracker.Entries().Count(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted));
            return base.SavingChangesAsync(eventData, result, ct);
        }
    }

    /// <summary>Every statement that isn't a query, with the rows it changed (set-based updates and raw SQL included, which a save interceptor can't see).</summary>
    private sealed class StatementCounter : DbCommandInterceptor
    {
        public List<(string Sql, int Rows)> Statements { get; } = [];

        public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
        {
            Statements.Add((command.CommandText, result));
            return base.NonQueryExecuted(command, eventData, result);
        }

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken ct = default)
        {
            Statements.Add((command.CommandText, result));
            return base.NonQueryExecutedAsync(command, eventData, result, ct);
        }
    }

    /// <summary>
    /// Runs the all-organization due-time pass, as another server starting or the hourly PM scheduler would, right after the first save
    /// that added rows of <typeparamref name="T"/>: the import is then in the middle of its work.
    /// </summary>
    private sealed class DuePassAfterSaveOf<T>(DbContextOptions<CmmsDbContext> plain) : SaveChangesInterceptor where T : class
    {
        private bool _holds, _done;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            _holds = eventData.Context!.ChangeTracker.Entries<T>().Any(e => e.State == EntityState.Added);
            return base.SavingChangesAsync(eventData, result, ct);
        }

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken ct = default)
        {
            if (_holds && !_done)
            {
                _done = true;
                await using var root = new CmmsDbContext(plain, new FixedTenantContext(null));
                await DueBackfill.RunAsync(root, ct);
            }
            return await base.SavedChangesAsync(eventData, result, ct);
        }
    }

    /// <summary>Stops the import (cancels <paramref name="stop"/>) right after the first save that added rows of <typeparamref name="T"/> has gone through.</summary>
    private sealed class StopAfterSaveOf<T>(CancellationTokenSource stop) : SaveChangesInterceptor where T : class
    {
        private bool _holds;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            _holds = eventData.Context!.ChangeTracker.Entries<T>().Any(e => e.State == EntityState.Added);
            return base.SavingChangesAsync(eventData, result, ct);
        }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken ct = default)
        {
            if (_holds) stop.Cancel();
            return base.SavedChangesAsync(eventData, result, ct);
        }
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
        // A002's parent is A001 (4CSQL's sibling table).
        Assert.Equal((await db.Assets.SingleAsync(a => a.AssetNumber == "A001")).Id, asset.ParentAssetId);
        // Arabic text comes across intact.
        Assert.Equal("مضخة مياه رئيسية", (await db.Assets.SingleAsync(a => a.AssetNumber == "A003")).Name);
        // A request raised into a work order is linked both ways.
        var request = await db.WorkRequests.SingleAsync(r => r.Number == "R0001");
        var raised = await db.WorkOrders.SingleAsync(w => w.Number == "W0101");
        Assert.Equal(raised.Id, request.WorkOrderId);
        Assert.Equal(request.Id, raised.WorkRequestId);
        // Every imported due date got its due time (the due-time backfill ran for this organization).
        Assert.All(await db.WorkOrders.Where(w => w.DueDate != null).ToListAsync(), w => Assert.NotNull(w.DueAt));
        Assert.All(await db.WorkRequests.Where(r => r.RequiredBy != null).ToListAsync(), r => Assert.NotNull(r.DueAt));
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

    [SkippableFact]
    public async Task Every_save_writes_at_most_the_batch_size()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var tenantId = await TenantAsync(Options(scope));
        var saves = new SaveCounter();
        var statements = new StatementCounter();
        var counted = new DbContextOptionsBuilder<CmmsDbContext>(Options(scope)).AddInterceptors(saves, statements).Options;
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            var report = await ImportAsync(source, counted, tenantId, batchSize: 50);
            Assert.Equal(300, report.Counts["Work order"].Created);
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }

        // Well over a thousand rows went in, in batches of at most 50 (a lock held per row, never a whole table).
        Assert.True(saves.Rows.Count(n => n > 0) >= 30, $"{saves.Rows.Count(n => n > 0)} saves wrote rows");
        Assert.All(saves.Rows, n => Assert.True(n <= 50, $"a save wrote {n} rows; all saves: {string.Join(", ", saves.Rows)}"));
        // So did every set-based statement: the due times of 300 work orders and 150 requests, and the brand link of 120 assets, each
        // took several statements of 50 rows, repeated until all were done.
        Assert.All(statements.Statements, st => Assert.True(st.Rows <= 50, $"a statement changed {st.Rows} rows: {st.Sql}"));
        Assert.True(statements.Statements.Count(st => st.Sql.Contains("UPDATE TOP") && st.Sql.Contains("WorkOrders") && st.Rows == 50) >= 2);
        Assert.True(statements.Statements.Count(st => st.Sql.Contains("UPDATE TOP") && st.Sql.Contains("WorkRequests") && st.Rows == 50) >= 2);
        Assert.True(statements.Statements.Count(st => st.Sql.Contains("[BrandId]") && st.Rows == 50) >= 2);
        await using var db = new CmmsDbContext(Options(scope), new FixedTenantContext(tenantId));
        Assert.Equal(0, await db.WorkOrders.CountAsync(w => w.DueDate != null && w.DueAt == null));
        Assert.Equal(0, await db.WorkRequests.CountAsync(r => r.RequiredBy != null && r.DueAt == null));
        // The lists, saved in batches too: one brand for the 120 assets' maker, a model each, every asset linked to both.
        var acme = await db.Brands.SingleAsync(b => b.Name == "Acme");
        Assert.Equal(120, await db.BrandModels.CountAsync(m => m.BrandId == acme.Id));
        Assert.Equal(120, await db.Assets.CountAsync(a => a.BrandId == acme.Id && a.ModelId != null));
    }

    [SkippableFact]
    public async Task Due_times_are_filled_in_batches_for_one_organization_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var mine = await TenantAsync(options);
        var other = await TenantAsync(options);
        var day = new DateOnly(2025, 3, 1);
        foreach (var tenant in new[] { mine, other })
        {
            await using var db = new CmmsDbContext(options, new FixedTenantContext(tenant));
            var site = new Site { Code = "S1", Name = "Site" };
            db.Sites.Add(site);
            for (var i = 0; i < 5; i++) db.WorkOrders.Add(new WorkOrder { Number = $"W{i}", Title = "Due", SiteId = site.Id, DueDate = day.AddDays(i) });
            for (var i = 0; i < 3; i++) db.WorkRequests.Add(new WorkRequest { Number = $"R{i}", Title = "Due", SiteId = site.Id, RequiredBy = day.AddDays(i) });
            await db.SaveChangesAsync();
        }

        var statements = new StatementCounter();
        await using (var db = new CmmsDbContext(new DbContextOptionsBuilder<CmmsDbContext>(options).AddInterceptors(statements).Options, new FixedTenantContext(mine)))
            await DueBackfill.RunAsync(db, mine, batch: 2);

        // Statements of at most 2 rows, repeated until the organization's 5 work orders and 3 requests all have their due time.
        Assert.All(statements.Statements, st => Assert.True(st.Rows <= 2, $"a statement changed {st.Rows} rows"));
        Assert.True(statements.Statements.Count(st => st.Sql.Contains("WorkOrders")) >= 3);
        await using var check = new CmmsDbContext(options, new FixedTenantContext(null));
        var orders = await check.WorkOrders.IgnoreQueryFilters().Where(w => w.TenantId == mine || w.TenantId == other).ToListAsync();
        var requests = await check.WorkRequests.IgnoreQueryFilters().Where(r => r.TenantId == mine || r.TenantId == other).ToListAsync();
        Assert.All(orders.Where(w => w.TenantId == mine), w => Assert.Equal(w.DueDate, DateOnly.FromDateTime(w.DueAt!.Value.UtcDateTime)));
        Assert.All(requests.Where(r => r.TenantId == mine), r => Assert.Equal(r.RequiredBy, DateOnly.FromDateTime(r.DueAt!.Value.UtcDateTime)));
        // The other organization's rows are left alone.
        Assert.Equal(5, orders.Count(w => w.TenantId == other && w.DueAt == null));
        Assert.Equal(3, requests.Count(r => r.TenantId == other && r.DueAt == null));
    }

    [SkippableFact]
    public async Task A_group_bigger_than_a_batch_is_saved_whole_so_a_rerun_finishes_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            // A round work order's assets are one group: a re-run takes a round work order with any of them to have them all. With batches
            // of 1, its 2 assets are more than a batch, so they are saved in one save; the import is stopped right after it.
            var stopped = await TenantAsync(options);
            using var stop = new CancellationTokenSource();
            var stopping = new DbContextOptionsBuilder<CmmsDbContext>(options).AddInterceptors(new StopAfterSaveOf<WorkOrderAsset>(stop)).Options;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImportAsync(source, stopping, stopped, batchSize: 1, ct: stop.Token));
            Assert.Equal(2, (await CountsAsync(options, stopped))["WorkOrderAsset"]);

            // Run again: it ends as one clean run, whose report says which groups were bigger than a batch (kind and size, no record numbers).
            await ImportAsync(source, options, stopped);
            var clean = await TenantAsync(options);
            var report = await ImportAsync(source, options, clean, batchSize: 1);
            Assert.Equal(3, report.Warnings.Count(w => w == "Assets of one round work order: 2 rows, more than one save's 1, were saved together."));
            Assert.Equal(await CountsAsync(options, clean), await CountsAsync(options, stopped));
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    [SkippableFact]
    public async Task The_all_organization_due_pass_leaves_an_import_in_progress_alone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            // 0.37.0 CI: another test server started mid-import, its due-time pass gave the imported work orders their due time and so
            // changed their row versions, and the import's next save of a work order failed as "changed since loaded".
            var tenantId = await TenantAsync(options);
            var busy = new DbContextOptionsBuilder<CmmsDbContext>(options).AddInterceptors(new DuePassAfterSaveOf<WorkOrderStatusChange>(options)).Options;
            await ImportAsync(source, busy, tenantId, batchSize: 1);

            // The import finished and gave its own due dates their due time when it ended.
            await using var check = new CmmsDbContext(options, new FixedTenantContext(null));
            Assert.False(await check.WorkOrders.IgnoreQueryFilters().AnyAsync(w => w.TenantId == tenantId && w.DueDate != null && w.DueAt == null));
            Assert.True(await check.WorkOrders.IgnoreQueryFilters().AnyAsync(w => w.TenantId == tenantId && w.DueAt != null));
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    [SkippableFact]
    public async Task Rerun_after_a_stop_matches_a_clean_run()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            // Stopped part-way through the work orders' details, after their first batch was saved.
            var stopped = await TenantAsync(options);
            using var stop = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ImportAsync(source, options, stopped, batchSize: 50, progress: new StopIn("Work order details", stop), ct: stop.Token));
            // What was saved stays: every work order, and some of their details but not all.
            var partial = await CountsAsync(options, stopped);
            Assert.Equal(300, partial["WorkOrder"]);
            Assert.InRange(partial.GetValueOrDefault("WorkOrderAssignee"), 1, 99);
            Assert.False(partial.ContainsKey("WorkOrderLabor"));

            // Run again into the same organization: it ends exactly as one clean run into another.
            await ImportAsync(source, options, stopped, batchSize: 50);
            var clean = await TenantAsync(options);
            await ImportAsync(source, options, clean);

            Assert.Equal(await CountsAsync(options, clean), await CountsAsync(options, stopped));
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    [SkippableFact]
    public async Task Rerun_with_the_same_backup_adds_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            var tenantId = await TenantAsync(options);
            var first = await ImportAsync(source, options, tenantId);
            var before = await CountsAsync(options, tenantId);
            var again = await ImportAsync(source, options, tenantId);
            var after = await CountsAsync(options, tenantId);

            // The second run added only its own activity line.
            Assert.Equal(before["AuditEntry"] + 1, after["AuditEntry"]);
            Assert.Equal(before.Where(t => t.Key != "AuditEntry"), after.Where(t => t.Key != "AuditEntry"));
            // Its report counts updates only: the details that were already there are neither created nor updated.
            Assert.All(again.Counts, c => Assert.True(c.Value.Created == 0, $"{c.Key}: {c.Value.Created} created"));
            Assert.Equal(first.Counts["Work order"].Created, again.Counts["Work order"].Updated);
            Assert.DoesNotContain("Labour entry", again.Counts.Keys);
            Assert.DoesNotContain("Assignee", again.Counts.Keys);
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    [SkippableFact]
    public async Task One_activity_line_per_import()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var tenantId = await TenantAsync(options);
        var started = DateTimeOffset.UtcNow;
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await ImportAsync(source, options, tenantId);
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }

        // The entries the import wrote (the organization's own set-up wrote some before it, as a job).
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        var line = Assert.Single(await db.AuditEntries.Where(a => a.Source == "Import" || a.Timestamp >= started).ToListAsync());
        Assert.Equal(("ImportedFrom4CSQL", "Organization", tenantId, "Test import"), (line.Action, line.EntityType, line.EntityId, line.UserName));
        using var changes = JsonDocument.Parse(line.Changes!);
        Assert.Equal(120, changes.RootElement.GetProperty("counts").GetProperty("Asset").GetProperty("created").GetInt32());
        Assert.Equal("Test import", changes.RootElement.GetProperty("by").GetString());
        Assert.True(changes.RootElement.GetProperty("minutes").GetDouble() >= 0);
    }

    [SkippableFact]
    public async Task A_record_with_no_history_shows_imported_from_4csql()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var email = Addr("admin");
        var tenantId = await TenantAsync(options, email);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await ImportAsync(source, options, tenantId);
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
        var admin = fx.Client();
        await Ok(await admin.PostAsJsonAsync("/api/auth/login", new { email, password = AdminPassword, rememberMe = false }));
        var asset = await DbAsync(fx, db => db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == tenantId && a.AssetNumber == "A005")
            .Select(a => new { a.Id, a.CreatedAt }).SingleAsync());

        // The activity log filtered to the asset, and the asset's History tab: one line, "Imported from 4CSQL", when it was created.
        var row = Assert.Single((await Ok(await admin.GetAsync($"/api/activity?entityType=Asset&entityId={asset.Id}"))).GetProperty("items").EnumerateArray());
        Assert.Equal(("ImportedFrom4CSQL", "Import", "4CSQL"), (row.GetProperty("action").GetString(), row.GetProperty("source").GetString(), row.GetProperty("userName").GetString()));
        Assert.Equal(asset.CreatedAt, row.GetProperty("timestamp").GetDateTimeOffset());
        Assert.Equal(asset.Id, row.GetProperty("entityId").GetGuid());
        var history = Assert.Single((await Ok(await admin.GetAsync($"/api/audit?entityType=Asset&entityId={asset.Id}"))).EnumerateArray());
        Assert.Equal(("ImportedFrom4CSQL", "Import", "4CSQL"), (history.GetProperty("action").GetString(), history.GetProperty("source").GetString(), history.GetProperty("userName").GetString()));
        Assert.Equal(asset.CreatedAt, history.GetProperty("timestamp").GetDateTimeOffset());
        // Other filters that the line doesn't match leave the page empty.
        Assert.Empty((await Ok(await admin.GetAsync($"/api/activity?entityType=Asset&entityId={asset.Id}&source=Web"))).GetProperty("items").EnumerateArray());

        // Once the asset has history of its own, that is what shows.
        await DbAsync(fx, async db =>
        {
            db.AuditEntries.Add(new AuditEntry { TenantId = tenantId, EntityType = "Asset", EntityId = asset.Id, Action = "Updated", Timestamp = DateTimeOffset.UtcNow, Source = "Web", ChangeId = Guid.CreateVersion7() });
            return await db.SaveChangesAsync();
        });
        var own = Assert.Single((await Ok(await admin.GetAsync($"/api/activity?entityType=Asset&entityId={asset.Id}"))).GetProperty("items").EnumerateArray());
        Assert.Equal("Updated", own.GetProperty("action").GetString());
        Assert.Equal("Updated", Assert.Single((await Ok(await admin.GetAsync($"/api/audit?entityType=Asset&entityId={asset.Id}"))).EnumerateArray()).GetProperty("action").GetString());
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
        // Kinds are ordered the same on every machine, whatever its culture (ordinal), before and after the trip.
        Assert.Same(StringComparer.Ordinal, report.Counts.Comparer);
        Assert.Same(StringComparer.Ordinal, back.Counts.Comparer);
    }
}
