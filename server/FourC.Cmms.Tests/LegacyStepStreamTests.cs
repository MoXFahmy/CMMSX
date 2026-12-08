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
        await c.OpenAsync(); // never with the stop: the stop under test must reach the stream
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

    /// <summary>The server drops the session (a restart, a cable). Two outcomes are right, and one is never: the read throws with nothing skipped, or it
    /// ends with only the step table skipped (a skipped table is never removed from CMX, so this is safe). <c>SqlConnection.State</c> can still read
    /// Open when the first error after a killed session surfaces, and then the read counts as a failed read on a live connection. What must never
    /// happen is a read that ends quietly with nothing skipped.</summary>
    [SkippableFact]
    public async Task A_lost_connection_never_ends_quietly()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var source = await SourceAsync();
        try
        {
            await using var c = new SqlConnection(new SqlConnectionStringBuilder(source) { ConnectRetryCount = 0, Pooling = false }.ConnectionString);
            await c.OpenAsync();
            var spid = await c.ExecuteScalarAsync<int>("SELECT @@SPID");
            await ExecAsync(source, $"KILL {spid}");
            // KILL returns before the session is gone: wait until the server no longer lists it, so the stream meets a dead connection.
            var gone = false;
            for (var waited = 0; waited < 200 && !gone; waited++)
            {
                await using var other = new SqlConnection(source);
                await other.OpenAsync();
                gone = await other.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE session_id = @spid", new { spid }) == 0;
                if (!gone) await Task.Delay(50);
            }
            Assert.True(gone, $"Session {spid} was still listed 10 s after KILL.");
            var skipped = new HashSet<string>();
            var ex = await Record.ExceptionAsync(async () => { await foreach (var _ in Legacy.StreamStepsAsync(c, skipped, 3)) { } });
            if (ex is null) Assert.Equal(["workorderelements"], skipped);
            else
            {
                Assert.True(ex is SqlException or InvalidOperationException, $"Expected a connection error, got {ex.GetType().Name}.");
                Assert.Empty(skipped);
            }
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    /// <summary>A stop ends the read: at the first phase (the token reaches the stream already cancelled) and between two pages of the second.</summary>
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
            Assert.Empty(skipped);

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

    /// <summary>A stop is seen before the next row, also when the page holds them all (page of 1000, stop after the first row).</summary>
    [SkippableFact]
    public async Task A_stop_inside_a_page_ends_before_the_next_row()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var source = await SourceAsync();
        try
        {
            using var stop = new CancellationTokenSource();
            await using var c = new SqlConnection(source);
            await c.OpenAsync();
            var seen = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var _ in Legacy.StreamStepsAsync(c, new HashSet<string>(), 1000, stop.Token)) { if (++seen == 1) await stop.CancelAsync(); }
            });
            Assert.Equal(1, seen);
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    /// <summary>A table without its primary key may repeat an id: the read still works, and the first row's data is used.</summary>
    [SkippableFact]
    public async Task A_repeated_id_does_not_fail_the_read()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await ExecAsync(source, "DELETE FROM workorderelements; INSERT INTO workorderelements (Woelementid, SeqNo, TaskDesc, WorkorderNo, assetno, AssetSeqNo) VALUES " +
                "(5, 1, N'x', N'W0001', N'A1', 1), (5, 2, N'y', N'W0001', N'A1', 1), (6, 3, N'z', N'W0001', N'A1', 1)");
            var skipped = new HashSet<string>();
            var rows = await ReadAsync(source, skipped, 2);
            Assert.Empty(skipped);
            Assert.Equal([5L, 5L, 6L], rows.Select(r => r.Woelementid).Order());
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    /// <summary>"W0005" and "w0005 " are one work order to the importer: their rows arrive as one group, in the old order.</summary>
    [SkippableFact]
    public async Task Numbers_differing_in_case_and_trailing_space_are_one_group()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await ExecAsync(source, "DELETE FROM workorderelements; ALTER TABLE workorderelements ADD CONSTRAINT PK_workorderelements PRIMARY KEY (Woelementid);" +
                "INSERT INTO workorderelements (Woelementid, SeqNo, TaskDesc, WorkorderNo, assetno, AssetSeqNo) VALUES " +
                "(1, 1, N'a', N'W0005', N'A1', 1), (2, 1, N'b', N'w0005 ', N'A1', 1), (3, 1, N'c', N'W0005', N'A1', 1), (4, 1, N'd', N'w0005 ', N'A1', 1), (9, 1, N'e', N'W0006', N'A1', 1)");
            var rows = await ReadAsync(source, new HashSet<string>(), 3);
            Assert.Equal(await OldOrderAsync(source), rows.Select(r => r.Woelementid));
            Assert.Equal([1L, 2, 3, 4, 9], rows.Select(r => r.Woelementid));
            Assert.Single(rows.Take(4).Select(r => r.WorkorderNo).Distinct()); // one group: one number for all four
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    /// <summary>The second phase fails after work orders were yielded: the stream ends there and the table is skipped.</summary>
    [SkippableFact]
    public async Task A_second_phase_failing_after_rows_were_yielded_skips_the_table()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var source = await SourceAsync();
        try
        {
            await using var c = new SqlConnection(source);
            await c.OpenAsync();
            var skipped = new HashSet<string>();
            var seen = 0;
            await foreach (var _ in Legacy.StreamStepsAsync(c, skipped, 2))
                if (++seen == 1) await ExecAsync(source, "ALTER TABLE workorderelements DROP COLUMN readings"); // no lock is held between pages
            Assert.Equal(["workorderelements"], skipped);
            Assert.InRange(seen, 1, 15);
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    /// <summary>A row deleted after the first phase is simply not yielded; the others keep their order.</summary>
    [SkippableFact]
    public async Task A_row_deleted_between_the_phases_is_not_yielded()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var source = await SourceAsync();
        try
        {
            var old = await OldOrderAsync(source);
            await using var c = new SqlConnection(source);
            await c.OpenAsync();
            var skipped = new HashSet<string>();
            var ids = new List<long>();
            await foreach (var r in Legacy.StreamStepsAsync(c, skipped, 1))
            {
                ids.Add(r.Woelementid);
                if (ids.Count == 1) await ExecAsync(source, "DELETE FROM workorderelements WHERE Woelementid = 40");
            }
            Assert.Empty(skipped);
            Assert.Equal(old.Where(i => i != 40), ids);
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }
}
