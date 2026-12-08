using Dapper;
using FourC.Cmms.Migration;
using Microsoft.Data.SqlClient;
using static FourC.Cmms.Tests.LegacyKit;

namespace FourC.Cmms.Tests;

/// <summary>
/// The step-results read of 4CSQL (0.45.0, RD-F3): two phases (the order first, then the rows by primary key), so the wide columns are never
/// sorted on the client's server. What the importer sees must be what the one sorted query gave: grouped by work order, and inside a work order
/// by AssetSeqNo, SeqNo and Woelementid, empty values first.
/// </summary>
public class LegacyStepStreamTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static string Sql => Environment.GetEnvironmentVariable("CMMS_TEST_SQL")!;

    /// <summary>Today's query, kept here as the definition of the order the importer relies on.</summary>
    private const string OldQuery = "SELECT Woelementid, WorkorderNo FROM workorderelements ORDER BY WorkorderNo, AssetSeqNo, SeqNo, Woelementid";

    /// <summary>
    /// Replaces the synthetic steps with rows inserted out of order: W0001 has 7 rows (more than a page of 3) with empty AssetSeqNo and SeqNo
    /// among them, W0002 has exactly 3 (a page), W0003 has 1, W0004 has 4, and one row has no work order. Primary key as in 4CSQL.
    /// </summary>
    private static async Task<string> SourceAsync()
    {
        var source = await Synthetic4Csql.CreateAsync(Sql);
        await ExecAsync(source, "DELETE FROM workorderelements; ALTER TABLE workorderelements ADD CONSTRAINT PK_workorderelements PRIMARY KEY (Woelementid);" +
            "INSERT INTO workorderelements (Woelementid, SeqNo, TaskDesc, WorkorderNo, assetno, AssetSeqNo) VALUES " +
            "(70, 2, N'a', N'W0001', N'A1', 2), (11, 1, N'b', N'W0001', N'A1', 1), (40, NULL, N'c', N'W0001', N'A1', 1), (12, 1, N'd', N'W0001', N'A2', NULL)," +
            "(60, NULL, N'e', N'W0001', N'A2', NULL), (13, 1, N'f', N'W0001', N'A1', 1), (50, 3, N'g', N'W0001', N'A1', 2)," +
            "(31, 2, N'h', N'W0002', N'A1', 1), (30, 2, N'i', N'W0002', N'A1', 1), (32, 1, N'j', N'W0002', N'A1', 1)," +
            "(20, 1, N'k', N'W0003', N'A1', 5)," +
            "(90, 5, N'l', N'W0004', N'A1', NULL), (80, 5, N'm', N'W0004', N'A1', NULL), (81, NULL, N'n', N'W0004', N'A2', 7), (82, 1, N'o', N'W0004', N'A2', 7)," +
            "(99, 1, N'p', NULL, N'A1', 1);");
        return source;
    }

    private static async Task<List<long>> OldOrderAsync(string source)
    {
        await using var c = new SqlConnection(source);
        await c.OpenAsync();
        return (await c.QueryAsync<(long Id, string? No)>(OldQuery)).Select(r => r.Id).ToList();
    }

    private static async Task<List<LStep>> ReadAsync(string source, ISet<string> skipped, int page, CancellationToken ct = default)
    {
        await using var c = new SqlConnection(source);
        await c.OpenAsync(ct);
        var rows = new List<LStep>();
        await foreach (var r in Legacy.StreamStepsAsync(c, skipped, page, ct)) rows.Add(r);
        return rows;
    }

    [SkippableTheory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(1000)]
    public async Task Rows_arrive_in_the_order_of_the_one_sorted_query(int page)
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var source = await SourceAsync();
        try
        {
            var skipped = new HashSet<string>();
            var rows = await ReadAsync(source, skipped, page);

            Assert.Empty(skipped);
            Assert.Equal(await OldOrderAsync(source), rows.Select(r => r.Woelementid));
            Assert.Equal(16, rows.Count);
            // The columns are the row's own (the wide ones are read in the second phase).
            var row40 = rows.Single(r => r.Woelementid == 40);
            Assert.Equal(("c", "W0001", "A1", (long?)null, (int?)1), (row40.TaskDesc, row40.WorkorderNo, row40.assetno, row40.SeqNo, row40.AssetSeqNo));
            // The one without a work order comes first, as SQL Server sorts an empty value.
            Assert.Equal(99, rows[0].Woelementid);
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    [SkippableFact]
    public async Task The_synthetic_steps_keep_their_order_too()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            var rows = await ReadAsync(source, new HashSet<string>(), 3);
            Assert.Equal(await OldOrderAsync(source), rows.Select(r => r.Woelementid));
            Assert.Equal(10, rows.Count);
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    /// <summary>A read of the rows that fails on a connection that stays open ends the stream and names the table, the way a failed first phase does.</summary>
    [SkippableFact]
    public async Task A_failed_second_phase_ends_the_stream_and_skips_the_table()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var source = await SourceAsync();
        try
        {
            await ExecAsync(source, "ALTER TABLE workorderelements DROP COLUMN readings"); // the order (phase 1) needs no such column, the rows (phase 2) do
            var skipped = new HashSet<string>();
            var rows = await ReadAsync(source, skipped, 3);
            Assert.Empty(rows);
            Assert.Equal(["workorderelements"], skipped);
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    [SkippableFact]
    public async Task A_failed_first_phase_ends_the_stream_and_skips_the_table()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var source = await SourceAsync();
        try
        {
            await ExecAsync(source, "DROP TABLE workorderelements");
            var skipped = new HashSet<string>();
            Assert.Empty(await ReadAsync(source, skipped, 3));
            Assert.Equal(["workorderelements"], skipped);
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    /// <summary>The server drops the session (a restart, a cable): the read throws, it is not a skipped table.</summary>
    [SkippableFact]
    public async Task A_lost_connection_throws()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var source = await SourceAsync();
        try
        {
            await using var c = new SqlConnection(new SqlConnectionStringBuilder(source) { ConnectRetryCount = 0, Pooling = false }.ConnectionString);
            await c.OpenAsync();
            var spid = await c.ExecuteScalarAsync<int>("SELECT @@SPID");
            await ExecAsync(source, $"KILL {spid}");
            var skipped = new HashSet<string>();
            var ex = await Record.ExceptionAsync(async () => { await foreach (var _ in Legacy.StreamStepsAsync(c, skipped, 3)) { } });
            Assert.True(ex is SqlException or InvalidOperationException, $"Expected a thrown error, got {ex?.GetType().Name ?? "none"}.");
            Assert.Empty(skipped);
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    /// <summary>A stop ends the read: before it starts, and between two pages.</summary>
    [SkippableFact]
    public async Task A_stop_ends_the_read()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var source = await SourceAsync();
        try
        {
            using var before = new CancellationTokenSource();
            await before.CancelAsync();
            var skipped = new HashSet<string>();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReadAsync(source, skipped, 3, before.Token));

            using var during = new CancellationTokenSource();
            await using var c = new SqlConnection(source);
            await c.OpenAsync();
            var seen = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var _ in Legacy.StreamStepsAsync(c, skipped, 2, during.Token)) { if (++seen == 1) await during.CancelAsync(); }
            });
            Assert.True(seen >= 1);
            Assert.Empty(skipped); // a stop is not a failed table
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }
}
