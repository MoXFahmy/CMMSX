using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.CodeQuality;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.31.0: the past 12 months check: a count first, then flagging, run by the background worker.</summary>
public class PastCodeCheckTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Runs = "/api/code-check/runs";

    private static async Task<Guid> CodeAsync(HttpClient c, string path, string code, bool catchAll = false) =>
        Id(await Ok(await c.PostAsJsonAsync(path, new { code, name = code, isActive = true, isCatchAll = catchAll })));

    private static async Task<Guid> AssetAsync(HttpClient c, Loop.Org org, string name, Guid? category, string? maker, string? model) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/assets", new
        {
            name, siteId = org.Site, locationId = org.Location, categoryId = category, manufacturer = maker, model, status = "Active", criticality = "High", warrantyType = "None",
        })));

    /// <summary>One finished job written straight to the database, completed <paramref name="monthsAgo"/> months ago (plus <paramref name="days"/>).</summary>
    private Task<Guid> DoneAsync(Loop.Org org, WorkType type, double monthsAgo, Guid? symptom = null, Guid? cause = null, Guid? remedy = null,
        string? notes = "Reset and tested", Guid? asset = null, bool down = false, int days = 0) => DbAsync(fx, async db =>
    {
        var w = new WorkOrder
        {
            TenantId = org.Tenant, Number = $"P-{Guid.NewGuid():N}"[..20], Title = "Past job", SiteId = org.Site, AssetId = asset, Type = type, AssetWasDown = down,
            Status = WorkOrderStatus.Completed, CompletedAt = DateTimeOffset.UtcNow.AddMonths(-(int)monthsAgo).AddDays(-days - (monthsAgo % 1) * 30),
            SymptomId = symptom, FailureCodeId = cause, RemedyId = remedy, CompletionNotes = notes,
        };
        db.WorkOrders.Add(w);
        await db.SaveChangesAsync();
        return w.Id;
    });

    private async Task DrainAsync()
    {
        var worker = fx.Factory!.Services.GetRequiredService<CodeCheckRunWorker>();
        while (await worker.RunNextAsync(CancellationToken.None)) { }
    }

    private static Task<HttpResponseMessage> StartAsync(HttpClient c, string mode) => c.PostAsJsonAsync(Runs, new { mode });

    /// <summary>Starts a run, lets the worker finish everything queued, and returns the organization's latest run.</summary>
    private async Task<JsonElement> RunAsync(HttpClient c, string mode)
    {
        var r = await StartAsync(c, mode);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var queued = await Ok(r);
        Assert.Equal((mode, "Queued"), (queued.GetProperty("mode").GetString(), queued.GetProperty("status").GetString()));
        await DrainAsync();
        var run = await Ok(await c.GetAsync($"{Runs}/latest"));
        Assert.Equal(Id(queued), Id(run));
        Assert.Equal("Done", run.GetProperty("status").GetString());
        return run;
    }

    private static Dictionary<string, int> Counts(JsonElement run) =>
        run.GetProperty("counts").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32());

    private Task<List<WorkOrderCodeCheck>> RowsAsync(Loop.Org org) =>
        DbAsync(fx, db => db.WorkOrderCodeChecks.IgnoreQueryFilters().AsNoTracking().Where(x => x.TenantId == org.Tenant).ToListAsync());

    /// <summary>
    /// Two breakdowns missing codes, a catch-all cause, a job with codes and no notes (clean), a clean job, preventive work (not checked),
    /// and preventive work with the asset down and no cause (checked, but not Missing).
    /// </summary>
    private async Task<(Guid Missing1, Guid Missing2, Guid CatchAll)> MixAsync(Loop.Org org)
    {
        var symptom = await CodeAsync(org.Admin, "/api/symptoms", "LEAK");
        var cause = await CodeAsync(org.Admin, "/api/failure-codes", "SEAL");
        var other = await CodeAsync(org.Admin, "/api/failure-codes", "OTH", catchAll: true);
        var missing1 = await DoneAsync(org, WorkType.Breakdown, 2);
        var missing2 = await DoneAsync(org, WorkType.Breakdown, 3, symptom, cause); // a symptom but no remedy
        var catchAll = await DoneAsync(org, WorkType.Corrective, 4, cause: other);
        await DoneAsync(org, WorkType.Corrective, 5, cause: cause, notes: null); // codes without notes: clean
        await DoneAsync(org, WorkType.Corrective, 6, cause: cause);
        await DoneAsync(org, WorkType.Preventive, 1, cause: other, notes: null);
        await DoneAsync(org, WorkType.Preventive, 7, down: true); // the asset was down, no cause: not counted
        return (missing1, missing2, catchAll);
    }

    private static readonly Dictionary<string, int> MixCounts = new() { ["Missing"] = 2, ["CatchAll"] = 1 };

    [SkippableFact]
    public async Task Count_writes_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.GetAsync($"{Runs}/latest")).StatusCode);
        await MixAsync(org);

        var run = await RunAsync(org.Admin, "Count");
        Assert.Equal(3, run.GetProperty("total").GetInt32());
        Assert.Equal(MixCounts, Counts(run));
        Assert.Equal("Admin", run.GetProperty("requestedByName").GetString());
        Assert.True(run.GetProperty("startedAt").GetDateTimeOffset() <= run.GetProperty("finishedAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, run.GetProperty("error").ValueKind);
        Assert.Empty(await RowsAsync(org));
    }

    [SkippableFact]
    public async Task Apply_covers_twelve_months_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var old = await DoneAsync(org, WorkType.Breakdown, 13);
        var recent = await DoneAsync(org, WorkType.Breakdown, 11);
        var down = await DoneAsync(org, WorkType.Inspection, 10, down: true); // not breakdown or corrective work, but the asset was down: checked
        await DoneAsync(org, WorkType.Preventive, 1); // not checked work
        var open = await DbAsync(fx, async db => // not finished
        {
            var w = new WorkOrder { TenantId = org.Tenant, Number = $"O-{Guid.NewGuid():N}"[..20], Title = "Open", SiteId = org.Site, Type = WorkType.Breakdown };
            db.WorkOrders.Add(w);
            await db.SaveChangesAsync();
            return w.Id;
        });

        var started = DateTimeOffset.UtcNow;
        var run = await RunAsync(org.Admin, "Apply");
        Assert.Equal(2, run.GetProperty("total").GetInt32());
        var rows = await RowsAsync(org);
        Assert.Equal([down, recent], rows.Select(r => r.WorkOrderId).Order().ToList().OrderBy(x => x != down).ToList());
        Assert.All(rows, r =>
        {
            Assert.Equal((CodeCheckStatus.Flagged, CodeCheckSource.PastCheck), (r.Status, r.Source));
            Assert.Equal([CodeCheckReason.Missing], r.Reasons);
            Assert.True(r.FlaggedAt >= started.AddSeconds(-5));
        });
        Assert.DoesNotContain(rows, r => r.WorkOrderId == old || r.WorkOrderId == open);
    }

    [SkippableFact]
    public async Task Count_and_apply_agree()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var mix = await MixAsync(org);

        var count = await RunAsync(org.Admin, "Count");
        var apply = await RunAsync(org.Admin, "Apply");
        Assert.Equal(count.GetProperty("total").GetInt32(), apply.GetProperty("total").GetInt32());
        Assert.Equal(Counts(count), Counts(apply));
        Assert.Equal("Apply", apply.GetProperty("mode").GetString());

        var rows = (await RowsAsync(org)).ToDictionary(r => r.WorkOrderId);
        Assert.Equal(apply.GetProperty("total").GetInt32(), rows.Count);
        Assert.Equal([CodeCheckReason.Missing], rows[mix.Missing1].Reasons);
        Assert.Equal([CodeCheckReason.Missing], rows[mix.Missing2].Reasons);
        Assert.Equal([CodeCheckReason.CatchAll], rows[mix.CatchAll].Reasons);
        Assert.All(rows.Values, r => Assert.Equal((CodeCheckStatus.Flagged, CodeCheckSource.PastCheck), (r.Status, r.Source)));
    }

    [SkippableFact]
    public async Task Second_apply_adds_nothing_new()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await MixAsync(org);

        var first = await RunAsync(org.Admin, "Apply");
        var before = (await RowsAsync(org)).OrderBy(r => r.WorkOrderId).ToList();
        var second = await RunAsync(org.Admin, "Apply");
        var after = (await RowsAsync(org)).OrderBy(r => r.WorkOrderId).ToList();

        Assert.Equal(first.GetProperty("total").GetInt32(), second.GetProperty("total").GetInt32());
        Assert.Equal(Counts(first), Counts(second));
        Assert.Equal(before.Select(r => (r.Id, r.WorkOrderId, r.Status, r.Source)), after.Select(r => (r.Id, r.WorkOrderId, r.Status, r.Source)));
        Assert.Equal(before.Select(r => r.Reasons), after.Select(r => r.Reasons));
    }

    [SkippableFact]
    public async Task Rerun_picks_up_catch_all_ticked_since()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var symptom = await CodeAsync(org.Admin, "/api/symptoms", "UNK");
        var cause = await CodeAsync(org.Admin, "/api/failure-codes", "GEN");
        var flaggedBefore = await DoneAsync(org, WorkType.Breakdown, 2, symptom: symptom); // missing a cause
        var cleanBefore = await DoneAsync(org, WorkType.Corrective, 3, cause: cause);

        await RunAsync(org.Admin, "Apply");
        Assert.Equal([flaggedBefore], (await RowsAsync(org)).Select(r => r.WorkOrderId));

        await Ok(await org.Admin.PutAsJsonAsync($"/api/symptoms/{symptom}", new { code = "UNK", name = "UNK", isActive = true, isCatchAll = true }));
        await Ok(await org.Admin.PutAsJsonAsync($"/api/failure-codes/{cause}", new { code = "GEN", name = "GEN", isActive = true, isCatchAll = true }));
        var run = await RunAsync(org.Admin, "Apply");

        Assert.Equal(2, run.GetProperty("total").GetInt32());
        Assert.Equal(new Dictionary<string, int> { ["Missing"] = 1, ["CatchAll"] = 2 }, Counts(run));
        var rows = (await RowsAsync(org)).ToDictionary(r => r.WorkOrderId);
        Assert.Equal([CodeCheckReason.Missing, CodeCheckReason.CatchAll], rows[flaggedBefore].Reasons); // refreshed
        Assert.Equal([CodeCheckReason.CatchAll], rows[cleanBefore].Reasons); // added
        Assert.All(rows.Values, r => Assert.Equal((CodeCheckStatus.Flagged, CodeCheckSource.PastCheck), (r.Status, r.Source)));
    }

    [SkippableFact]
    public async Task Reviewed_and_completion_rows_are_left_alone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var at = DateTimeOffset.UtcNow.AddDays(-40);
        var kept = new List<(Guid WorkOrderId, CodeCheckStatus Status, CodeCheckSource Source)>
        {
            (await DoneAsync(org, WorkType.Breakdown, 1), CodeCheckStatus.Confirmed, CodeCheckSource.PastCheck),
            (await DoneAsync(org, WorkType.Breakdown, 2), CodeCheckStatus.Changed, CodeCheckSource.Manual),
            (await DoneAsync(org, WorkType.Breakdown, 3), CodeCheckStatus.Flagged, CodeCheckSource.Completion),
            (await DoneAsync(org, WorkType.Breakdown, 4), CodeCheckStatus.Cleared, CodeCheckSource.Completion),
        };
        await DbAsync(fx, db =>
        {
            foreach (var (wo, status, source) in kept)
                db.WorkOrderCodeChecks.Add(new WorkOrderCodeCheck
                {
                    TenantId = org.Tenant, WorkOrderId = wo, Status = status, Source = source, Reasons = [CodeCheckReason.CatchAll], FlaggedAt = at,
                    ReviewedAt = status is CodeCheckStatus.Confirmed or CodeCheckStatus.Changed ? at : null,
                });
            return db.SaveChangesAsync();
        });
        var fresh = await DoneAsync(org, WorkType.Breakdown, 5);

        var run = await RunAsync(org.Admin, "Apply");
        Assert.Equal(1, run.GetProperty("total").GetInt32()); // only the job without a row was checked

        var rows = (await RowsAsync(org)).ToDictionary(r => r.WorkOrderId);
        foreach (var (wo, status, source) in kept)
        {
            var r = rows[wo];
            Assert.Equal((status, source, at), (r.Status, r.Source, r.FlaggedAt));
            Assert.Equal([CodeCheckReason.CatchAll], r.Reasons);
        }
        Assert.Equal((CodeCheckStatus.Flagged, CodeCheckSource.PastCheck), (rows[fresh].Status, rows[fresh].Source));
    }

    [SkippableFact]
    public async Task Cannot_start_when_off()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["codeCheckEnabled"] = false);
        var r = await StartAsync(org.Admin, "Count");
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains("The code check is off for this organization.", await r.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.GetAsync($"{Runs}/latest")).StatusCode);
    }

    [SkippableFact]
    public async Task Only_settings_people_can_start()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager");
        Assert.Equal(HttpStatusCode.Forbidden, (await StartAsync(manager.Client, "Count")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.Client.GetAsync($"{Runs}/latest")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.PostAsJsonAsync(Runs, new { mode = 0 })).StatusCode);
        Assert.Equal(0, await DbAsync(fx, db => db.CodeCheckRuns.IgnoreQueryFilters().CountAsync(x => x.TenantId == org.Tenant)));
    }

    [SkippableFact]
    public async Task One_run_at_a_time()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var other = await OrgAsync(fx, emailOn: false);
        Assert.Equal(HttpStatusCode.Created, (await StartAsync(org.Admin, "Count")).StatusCode);

        var second = await StartAsync(org.Admin, "Apply");
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("A check is already running.", await second.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, (await StartAsync(other.Admin, "Count")).StatusCode); // another organization is not held up

        await DrainAsync();
        Assert.Equal("Done", (await Ok(await org.Admin.GetAsync($"{Runs}/latest"))).GetProperty("status").GetString());
        Assert.Equal("Done", (await Ok(await other.Admin.GetAsync($"{Runs}/latest"))).GetProperty("status").GetString());
        await RunAsync(org.Admin, "Apply"); // free again once it's done
    }

    [SkippableFact]
    public async Task Runs_left_running_fail_on_start()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var other = await OrgAsync(fx, emailOn: false);
        var stale = Id(await Ok(await StartAsync(org.Admin, "Apply")));
        var recent = Id(await Ok(await StartAsync(other.Admin, "Apply")));
        await DbAsync(fx, async db =>
        {
            await db.CodeCheckRuns.IgnoreQueryFilters().Where(x => x.Id == stale).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, CodeCheckRunStatus.Running).SetProperty(x => x.StartedAt, DateTimeOffset.UtcNow.AddHours(-3)));
            return await db.CodeCheckRuns.IgnoreQueryFilters().Where(x => x.Id == recent).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, CodeCheckRunStatus.Running).SetProperty(x => x.StartedAt, DateTimeOffset.UtcNow.AddHours(-1)));
        });

        await DrainAsync();

        var failed = await Ok(await org.Admin.GetAsync($"{Runs}/latest"));
        Assert.Equal((stale, "Failed", "Stopped"), (Id(failed), failed.GetProperty("status").GetString(), failed.GetProperty("error").GetString()));
        Assert.NotEqual(JsonValueKind.Null, failed.GetProperty("finishedAt").ValueKind);
        var running = await Ok(await other.Admin.GetAsync($"{Runs}/latest"));
        Assert.Equal((recent, "Running"), (Id(running), running.GetProperty("status").GetString())); // not stale yet: left alone
        Assert.Equal(HttpStatusCode.Conflict, (await StartAsync(other.Admin, "Count")).StatusCode);
        await RunAsync(org.Admin, "Count"); // a stopped run no longer holds the organization up

        await DbAsync(fx, db => db.CodeCheckRuns.IgnoreQueryFilters().Where(x => x.Id == recent) // tidy: nothing else in this class waits on it
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, CodeCheckRunStatus.Done)));
    }

    /// <summary>
    /// On a mixed site (assets with and without category and model, the same model written two ways, catch-all and inactive codes, history
    /// older than the 12 months), the past check reaches, for every job, the verdict the completion check reaches on the same data.
    /// </summary>
    [SkippableFact]
    public async Task Past_check_matches_the_live_check()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var category = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/asset-categories", new { code = "PMP", name = "Pumps", isActive = true })));
        var p1 = await AssetAsync(org.Admin, org, "P1", category, "Grundfos", "CR5");
        var p2 = await AssetAsync(org.Admin, org, "P2", category, " grundfos", "cr5 ");
        var p3 = await AssetAsync(org.Admin, org, "P3", category, "KSB", "Etanorm");
        var q1 = await AssetAsync(org.Admin, org, "Q1", null, "ABB", "M3");
        var (leak, noise) = (await CodeAsync(org.Admin, "/api/symptoms", "LEAK"), await CodeAsync(org.Admin, "/api/symptoms", "NOISE"));
        var (seal, imp, brg) = (await CodeAsync(org.Admin, "/api/failure-codes", "SEAL"), await CodeAsync(org.Admin, "/api/failure-codes", "IMP"), await CodeAsync(org.Admin, "/api/failure-codes", "BRG"));
        var oth = await CodeAsync(org.Admin, "/api/failure-codes", "OTH", catchAll: true);
        var old = await CodeAsync(org.Admin, "/api/failure-codes", "OLD");
        var (rpl, adj) = (await CodeAsync(org.Admin, "/api/remedies", "RPL"), await CodeAsync(org.Admin, "/api/remedies", "ADJ"));

        var selected = new List<Guid>();
        async Task Add(WorkType type, double months, Guid? s, Guid? c, Guid? r, Guid? asset, string? notes = "Reset and tested", bool down = false) =>
            selected.Add(await DoneAsync(org, type, months, s, c, r, notes, asset, down));
        for (var n = 0; n < 8; n++) await Add(WorkType.Corrective, 1 + n, leak, seal, rpl, p1);
        for (var n = 0; n < 4; n++) await Add(WorkType.Breakdown, 2 + n, leak, seal, rpl, p2);
        await Add(WorkType.Breakdown, 3.5, leak, imp, rpl, p1); // a passed-over suggestion and an unusual pair
        await Add(WorkType.Corrective, 4.5, leak, oth, rpl, p1); // a catch-all
        for (var n = 0; n < 3; n++) await Add(WorkType.Corrective, 2 + n, noise, brg, adj, p3);
        await Add(WorkType.Breakdown, 6, noise, null, null, p3); // missing
        await Add(WorkType.Preventive, 7, null, null, null, p3, down: true); // the asset was down, no cause: checked, but not Missing (3 Dec tuning)
        var preventiveDown = selected[^1];
        for (var n = 0; n < 2; n++) await Add(WorkType.Corrective, 3 + n, noise, old, adj, q1);
        for (var n = 0; n < 2; n++) await Add(WorkType.Breakdown, 5 + n, leak, seal, null, null); // no asset, no remedy
        await Add(WorkType.Corrective, 8, leak, seal, rpl, p2, notes: " "); // codes without notes: not flagged (3 Dec tuning)
        await DoneAsync(org, WorkType.Preventive, 1, leak, oth, null, null, p1); // not checked; history only
        await DoneAsync(org, WorkType.Corrective, 14, leak, seal, rpl, asset: p1); // older than 12 months; history only
        await DoneAsync(org, WorkType.Breakdown, 20, leak, brg, adj, asset: p2);
        await Ok(await org.Admin.PutAsJsonAsync($"/api/failure-codes/{old}", new { code = "OLD", name = "OLD", isActive = false })); // inactive since

        // The verdict the completion check reaches for each job, on the data as it stands.
        var now = DateTimeOffset.UtcNow;
        var live = new Dictionary<Guid, CodeCheckOutcome>();
        using (var scope = fx.Factory!.Services.CreateScope())
        {
            await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(org.Tenant));
            foreach (var id in selected)
            {
                var w = await db.WorkOrders.AsNoTracking().SingleAsync(x => x.Id == id);
                live[id] = Assert.IsType<CodeCheckOutcome>(await CodeCheckService.OutcomeAsync(db, w, now, CancellationToken.None));
            }
        }
        var fired = live.Where(x => x.Value.Reasons.Count > 0).ToDictionary();
        Assert.Contains(fired.Values, o => o.Reasons.Contains(CodeCheckReason.PassedOver)); // the mix covers every rule
        Assert.Contains(fired.Values, o => o.Reasons.Contains(CodeCheckReason.UnusualPair));
        Assert.Contains(fired.Values, o => o.Reasons.Contains(CodeCheckReason.CatchAll));
        Assert.Contains(fired.Values, o => o.Reasons.Contains(CodeCheckReason.Missing));
        Assert.DoesNotContain(CodeCheckReason.Missing, live[preventiveDown].Reasons); // the preventive job with the asset down and no cause
        Assert.True(fired.Count < live.Count);

        var count = await RunAsync(org.Admin, "Count");
        Assert.Equal(fired.Count, count.GetProperty("total").GetInt32());
        var expected = fired.Values.SelectMany(o => o.Reasons).GroupBy(x => x.ToString()).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(expected, Counts(count));

        await RunAsync(org.Admin, "Apply");
        var rows = (await RowsAsync(org)).ToDictionary(r => r.WorkOrderId);
        Assert.Equal(fired.Keys.Order(), rows.Keys.Order());
        foreach (var (id, o) in fired)
        {
            var r = rows[id];
            Assert.Equal(o.Reasons, r.Reasons);
            Assert.Equal((o.Symptom?.CodeId, o.Symptom?.Confidence), (r.SuggestedSymptomId, r.SuggestedSymptomConfidence));
            Assert.Equal((o.Cause?.CodeId, o.Cause?.Confidence), (r.SuggestedCauseId, r.SuggestedCauseConfidence));
            Assert.Equal((o.Remedy?.CodeId, o.Remedy?.Confidence), (r.SuggestedRemedyId, r.SuggestedRemedyConfidence));
        }
    }
}

