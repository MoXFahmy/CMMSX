using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Purchasing;
using FourC.Cmms.Migration;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FourC.Cmms.Tests;

/// <summary>
/// Mirror mode (0.45.0 shadow sync): PM, the stock ledger and purchasing follow 4CSQL. PM schedules take 4CSQL's dates, counters and timing
/// and go when 4CSQL deletes them; a PM task's steps are matched with 4CSQL's by sequence and keep what only CMX holds. Ledger rows follow
/// 4CSQL's quantities and go with it, and every store level's balance is its ledger total again afterwards. Purchase order lines (matched by
/// part, not by number), the supplier catalogue (4CSQL's suppliers only) and store levels follow too. Each test imports the synthetic 4CSQL
/// database (after <c>setup</c>, when given), changes it, and syncs.
/// </summary>
public class MirrorStockTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static string Sql => Environment.GetEnvironmentVariable("CMMS_TEST_SQL")!;
    private static readonly LegacyImportOptions Sync = new("Sync", Mirror: true);

    /// <summary>4CSQL's stored balances worked out again from its ledger, as the synthetic database sets them.</summary>
    private const string Rebalance =
        "UPDATE s SET StockBalance = ISNULL((SELECT SUM(QtyRec) FROM receive r WHERE r.Stockcode = s.StockNo), 0)" +
        " - ISNULL((SELECT SUM(QtyIssue) FROM issue i WHERE i.StockNo = s.StockNo), 0)" +
        " + ISNULL((SELECT SUM(Qty) FROM [return] t WHERE t.StockNo = s.StockNo), 0)" +
        " + ISNULL((SELECT SUM(QtyAdj) FROM adjustment a WHERE a.StockNo = s.StockNo), 0) FROM stockcode s;";

    private static DbContextOptions<CmmsDbContext> Options(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();

    private static LegacyCount Count(LegacyReport report, string kind) => report.Counts.GetValueOrDefault(kind) ?? new LegacyCount(0, 0);

    /// <summary>
    /// Imports the synthetic 4CSQL database (after <paramref name="setup"/>, when given) into a new organization, lets
    /// <paramref name="inCmx"/> change CMX, applies <paramref name="change"/> to 4CSQL and syncs. <paramref name="inSource"/> runs after the
    /// sync, while 4CSQL is still there (to read it, or to sync again); the synthetic database is dropped before the checks.
    /// </summary>
    private static async Task<(LegacyReport Report, Guid TenantId)> SyncAfterAsync(DbContextOptions<CmmsDbContext> options, string? setup, string change,
        Func<string, Guid, Task>? inSource = null, Func<Guid, Task>? inCmx = null)
    {
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            if (setup is not null) await LegacyKit.ExecAsync(source, setup);
            await LegacyKit.ImportAsync(source, options, tenantId);
            if (inCmx is not null) await inCmx(tenantId);
            await LegacyKit.ExecAsync(source, change);
            var report = await LegacyKit.ImportAsync(source, options, tenantId, Sync);
            Assert.True(report.Mirror);
            if (inSource is not null) await inSource(source, tenantId);
            return (report, tenantId);
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    [SkippableFact]
    public async Task Pm_follows_4CSQL()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);

        // Before the sync CMX gives C1's last step an Arabic text, which 4CSQL does not have.
        var stepIds = new Dictionary<int, Guid>();
        var (report, tenantId) = await SyncAfterAsync(options, null,
            "UPDATE pmschedule SET NextDate = '2027-02-15', PMCounter = 11 WHERE PMNo = N'PM01';" +
            "UPDATE pmschedule SET Frequency = 2 WHERE PMNo = N'PM02';" +
            "DELETE FROM PMScheduleAssets WHERE PMNo = N'PM10'; DELETE FROM pmschedule WHERE PMNo = N'PM10';" +
            "DELETE FROM checklistelements WHERE ElementId = 2;",
            inCmx: async tenant =>
            {
                await using var cmx = new CmmsDbContext(options, new FixedTenantContext(tenant));
                var pump = await cmx.PmTasks.IgnoreQueryFilters().SingleAsync(t => t.TenantId == tenant && t.Code == "C1");
                var steps = await cmx.PmTaskSteps.IgnoreQueryFilters().Where(s => s.PmTaskId == pump.Id).ToListAsync();
                foreach (var s in steps) stepIds[s.Sequence] = s.Id;
                steps.Single(s => s.Sequence == 3).DescriptionAr = "سجل الضغط";
                await cmx.SaveChangesAsync();
            });

        Assert.Empty(report.Held);
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        var schedules = await db.PmSchedules.IgnoreQueryFilters().Where(s => s.TenantId == tenantId && s.LegacyRef != null).ToDictionaryAsync(s => s.LegacyRef!);
        // PM01 takes 4CSQL's next due date and counter: the due-date backfill after the PM pass leaves them alone.
        Assert.Equal((new DateOnly(2027, 2, 15), 11), (schedules["pm:PM01"].NextDueDate, schedules["pm:PM01"].GenerationCount));
        // PM02 now runs every 2 × 28 days.
        Assert.Equal((56, FrequencyUnit.Day), (schedules["pm:PM02"].Frequency, schedules["pm:PM02"].Unit));
        // PM10 (a round split by site) is removed, both parts of it; every other schedule stays.
        Assert.True(schedules["pm:PM10@S1"].IsDeleted);
        Assert.True(schedules["pm:PM10@S2"].IsDeleted);
        Assert.All(schedules.Values.Where(s => !s.LegacyRef!.StartsWith("pm:PM10")), s => Assert.False(s.IsDeleted));
        Assert.Equal(2, Count(report, "PM schedule").Removed);
        // C1 loses exactly the bearings step (sequence 2); the other two keep their sequence, their ids and, on the last, CMX's Arabic text.
        // C2's steps are left as they were.
        var tasks = await db.PmTasks.IgnoreQueryFilters().Where(t => t.TenantId == tenantId).ToDictionaryAsync(t => t.Code, t => t.Id);
        async Task<List<PmTaskStep>> StepsAsync(string code) =>
            await db.PmTaskSteps.IgnoreQueryFilters().Where(s => s.PmTaskId == tasks[code]).OrderBy(s => s.Sequence).ToListAsync();
        var c1 = await StepsAsync("C1");
        Assert.Equal([(1, "Check the seals"), (3, "Record the pressure")], c1.Select(s => (s.Sequence, s.Description)).ToList());
        Assert.Equal([stepIds[1], stepIds[3]], c1.Select(s => s.Id).ToList());
        Assert.Equal("سجل الضغط", c1[1].DescriptionAr);
        Assert.Equal([(1, "Measure the current"), (2, "Clean the fan")], (await StepsAsync("C2")).Select(s => (s.Sequence, s.Description)).ToList());
        Assert.Equal(new LegacyCount(0, 0, 1), Count(report, "PM step"));
        Assert.Equal(0, Count(report, "PM task").Removed);
    }

    [SkippableFact]
    public async Task The_ledger_and_balances_follow()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);

        // Receipt 5 (P005) is for 25 now, issue 7 (P007) goes, and receipt 80 goes: it was P080's only movement.
        var balances = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var (report, tenantId) = await SyncAfterAsync(options, null,
            "UPDATE receive SET QtyRec = 25 WHERE ReceiveID = 5; DELETE FROM issue WHERE IssueID = 7; DELETE FROM receive WHERE ReceiveID = 80;" + Rebalance,
            async (source, _) =>
            {
                await using var c = new SqlConnection(source);
                await c.OpenAsync();
                await using var cmd = new SqlCommand("SELECT StockNo, StockBalance FROM stockcode", c);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) balances[r.GetString(0)] = Math.Round((decimal)r.GetDouble(1), 3);
            });

        Assert.Empty(report.Held);
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        var ledger = await db.StockTransactions.IgnoreQueryFilters().Where(t => t.TenantId == tenantId && t.LegacyRef != null).ToDictionaryAsync(t => t.LegacyRef!);
        Assert.Equal(25m, ledger["rcv:5"].Quantity);
        Assert.DoesNotContain("iss:7", ledger.Keys);
        Assert.DoesNotContain("rcv:80", ledger.Keys);
        Assert.Equal(new LegacyCount(0, 1, 2), Count(report, "Stock movement"));

        // Every part's store levels add up to 4CSQL's balance, worked out from its remaining rows; P080 has nothing on hand.
        var onHand = (await (from l in db.StockLevels.IgnoreQueryFilters() join p in db.Parts.IgnoreQueryFilters() on l.PartId equals p.Id
                             where l.TenantId == tenantId select new { p.PartNumber, l.QuantityOnHand }).ToListAsync())
            .GroupBy(x => x.PartNumber).ToDictionary(g => g.Key, g => g.Sum(x => x.QuantityOnHand));
        Assert.Equal(80, balances.Count);
        foreach (var (part, balance) in balances) Assert.True(onHand.GetValueOrDefault(part) == balance, $"{part}: {onHand.GetValueOrDefault(part)} on hand, 4CSQL has {balance}.");
        Assert.Equal(0m, onHand["P080"]);
        Assert.Equal(balances["P005"], onHand["P005"]);
        // And each level holds its own ledger total (the balances were worked out again after the removals).
        var totals = (await db.StockTransactions.IgnoreQueryFilters().Where(t => t.TenantId == tenantId).GroupBy(t => new { t.PartId, t.StoreId })
            .Select(g => new { g.Key.PartId, g.Key.StoreId, Qty = g.Sum(t => t.Quantity) }).ToListAsync()).ToDictionary(x => (x.PartId, x.StoreId), x => x.Qty);
        foreach (var l in await db.StockLevels.IgnoreQueryFilters().Where(l => l.TenantId == tenantId).ToListAsync())
            Assert.Equal(totals.GetValueOrDefault((l.PartId, l.StoreId)), l.QuantityOnHand);
        // The balance check of the materials pass leaves out the rows the Remove stage removes: nothing differs.
        Assert.DoesNotContain(report.Warnings, w => w.Contains("4CSQL balance"));
    }

    [SkippableFact]
    public async Task Purchasing_follows()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);

        // PR1 gets a third line before the import, and PR2 (nothing received) is an order of its own. Each 4CSQL line has its own pr_id.
        // P081 is a part with a catalogue row (SUP2) and nothing else: no movement, level, order line or task part.
        const string setup =
            "INSERT INTO stockcode VALUES (N'P081', N'Gasket 81', N'EA', N'Seals', N'A', N'R81', 12.5, NULL, N'S2', 14, 12, 0, 2, 10, NULL, N'SKF'," +
            " NULL, NULL, 0, 1, 0, NULL); INSERT INTO stock_code_supplier VALUES (N'P081', N'SUP2');" +
            "INSERT INTO purchase_req_details VALUES (N'PRD3', N'PR1', N'P003', N'Bearing 623', 6, 9, 0, N'EA', NULL, 0, N'MS1');" +
            "INSERT INTO purchase_req_master VALUES (N'PR2', '2024-03-01', '2024-03-02', 1, 1, N'Sara Hany', N'Ahmed Ali', N'Main store', 0, 1, N'SUP2'," +
            " '2024-03-20', N'Spare seals', NULL, NULL, N'PO2', N'S1', NULL, 1, 0, 1, 1, 14, 0, 0, 0);" +
            "INSERT INTO purchase_req_details VALUES (N'PRD4', N'PR2', N'P004', N'Seal kit 4', 4, 8, 0, N'EA', NULL, 0, N'MS1');";
        // Before the sync CMX adds a supplier of its own (no 4CSQL ref) to P001's catalogue.
        var p003Line = Guid.Empty;
        LegacyReport? again = null;
        var (report, tenantId) = await SyncAfterAsync(options, setup,
            "UPDATE purchase_req_details SET qty = 12 WHERE pr_id = N'PRD1';" +
            "DELETE FROM purchase_req_details WHERE pr_id = N'PRD2';" +
            "DELETE FROM stock_code_supplier WHERE stock_no = N'P002';" +
            "DELETE FROM purchase_req_details WHERE po_req_no = N'PR2'; DELETE FROM purchase_req_master WHERE pr_no = N'PR2';" +
            "DELETE FROM stock_code_supplier WHERE stock_no = N'P081'; DELETE FROM stockcode WHERE StockNo = N'P081';",
            async (source, tenant) => again = await LegacyKit.ImportAsync(source, options, tenant, Sync),
            async tenant =>
            {
                await using var cmx = new CmmsDbContext(options, new FixedTenantContext(tenant));
                var p001 = await cmx.Parts.IgnoreQueryFilters().SingleAsync(p => p.TenantId == tenant && p.PartNumber == "P001");
                var own = new Supplier { TenantId = tenant, Code = "CMX1", Name = "Supplier made in CMX" };
                cmx.Suppliers.Add(own);
                cmx.SupplierParts.Add(new SupplierPart { TenantId = tenant, PartId = p001.Id, SupplierId = own.Id, PackName = "Box of 10", PackSize = 10, PackPrice = 100, Currency = "EGP" });
                var pr1 = await cmx.PurchaseOrders.IgnoreQueryFilters().Include(o => o.Lines).SingleAsync(o => o.TenantId == tenant && o.LegacyRef == "pr:PR1");
                p003Line = pr1.Lines.Single(l => l.LineNumber == 3).Id;
                await cmx.SaveChangesAsync();
            });

        Assert.Empty(report.Held);
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        var orders = await db.PurchaseOrders.IgnoreQueryFilters().Include(o => o.Lines).Where(o => o.TenantId == tenantId).ToDictionaryAsync(o => o.LegacyRef!);
        // PR1: the middle line (P002) is gone; line 1 is for 12 now; P003's line keeps its id, part and quantity and is line 2 now.
        var lines = orders["pr:PR1"].Lines.OrderBy(l => l.LineNumber).ToList();
        Assert.Equal([(1, "Bearing 621", 12m), (2, "Bearing 623", 6m)], lines.Select(l => (l.LineNumber, l.Description, l.Quantity)).ToList());
        Assert.Equal(p003Line, lines[1].Id);
        Assert.Equal(new LegacyCount(0, 2, 1), Count(report, "PO line"));
        // A second sync with nothing changed in 4CSQL changes no line.
        Assert.NotNull(again);
        Assert.Equal((0, 0, 0), (Count(again, "PO line").Created, Count(again, "PO line").Updated, Count(again, "PO line").Removed));
        // PR2 is removed; PR1 stays.
        Assert.True(orders["pr:PR2"].IsDeleted);
        Assert.False(orders["pr:PR1"].IsDeleted);
        Assert.Equal(1, Count(report, "Purchase order").Removed);
        // P081, deleted in 4CSQL, is removed (not held as in use): its catalogue row went first.
        var p081 = await db.Parts.IgnoreQueryFilters().SingleAsync(p => p.TenantId == tenantId && p.PartNumber == "P081");
        Assert.True(p081.IsDeleted);
        Assert.Equal(1, Count(report, "Part").Removed);
        Assert.False(await db.SupplierParts.IgnoreQueryFilters().AnyAsync(r => r.PartId == p081.Id && !r.IsDeleted));
        // The catalogue: P002's row with SUP2 goes, and P081's; P001's (stock_code_supplier) and P003's (its own supplier) stay, and so does
        // P001's row with the supplier CMX made.
        var catalogue = await (from r in db.SupplierParts.IgnoreQueryFilters()
                               join p in db.Parts.IgnoreQueryFilters() on r.PartId equals p.Id
                               join s in db.Suppliers.IgnoreQueryFilters() on r.SupplierId equals s.Id
                               where r.TenantId == tenantId && !r.IsDeleted orderby p.PartNumber, s.Code select p.PartNumber + "|" + s.Code).ToListAsync();
        Assert.Equal(["P001|CMX1", "P001|SUP1", "P003|SUP1"], catalogue);
        Assert.Equal(new LegacyCount(0, 0, 2), Count(report, "Catalogue row"));
    }

    [SkippableFact]
    public async Task Levels_follow()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);

        // P041 is given a level in the spares cage before the import (its only level row); the sync drops it and changes P010's re-order level.
        var (report, tenantId) = await SyncAfterAsync(options, "INSERT INTO stockcode_levels VALUES (N'P041', N'MS2', 8, 3, 1, NULL, 5);",
            "UPDATE stockcode_levels SET re_order_level = 7 WHERE stock_no = N'P010'; DELETE FROM stockcode_levels WHERE stock_no = N'P041';");

        Assert.Empty(report.Held);
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        var levels = await (from l in db.StockLevels.IgnoreQueryFilters()
                            join p in db.Parts.IgnoreQueryFilters() on l.PartId equals p.Id
                            join s in db.Stores.IgnoreQueryFilters() on l.StoreId equals s.Id
                            where l.TenantId == tenantId select new { Part = p.PartNumber, Store = s.Code, l.ReorderLevel, l.MinLevel, l.MaxLevel, l.LegacyRef }).ToListAsync();
        Assert.Equal(7m, levels.Single(l => l.LegacyRef == "level:P010:MS1").ReorderLevel);
        Assert.DoesNotContain(levels, l => l.Part == "P041" && l.Store == "MS2");
        Assert.DoesNotContain(levels, l => l.LegacyRef == "level:P041:MS2");
        // P041 keeps its level in the main store, where its stock is; with no level rows left it takes the part's own min and max.
        var main = Assert.Single(levels, l => l.Part == "P041" && l.Store == "MS1");
        Assert.Equal((2m, 2m, 10m), (main.MinLevel, main.ReorderLevel, main.MaxLevel));
        // Removed once; updated twice: P010's level and P041's main-store level.
        Assert.Equal(new LegacyCount(0, 2, 1), Count(report, "Stock level"));
    }
}
