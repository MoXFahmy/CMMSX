using FourC.Cmms.Core.Data;
using FourC.Cmms.Migration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FourC.Cmms.Tests;

/// <summary>
/// The comparison every 4CSQL import and sync ends with (0.45.0 shadow sync): 4CSQL's count next to CMX's for twelve keys, and a stock check.
/// Each test imports the synthetic 4CSQL database, changes it, and syncs.
/// </summary>
public class LegacyComparisonTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static string Sql => Environment.GetEnvironmentVariable("CMMS_TEST_SQL")!;
    private static readonly LegacyImportOptions Sync = new("Sync", Mirror: true);

    private static readonly string[] Keys =
        ["sites", "locations", "assets", "people", "requests", "workOrders", "openWorkOrders", "pmSchedules", "parts", "stockOnHand", "suppliers", "purchaseOrders"];

    private static DbContextOptions<CmmsDbContext> Options(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();

    private static LegacyComparisonRow Row(LegacyReport report, string key) => report.Comparison.Single(r => r.Key == key);

    private static int Created(LegacyReport report, string kind) => report.Counts.GetValueOrDefault(kind)?.Created ?? 0;

    /// <summary>A 4CSQL row of each kind the importer keys by a number, with no number (R18: such a row can make no record, so it is not counted).</summary>
    private const string KeylessRows =
        "INSERT INTO assets (AssetNumber, AssetDescription, DowntimeCostPerHour) VALUES (N'', N'An asset with no number', 0);" +
        "INSERT INTO employees (EmployeeNO, FirstName) VALUES (N'', N'An employee with no number');" +
        "INSERT INTO worequest (RequestNo, ProblemDesc) VALUES (N'', N'A request with no number');" +
        "INSERT INTO workorders (WorkorderNo, ProblemDescription) VALUES (N'', N'A work order with no number');";

    [SkippableFact]
    public async Task An_unchanged_source_matches_everywhere()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await LegacyKit.ExecAsync(source, KeylessRows);
            var first = await LegacyKit.ImportAsync(source, options, tenantId);
            var sync = await LegacyKit.ImportAsync(source, options, tenantId, Sync);

            Assert.True(sync.Mirror);
            Assert.Empty(sync.Held);
            // The synthetic database's stored balances agree with its ledger, so every key matches, stock included.
            foreach (var report in new[] { first, sync })
            {
                Assert.Equal(Keys, report.Comparison.Select(r => r.Key));
                Assert.All(report.Comparison, r => Assert.True(r.Matches, $"{r.Key}: 4CSQL {r.Source}, CMX {r.Cmx}"));
                Assert.Equal(120m, Row(report, "assets").Source); // not 121: the row with no number is not counted (R18)
                Assert.Equal(300m, Row(report, "workOrders").Source);
                Assert.Equal(80m, Row(report, "parts").Source);
                // Time and meter schedules, a round split by site as its parts: what the first import made, not the keys the run saw.
                Assert.Equal(Created(first, "PM schedule"), (int)Row(report, "pmSchedules").Source);
                Assert.True(Row(report, "pmSchedules").Source > 0);
                Assert.True(Row(report, "openWorkOrders").Source > 0);
                Assert.True(Row(report, "stockOnHand").Source > 0);
                Assert.Empty(report.StockDiffs);
                Assert.Equal(0, report.StockDiffCount);
            }
            // The keyless rows are not counted for people, requests and work orders either (150 requests, as the synthetic database holds).
            Assert.Equal(Row(sync, "requests").Cmx, Row(sync, "requests").Source);
            Assert.Equal(150m, Row(sync, "requests").Source);
            Assert.Equal(Row(sync, "people").Cmx, Row(sync, "people").Source);
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    [SkippableFact]
    public async Task A_held_removal_shows_as_a_difference()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            var first = await LegacyKit.ImportAsync(source, options, tenantId);
            var before = Created(first, "Work request");
            Assert.Equal(150, before);

            // 4CSQL returns no request at all: the guard holds the removal ("empty"), so CMX keeps all of them.
            await LegacyKit.ExecAsync(source, "DELETE FROM worequest;");
            var report = await LegacyKit.ImportAsync(source, options, tenantId, Sync);

            Assert.Contains(new LegacyHeld("Work request", 150, "empty"), report.Held);
            var requests = Row(report, "requests");
            Assert.Equal((0m, (decimal)before, false), (requests.Source, requests.Cmx, requests.Matches));
            Assert.All(report.Comparison.Where(r => r.Key != "requests"), r => Assert.True(r.Matches, $"{r.Key}: 4CSQL {r.Source}, CMX {r.Cmx}"));
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    [SkippableFact]
    public async Task A_stored_balance_that_disagrees_is_listed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            var first = await LegacyKit.ImportAsync(source, options, tenantId);
            var agreed = Row(first, "stockOnHand");
            Assert.True(agreed.Matches); // P001's stored balance agrees with its ledger before the change

            await LegacyKit.ExecAsync(source, "UPDATE stockcode SET StockBalance = StockBalance + 5 WHERE StockNo = N'P001';");
            var report = await LegacyKit.ImportAsync(source, options, tenantId, Sync);

            var stock = Row(report, "stockOnHand");
            Assert.False(stock.Matches);
            Assert.Equal(agreed.Source + 5, stock.Source);
            Assert.Equal(agreed.Cmx, stock.Cmx);
            var diff = Assert.Single(report.StockDiffs);
            Assert.Equal("P001", diff.Part);
            Assert.Equal(5m, diff.Stored - diff.Cmx);
            Assert.Equal(diff.Cmx, diff.Ledger);
            Assert.Equal(1, report.StockDiffCount);
            Assert.All(report.Comparison.Where(r => r.Key != "stockOnHand"), r => Assert.True(r.Matches, $"{r.Key}: 4CSQL {r.Source}, CMX {r.Cmx}"));
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    [SkippableFact]
    public async Task The_listed_parts_are_the_fifty_that_differ_most()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await LegacyKit.ImportAsync(source, options, tenantId);
            // Every part's stored balance is off, P001 by 1 up to P080 by 80.
            await LegacyKit.ExecAsync(source, "UPDATE stockcode SET StockBalance = StockBalance + CAST(SUBSTRING(StockNo, 2, 3) AS int);");
            var report = await LegacyKit.ImportAsync(source, options, tenantId);

            Assert.Equal(80, report.StockDiffCount);
            Assert.Equal(50, report.StockDiffs.Count);
            Assert.Equal(Enumerable.Range(0, 50).Select(i => $"P{80 - i:000}"), report.StockDiffs.Select(d => d.Part));
            Assert.Equal(Enumerable.Range(0, 50).Select(i => (decimal)(80 - i)), report.StockDiffs.Select(d => d.Stored - d.Cmx));
            Assert.All(report.StockDiffs, d => Assert.Equal(d.Cmx, d.Ledger));
            Assert.False(Row(report, "stockOnHand").Matches);
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }
}