/// <summary>
/// 0.31.0: the past check's in-memory history of a site gives exactly what the live check builds for each job (no database):
/// the organization's top rows without the job, and each job's tiers.
/// </summary>
public class PastCodeCheckHistoryTests
{
    private static Guid G(Random r)
    {
        var b = new byte[16];
        r.NextBytes(b);
        return new Guid(b);
    }

    /// <summary>
    /// A site's finished jobs: codes from small lists (so many combinations tie, and more than 300 exist), a few dates (so dates tie, also
    /// written with another offset), one busy asset and categories with more than 200 jobs (so the caps cut), the same model written two
    /// ways, assets without a category or model, and jobs without an asset or without any code.
    /// </summary>
    private static List<HistoryJob> Jobs(int seed, int count = 900)
    {
        var r = new Random(seed);
        var symptoms = Enumerable.Range(0, 10).Select(_ => G(r)).ToArray();
        var causes = Enumerable.Range(0, 10).Select(_ => G(r)).ToArray();
        var remedies = Enumerable.Range(0, 4).Select(_ => G(r)).ToArray();
        var categories = Enumerable.Range(0, 3).Select(_ => G(r)).ToArray();
        (string?, string?)[] models = [("Grundfos", "CR5"), (" grundfos", "cr5 "), ("KSB", "Etanorm"), (null, "M3"), ("ABB", ""), ("ABB", null)];
        var assets = Enumerable.Range(0, 15).Select(n => (Id: G(r), Category: n % 5 == 4 ? (Guid?)null : categories[n % 3], Model: models[n % models.Length])).ToArray();
        Guid? Pick(Guid[] pool, double none) => r.NextDouble() < none ? null : pool[r.Next(pool.Length)];
        var start = new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero);
        var jobs = new List<HistoryJob>();
        for (var n = 0; n < count; n++)
        {
            var roll = r.NextDouble();
            var asset = roll < 0.35 ? assets[0] : roll < 0.9 ? assets[r.Next(assets.Length)] : default;
            var at = start.AddDays(-r.Next(40));
            if (r.NextDouble() < 0.1) at = at.ToOffset(TimeSpan.FromHours(2));
            jobs.Add(new HistoryJob(G(r), asset.Id == Guid.Empty ? null : asset.Id, asset.Id == Guid.Empty ? null : asset.Category,
                asset.Model.Item1, asset.Model.Item2, Pick(symptoms, 0.15), Pick(causes, 0.15), Pick(remedies, 0.2), at));
        }
        return jobs;
    }

    private static HistoryKey KeyOf(HistoryJob j) => new(j.AssetId, j.CategoryId, j.Manufacturer, j.Model);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Organization_rows_without_the_job_match_the_reference(int seed)
    {
        var jobs = Jobs(seed);
        var all = CodeHistory.Group(jobs);
        Assert.True(all.Count > CodeHistory.OrganizationCap + 50, $"only {all.Count} combinations");
        var top = all.Take(CodeHistory.OrganizationCap).ToList();
        // The cases the shortcut must get right: a job whose combination drops out of the top rows, and one whose combination's newest use moves.
        bool Only(HistoryJob j) => top.Any(x => (x.SymptomId, x.CauseId, x.RemedyId) == (j.SymptomId, j.CauseId, j.RemedyId) && x.Count == 1);
        bool Newest(HistoryJob j) => top.Any(x => (x.SymptomId, x.CauseId, x.RemedyId) == (j.SymptomId, j.CauseId, j.RemedyId) && x.Count > 1 && x.LastUsed == j.CompletedAt
            && jobs.Count(o => (o.SymptomId, o.CauseId, o.RemedyId) == (j.SymptomId, j.CauseId, j.RemedyId) && o.CompletedAt == j.CompletedAt) == 1);
        Assert.Contains(jobs, Only);
        Assert.Contains(jobs, Newest);
        Assert.Contains(jobs, j => j.SymptomId is null && j.CauseId is null && j.RemedyId is null);

        var site = new SiteHistory(jobs);
        foreach (var job in jobs) Assert.Equal(CodeHistory.OrganizationRows(jobs, job.Id), site.OrganizationWithout(job));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Site_history_matches_build_over_every_job(int seed)
    {
        var jobs = Jobs(seed);
        Assert.True(jobs.GroupBy(j => j.CategoryId).Where(g => g.Key is not null).Max(g => g.Count()) > CodeHistory.TierCap + 1);
        Assert.True(jobs.GroupBy(j => j.AssetId).Where(g => g.Key is not null).Max(g => g.Count()) > CodeHistory.TierCap + 1);

        var site = new SiteHistory(jobs);
        foreach (var job in jobs)
        {
            var expected = CodeHistory.Build(jobs, CodeHistory.OrganizationRows(jobs, job.Id), KeyOf(job), job.Id);
            var actual = site.For(job);
            Assert.Equal(expected.Asset, actual.Asset);
            Assert.Equal(expected.Model, actual.Model);
            Assert.Equal(expected.Category, actual.Category);
            Assert.Equal(expected.Organization, actual.Organization);
        }
    }
}
