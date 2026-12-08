using System.Data.Common;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Work;
using FourC.Cmms.Migration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace FourC.Cmms.Tests;

/// <summary>
/// Mirror mode (0.45.0 shadow sync): a work order's details follow 4CSQL. Keyed details (labour, job tasks, step results, status changes) are
/// updated in place and removed when 4CSQL drops them; the keyless ones (assignees, direct costs, the notes comment, a round's assets) are
/// matched through their work order and the surplus is removed. Each test imports the synthetic 4CSQL database (W0001-W0100 have details),
/// changes it, and syncs.
/// </summary>
public class MirrorWorkTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static string Sql => Environment.GetEnvironmentVariable("CMMS_TEST_SQL")!;
    private static readonly LegacyImportOptions Sync = new("Sync", Mirror: true);
    private const string NotesAuthor = "4CSQL notes";

    private static DbContextOptions<CmmsDbContext> Options(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();

    private static LegacyCount Count(LegacyReport report, string kind) => report.Counts.GetValueOrDefault(kind) ?? new LegacyCount(0, 0);

    /// <summary>
    /// One change of each detail kind: labour 1's hours change and labour 7 goes; job task 1 is reworded and job task 4 goes; status row S5
    /// (W0003's first) goes, so S6 now starts W0003's history; W0002's notes change; W0003 is assigned to E1 and E2 instead of E3; the direct
    /// cost of W0004 is three seal kits instead of one; W0005 gets a second direct cost.
    /// </summary>
    private const string Changes =
        "UPDATE workorderlabor SET SalaryHours = 3, TotHour = 3.5, TotCost = 175 WHERE WorkorderLaborID = 1; DELETE FROM workorderlabor WHERE WorkorderLaborID = 7;" +
        "UPDATE jobtask SET Details = N'Isolate and lock out the pump' WHERE AutoId = 1; DELETE FROM jobtask WHERE AutoId = 4;" +
        "DELETE FROM WOStatusAudit WHERE ID = N'S5';" +
        "UPDATE workorders SET Notes = N'Checked twice by the shift lead' WHERE WorkorderNo = N'W0002';" +
        "DELETE FROM assigntoworkorder WHERE WorkorderNo = N'W0003'; INSERT INTO assigntoworkorder VALUES (N'E1', N'W0003'), (N'E2', N'W0003');" +
        "UPDATE direct SET Qty = 3 WHERE DirectID = 4;" +
        "INSERT INTO direct VALUES (1001, N'Gasket', '2024-01-06', N'PR-1001', N'W0005', 2, 15, N'Local supplier', N'INV-1001');";

    /// <summary>
    /// Imports the synthetic 4CSQL database into a new organization, lets <paramref name="inCmx"/> change CMX, applies <paramref name="change"/>
    /// to 4CSQL and syncs (through <paramref name="syncOptions"/> when given). The synthetic database is dropped before the checks.
    /// </summary>
    private async Task<(LegacyReport Report, Guid TenantId)> SyncAfterAsync(DbContextOptions<CmmsDbContext> options, string change,
        Func<CmmsDbContext, Guid, Task>? inCmx = null, DbContextOptions<CmmsDbContext>? syncOptions = null)
    {
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await LegacyKit.ImportAsync(source, options, tenantId);
            if (inCmx is not null)
            {
                await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
                await inCmx(db, tenantId);
            }
            await LegacyKit.ExecAsync(source, change);
            var report = await LegacyKit.ImportAsync(source, syncOptions ?? options, tenantId, Sync);
            Assert.True(report.Mirror);
            return (report, tenantId);
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    private static async Task<Guid> WoAsync(CmmsDbContext db, Guid tenantId, string number) =>
        await db.WorkOrders.IgnoreQueryFilters().Where(w => w.TenantId == tenantId && w.Number == number).Select(w => w.Id).SingleAsync();

    /// <summary>The direct costs of a work order that came from 4CSQL: no person and no tool checkout made them.</summary>
    private static IQueryable<WorkOrderCost> DirectCosts(CmmsDbContext db, Guid workOrderId) =>
        db.WorkOrderCosts.IgnoreQueryFilters().Where(c => c.WorkOrderId == workOrderId && c.CreatedById == null && c.ToolCheckoutId == null);

    private static async Task<List<string>> AssigneeCodesAsync(CmmsDbContext db, Guid workOrderId) =>
        await (from a in db.WorkOrderAssignees.IgnoreQueryFilters() join e in db.Employees.IgnoreQueryFilters() on a.EmployeeId equals e.Id
               where a.WorkOrderId == workOrderId orderby e.Code select e.Code).ToListAsync();

    private static async Task<List<string>> RoundAssetsAsync(CmmsDbContext db, Guid workOrderId) =>
        await (from a in db.WorkOrderAssets.IgnoreQueryFilters() join s in db.Assets.IgnoreQueryFilters() on a.AssetId equals s.Id
               where a.WorkOrderId == workOrderId orderby a.Sequence select s.AssetNumber).ToListAsync();

    [SkippableFact]
    public async Task Details_follow_4CSQL()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);

        var (report, tenantId) = await SyncAfterAsync(options, Changes);

        Assert.Empty(report.Held);
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        // Labour: 3 normal hours now, at the same legacy rate; labour 7 is gone.
        var labour = await db.WorkOrderLabor.IgnoreQueryFilters().Where(l => l.TenantId == tenantId && l.LegacyRef != null).ToDictionaryAsync(l => l.LegacyRef!);
        Assert.Equal((3m, 0.5m, 50m), (labour["labor:1"].Hours, labour["labor:1"].OvertimeHours, labour["labor:1"].Rate));
        Assert.DoesNotContain("labor:7", labour.Keys);
        Assert.Equal(99, labour.Count);
        // Job tasks: task 1 reworded, task 4 gone.
        var tasks = await db.WorkOrderTasks.IgnoreQueryFilters().Where(t => t.TenantId == tenantId && t.LegacyRef!.StartsWith("jobtask:")).ToDictionaryAsync(t => t.LegacyRef!);
        Assert.Equal("Isolate and lock out the pump", tasks["jobtask:1"].Description);
        Assert.DoesNotContain("jobtask:4", tasks.Keys);
        Assert.Equal(199, tasks.Count);
        // Status history: S5 gone, and S6 now opens W0003's history.
        var changes = await db.WorkOrderStatusChanges.IgnoreQueryFilters().Where(s => s.TenantId == tenantId && s.LegacyRef != null).ToDictionaryAsync(s => s.LegacyRef!);
        Assert.DoesNotContain("woaudit:S5", changes.Keys);
        Assert.Equal(((WorkOrderStatus?)null, WorkOrderStatus.Closed), (changes["woaudit:S6"].FromStatus, changes["woaudit:S6"].ToStatus));
        // W0002's notes: one comment, the new text.
        var w2 = await WoAsync(db, tenantId, "W0002");
        var notes = Assert.Single(await db.WorkOrderComments.IgnoreQueryFilters().Where(c => c.WorkOrderId == w2 && c.UserName == NotesAuthor).ToListAsync());
        Assert.Equal("Checked twice by the shift lead", notes.Body);
        // W0003's assignees match 4CSQL's.
        Assert.Equal(["E1", "E2"], await AssigneeCodesAsync(db, await WoAsync(db, tenantId, "W0003")));
        // W0004's direct costs are 4CSQL's set: three seal kits at 40.
        var w4Costs = await DirectCosts(db, await WoAsync(db, tenantId, "W0004")).ToListAsync();
        var w4 = Assert.Single(w4Costs);
        Assert.Equal(("Seal kit", 3m, 40m, 120m), (w4.Description, w4.Quantity, w4.UnitCost, w4.Quantity * w4.UnitCost));
        // W0005 had a cost already; its new one arrives too.
        var w5Costs = await DirectCosts(db, await WoAsync(db, tenantId, "W0005")).OrderBy(c => c.Description).ToListAsync();
        Assert.Equal([("Gasket", 30m), ("Seal kit", 40m)], w5Costs.Select(c => (c.Description, c.Quantity * c.UnitCost)));

        // Counted once each, and nothing unchanged is counted as updated.
        Assert.Equal(new LegacyCount(0, 1, 1), Count(report, "Labour entry"));
        Assert.Equal(new LegacyCount(0, 1, 1), Count(report, "Task"));
        Assert.Equal(new LegacyCount(0, 1, 1), Count(report, "Status change"));
        Assert.Equal(new LegacyCount(0, 1, 0), Count(report, "Notes"));
        Assert.Equal(new LegacyCount(2, 0, 1), Count(report, "Assignee"));
        Assert.Equal(new LegacyCount(2, 0, 1), Count(report, "Direct cost"));
        Assert.Equal(new LegacyCount(0, 0, 0), Count(report, "Step result"));
        Assert.Equal(0, Count(report, "Round asset").Removed);
        Assert.Equal(0, Count(report, "Round work order").Updated);
    }

    [SkippableFact]
    public async Task A_cost_made_in_CMX_stays()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        Guid userCost = default, toolCost = default, cmxCost = default, cmxWo = default;

        var (report, tenantId) = await SyncAfterAsync(options, Changes, async (db, tid) =>
        {
            // On W0004: a cost a person added and a tool charge. And a work order made in CMX, with a cost no person added and an assignee.
            var w4 = await WoAsync(db, tid, "W0004");
            var userId = await db.Users.IgnoreQueryFilters().Where(u => u.TenantId == tid).Select(u => u.Id).FirstAsync();
            var byPerson = new WorkOrderCost { WorkOrderId = w4, Description = "Seal kit", Quantity = 1, UnitCost = 40, CreatedById = userId };
            var byTool = new WorkOrderCost { WorkOrderId = w4, Description = "Seal kit", Quantity = 1, UnitCost = 40, ToolCheckoutId = Guid.CreateVersion7() };
            var site = await db.Sites.SingleAsync(s => s.LegacyRef == "site:S1");
            var wo = new WorkOrder { Number = "CMX-0001", Title = "Made in CMX", SiteId = site.Id };
            var e1 = await db.Employees.SingleAsync(e => e.Code == "E1");
            var cost = new WorkOrderCost { WorkOrderId = wo.Id, Description = "Hired crane", Quantity = 1, UnitCost = 900 };
            db.WorkOrderCosts.AddRange(byPerson, byTool, cost);
            db.WorkOrders.Add(wo);
            db.WorkOrderAssignees.Add(new WorkOrderAssignee { WorkOrderId = wo.Id, EmployeeId = e1.Id });
            await db.SaveChangesAsync();
            (userCost, toolCost, cmxCost, cmxWo) = (byPerson.Id, byTool.Id, cost.Id, wo.Id);
        });

        Assert.Empty(report.Held);
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        var w4 = await WoAsync(db, tenantId, "W0004");
        var costs = await db.WorkOrderCosts.IgnoreQueryFilters().Where(c => c.WorkOrderId == w4).ToListAsync();
        // The person's cost and the tool charge stay as they were; the 4CSQL cost became three seal kits.
        Assert.Contains(costs, c => c.Id == userCost && c.Quantity == 1);
        Assert.Contains(costs, c => c.Id == toolCost && c.Quantity == 1);
        var direct = Assert.Single(costs, c => c.CreatedById == null && c.ToolCheckoutId == null);
        Assert.Equal((3m, 40m), (direct.Quantity, direct.UnitCost));
        Assert.Equal(3, costs.Count);
        // The work order made in CMX keeps its cost and its assignee.
        Assert.True(await db.WorkOrderCosts.IgnoreQueryFilters().AnyAsync(c => c.Id == cmxCost));
        Assert.Equal(["E1"], await AssigneeCodesAsync(db, cmxWo));
        Assert.Equal(1, Count(report, "Direct cost").Removed);
    }

    [SkippableFact]
    public async Task Details_of_a_deleted_work_order_go_with_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);

        var (report, tenantId) = await SyncAfterAsync(options,
            "DELETE FROM workorders WHERE WorkorderNo = N'W0006'; DELETE FROM assigntoworkorder WHERE WorkorderNo = N'W0006';" +
            "DELETE FROM workorderlabor WHERE WorkorderNo = N'W0006'; DELETE FROM direct WHERE WONo = N'W0006'; DELETE FROM jobtask WHERE WoNo = N'W0006';" +
            "DELETE FROM WOStatusAudit WHERE WONo = N'W0006';");

        Assert.Empty(report.Held);
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        var w6 = await db.WorkOrders.IgnoreQueryFilters().SingleAsync(w => w.TenantId == tenantId && w.Number == "W0006");
        Assert.True(w6.IsDeleted);
        Assert.False(await db.WorkOrderLabor.IgnoreQueryFilters().AnyAsync(l => l.WorkOrderId == w6.Id));
        Assert.False(await db.WorkOrderCosts.IgnoreQueryFilters().AnyAsync(c => c.WorkOrderId == w6.Id));
        Assert.False(await db.WorkOrderComments.IgnoreQueryFilters().AnyAsync(c => c.WorkOrderId == w6.Id));
        Assert.False(await db.WorkOrderAssignees.IgnoreQueryFilters().AnyAsync(a => a.WorkOrderId == w6.Id));
        Assert.False(await db.WorkOrderTasks.IgnoreQueryFilters().AnyAsync(t => t.WorkOrderId == w6.Id));
        Assert.False(await db.WorkOrderStatusChanges.IgnoreQueryFilters().AnyAsync(s => s.WorkOrderId == w6.Id));
        Assert.Equal([1, 1, 1, 1, 1, 2, 2], new[] { "Work order", "Labour entry", "Direct cost", "Notes", "Assignee", "Task", "Status change" }.Select(k => Count(report, k).Removed));
        // Its neighbour keeps everything.
        var w7 = await WoAsync(db, tenantId, "W0007");
        Assert.True(await db.WorkOrderComments.IgnoreQueryFilters().AnyAsync(c => c.WorkOrderId == w7 && c.UserName == NotesAuthor));
        Assert.Single(await DirectCosts(db, w7).ToListAsync());
    }

    [SkippableFact]
    public async Task Step_results_and_round_assets_follow()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);

        // Step 1 has a new reading and step 2 goes (W0221, A001). W0222 no longer records A062 (steps 7 and 8 go), but it is closed, so it
        // keeps both its assets (R14). The round's list loses A002, so W0223, which is in progress, has no steps and covers the list of its site
        // (S1), keeps only A001.
        var (report, tenantId) = await SyncAfterAsync(options,
            "UPDATE workorderelements SET readings = N'5.1' WHERE Woelementid = 1; DELETE FROM workorderelements WHERE Woelementid IN (2, 7, 8);" +
            "DELETE FROM PMScheduleAssets WHERE PMNo = N'PM10' AND AssetNo = N'A002';");

        Assert.Empty(report.Held);
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        var steps = await db.WorkOrderTasks.IgnoreQueryFilters().Where(t => t.TenantId == tenantId && t.LegacyRef!.StartsWith("step:")).ToDictionaryAsync(t => t.LegacyRef!);
        Assert.Equal("5.1", steps["step:1"].Reading);
        Assert.Equal(["step:1", "step:10", "step:3", "step:4", "step:5", "step:6", "step:9"], steps.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["A001", "A002"], await RoundAssetsAsync(db, await WoAsync(db, tenantId, "W0221")));
        Assert.Equal(["A061", "A062"], await RoundAssetsAsync(db, await WoAsync(db, tenantId, "W0222")));
        Assert.Equal(["A001"], await RoundAssetsAsync(db, await WoAsync(db, tenantId, "W0223")));
        Assert.Equal(new LegacyCount(0, 1, 3), Count(report, "Step result"));
        Assert.Equal(1, Count(report, "Round asset").Removed); // W0223's A002 (A001 keeps its place, so nothing is re-ordered or added)
        Assert.Equal(new LegacyCount(0, 0), Count(report, "Round work order"));
    }

    /// <summary>
    /// R14: a closed round work order keeps the assets it covered when its schedule's list changes. W0223 is closed in 4CSQL, and the round's
    /// list loses A002 and gains A003: W0223 still covers A001 and A002, and nothing of it is added or removed.
    /// </summary>
    [SkippableFact]
    public async Task A_closed_round_keeps_its_assets()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);

        var (report, tenantId) = await SyncAfterAsync(options,
            "UPDATE workorders SET WorkStatus = 4 WHERE WorkorderNo = N'W0223';" +
            "DELETE FROM PMScheduleAssets WHERE PMNo = N'PM10' AND AssetNo = N'A002'; INSERT INTO PMScheduleAssets VALUES (N'PM10', 5, N'A003');");

        Assert.Empty(report.Held);
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        var w223 = await db.WorkOrders.IgnoreQueryFilters().SingleAsync(w => w.TenantId == tenantId && w.Number == "W0223");
        Assert.Equal(WorkOrderStatus.Closed, w223.Status);
        Assert.Equal(["A001", "A002"], await RoundAssetsAsync(db, w223.Id));
        Assert.Equal(0, Count(report, "Round asset").Removed);
        Assert.Equal(new LegacyCount(0, 0), Count(report, "Round work order"));
    }

    /// <summary>
    /// R15: a kind the guard holds gets neither its additions nor its removals. Every 4CSQL direct cost now has another price, so every
    /// imported cost mismatches: removing them all is too many, and CMX's costs stay exactly as they were, with no doubled rows.
    /// </summary>
    [SkippableFact]
    public async Task A_held_kind_adds_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        List<(Guid, Guid, decimal, decimal)> before = [];

        var (report, tenantId) = await SyncAfterAsync(options, "UPDATE direct SET Price = 41;", async (db, tid) =>
            before = (await db.WorkOrderCosts.IgnoreQueryFilters().Where(c => c.TenantId == tid).OrderBy(c => c.Id).ToListAsync())
                .Select(c => (c.Id, c.WorkOrderId, c.Quantity, c.UnitCost)).ToList());

        Assert.Contains(new LegacyHeld("Direct cost", 100, "tooMany"), report.Held);
        Assert.Equal(new LegacyCount(0, 0, 0), Count(report, "Direct cost"));
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        var after = (await db.WorkOrderCosts.IgnoreQueryFilters().Where(c => c.TenantId == tenantId).OrderBy(c => c.Id).ToListAsync())
            .Select(c => (c.Id, c.WorkOrderId, c.Quantity, c.UnitCost)).ToList();
        Assert.Equal(100, before.Count);
        Assert.Equal(before, after);
    }

    /// <summary>
    /// A quantity with more decimals than CMX keeps (decimal(18,3)) is compared as CMX stored it: after the sync that brings it, the next sync
    /// neither adds nor removes the cost.
    /// </summary>
    [SkippableFact]
    public async Task A_quantity_with_four_decimals_settles()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        LegacyReport first, second;
        try
        {
            await LegacyKit.ImportAsync(source, options, tenantId);
            await LegacyKit.ExecAsync(source, "UPDATE direct SET Qty = 1.2345 WHERE DirectID = 4;");
            first = await LegacyKit.ImportAsync(source, options, tenantId, Sync);
            second = await LegacyKit.ImportAsync(source, options, tenantId, Sync);
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }

        Assert.Equal(new LegacyCount(1, 0, 1), Count(first, "Direct cost"));
        Assert.Empty(second.Held);
        Assert.Equal(new LegacyCount(0, 0, 0), Count(second, "Direct cost"));
    }

    /// <summary>
    /// Steps not read at all (R7): a 4CSQL database without <c>workorderelements</c> holds the step results back as a skipped table, and the
    /// round work orders keep their assets.
    /// </summary>
    [SkippableFact]
    public async Task Step_results_stay_when_the_steps_are_not_read()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);

        var (report, tenantId) = await SyncAfterAsync(options, "DROP TABLE workorderelements;");

        Assert.Contains(new LegacyHeld("Step result", 10, "skipped"), report.Held);
        Assert.Equal(0, Count(report, "Step result").Removed);
        Assert.Equal(0, Count(report, "Round asset").Removed);
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        Assert.Equal(10, await db.WorkOrderTasks.IgnoreQueryFilters().CountAsync(t => t.TenantId == tenantId && t.LegacyRef!.StartsWith("step:")));
        Assert.Equal(["A001", "A002"], await RoundAssetsAsync(db, await WoAsync(db, tenantId, "W0221")));
    }

    /// <summary>What a phone or an offline copy sees of a work order or a request: its version, its change time and its due time.</summary>
    private record DueState(string Number, string Version, DateTimeOffset? UpdatedAt, DateTimeOffset? DueAt);

    private static async Task<Dictionary<string, DueState>> DueStatesAsync(CmmsDbContext db, Guid tenantId)
    {
        var orders = await db.WorkOrders.IgnoreQueryFilters().Where(w => w.TenantId == tenantId).ToListAsync();
        var requests = await db.WorkRequests.IgnoreQueryFilters().Where(r => r.TenantId == tenantId).ToListAsync();
        return orders.Select(w => new DueState("wo:" + w.Number, Convert.ToHexString(w.RowVersion), w.UpdatedAt, w.DueAt))
            .Concat(requests.Select(r => new DueState("wr:" + r.Number, Convert.ToHexString(r.RowVersion), r.UpdatedAt, r.DueAt)))
            .ToDictionary(x => x.Number);
    }

    /// <summary>
    /// RD-F2: a sync with nothing changed in 4CSQL changes nothing in CMX. A work order with a due date and a request with a required date keep
    /// their row version, change time and due time (they were once cleared and given back by the backfill on every sync, which made 52,000 work
    /// orders look changed on a phone every night).
    /// </summary>
    [SkippableFact]
    public async Task A_sync_with_nothing_changed_leaves_due_work_alone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);

        Dictionary<string, DueState>? before = null;
        var (report, tenantId) = await SyncAfterAsync(options, "SELECT 1;", async (db, id) => before = await DueStatesAsync(db, id));

        Assert.Empty(report.Held);
        await using var check = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        var after = await DueStatesAsync(check, tenantId);
        Assert.NotNull(before);
        Assert.NotNull(before["wo:W0001"].DueAt); // the import's backfill gave it its due time
        Assert.NotNull(before["wr:R0001"].DueAt);
        Assert.Equal(before.Count, after.Count);
        Assert.All(before.Values, b => Assert.Equal(b, after[b.Number]));
    }

    /// <summary>RD-F2: when 4CSQL moves a due date, the work order (and the request) gets the new day's due time after the backfill, and its neighbour is left alone.</summary>
    [SkippableFact]
    public async Task A_moved_due_date_gets_its_new_due_time()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);

        Dictionary<string, DueState>? before = null;
        var (report, tenantId) = await SyncAfterAsync(options,
            "UPDATE workorders SET DateRequired = '2030-05-17' WHERE WorkorderNo = N'W0001'; UPDATE worequest SET RequiredDate = '2030-06-21' WHERE RequestNo = N'R0001';",
            async (db, id) => before = await DueStatesAsync(db, id));

        Assert.Empty(report.Held);
        await using var check = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        var after = await DueStatesAsync(check, tenantId);
        Assert.NotNull(before);
        Assert.NotEqual(before["wo:W0001"].DueAt, after["wo:W0001"].DueAt);
        var wo = await check.WorkOrders.IgnoreQueryFilters().SingleAsync(w => w.TenantId == tenantId && w.Number == "W0001");
        Assert.Equal(new DateOnly(2030, 5, 17), wo.DueDate);
        Assert.Equal(new DateOnly(2030, 5, 17), DateOnly.FromDateTime(wo.DueAt!.Value.UtcDateTime));
        var wr = await check.WorkRequests.IgnoreQueryFilters().SingleAsync(r => r.TenantId == tenantId && r.Number == "R0001");
        Assert.Equal(new DateOnly(2030, 6, 21), DateOnly.FromDateTime(wr.DueAt!.Value.UtcDateTime));
        Assert.Equal(before["wo:W0002"], after["wo:W0002"]);
        Assert.Equal(before["wr:R0002"], after["wr:R0002"]);
    }

    /// <summary>
    /// Per-record cost (0.40.0 lesson): mirroring the details scans the change tracker only when a batch is saved, never per work order. Every
    /// save scans it twice (the context's stamping loop reads the entries, then EF's own save), so a sync may scan at most twice per save,
    /// plus a few.
    /// </summary>
    [SkippableFact]
    public async Task Mirror_details_cost_one_scan_per_batch()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        const int ScansPerSave = 2;
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var scans = new ScanCounter();
        var counted = new DbContextOptionsBuilder<CmmsDbContext>(options).AddInterceptors(scans, scans.Saves).Options;

        var (report, _) = await SyncAfterAsync(options, Changes, syncOptions: counted);

        Assert.Equal(1, Count(report, "Direct cost").Removed); // the details were mirrored
        Assert.True(scans.Saves.Count > 0);
        Assert.True(scans.Detections <= ScansPerSave * scans.Saves.Count + 10, $"{scans.Detections} change-tracker scans for {scans.Saves.Count} saves");
    }

    /// <summary>Counts the DetectingAllChanges scans of every context that runs a command through these options.</summary>
    private sealed class ScanCounter : DbCommandInterceptor
    {
        private readonly HashSet<DbContext> _contexts = [];
        public int Detections { get; private set; }
        public SaveCounter Saves { get; } = new();

        public override InterceptionResult<DbCommand> CommandCreating(CommandCorrelatedEventData eventData, InterceptionResult<DbCommand> result)
        {
            if (eventData.Context is { } context && _contexts.Add(context)) context.ChangeTracker.DetectingAllChanges += (_, _) => Detections++;
            return base.CommandCreating(eventData, result);
        }
    }

    /// <summary>Counts saves (without reading the change tracker, which would scan it).</summary>
    private sealed class SaveCounter : SaveChangesInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            Count++;
            return base.SavingChangesAsync(eventData, result, ct);
        }
    }
}
