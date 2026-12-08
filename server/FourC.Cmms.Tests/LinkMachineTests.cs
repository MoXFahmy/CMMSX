using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Migration;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Api.Features.LegacyImportTexts;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;

namespace FourC.Cmms.Tests;

/// <summary>
/// The import machine working from a client's live link (0.45.0, Task 9): the link is saved the console's way and points at the synthetic 4CSQL
/// database through a login that can only read (<see cref="LegacyKit.ReaderAsync"/>). The machine tests it, checks, imports and syncs from it,
/// refuses a login that could write, says nothing secret when the login fails, and removes nothing when the link is lost in the middle of a sync.
/// </summary>
public class LinkMachineTests(ImportMachineFixture fx) : IClassFixture<ImportMachineFixture>
{
    private const string NeedsSql = "Set CMMS_TEST_SQL to run integration tests.";
    private static string Sql => ImportMachineFixture.Sql;
    private IServiceProvider Services => fx.Factory!.Services;

    private static string Base(Guid client) => $"/api/operator/clients/{client}/data-import";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private Task RunAsync(Guid job, Action<LegacyProgress>? observe = null) => ImportMachineWork.RunJobAsync(Services, job, observe, CancellationToken.None);

    /// <summary>A job the console queued, started as the scheduler starts it (it marks the job starting), then run by the machine.</summary>
    private async Task RunQueuedAsync(Guid job, Action<LegacyProgress>? observe = null)
    {
        await DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters().Where(j => j.Id == job && (j.Status == LegacyJobStatus.Queued || j.Status == LegacyJobStatus.Waiting))
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, LegacyJobStatus.Starting).SetProperty(j => j.StartedAt, DateTimeOffset.UtcNow)));
        await RunAsync(job, observe);
    }

    private async Task<HttpClient> OwnerAsync() => await SignedInAsync(fx, await OperatorAsync(fx, OperatorRole.Owner));

    /// <summary>A new organization with nothing in it (registered only), not being set up.</summary>
    private async Task<Guid> BareClientAsync()
    {
        var c = fx.Client();
        await Ok(await c.PostAsJsonAsync("/api/auth/register", new { organizationName = "Link Co", fullName = "Admin", email = Addr("link"), password = "Passw0rd!x" }));
        return (await Ok(await c.GetAsync("/api/auth/me"))).GetProperty("tenant").GetProperty("id").GetGuid();
    }

    /// <summary>
    /// The link's details for the connection string <paramref name="cs"/>, as an Owner types them. The server is given by its address, not its
    /// name, so the tests can look for it in everything the machine writes without meeting it by chance.
    /// </summary>
    private sealed record Details(string Server, int Port, string Database, string Login, string Password);

    private static Details DetailsOf(string cs, string? password = null)
    {
        var b = new SqlConnectionStringBuilder(cs);
        var source = b.DataSource.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase) ? b.DataSource[4..] : b.DataSource;
        var comma = source.LastIndexOf(',');
        var host = comma < 0 ? source : source[..comma];
        var port = comma < 0 ? 1433 : int.Parse(source[(comma + 1)..], CultureInfo.InvariantCulture);
        var address = Dns.GetHostAddresses(host).First(a => a.AddressFamily == AddressFamily.InterNetwork).ToString();
        return new Details(address, port, b.InitialCatalog, b.UserID, password ?? b.Password);
    }

    /// <summary>Saves the client's link the console's way (<c>PUT /link</c>) and returns the link's id.</summary>
    private async Task<Guid> LinkAsync(HttpClient owner, Guid client, Details d)
    {
        var r = await owner.PutAsJsonAsync($"{Base(client)}/link", new { server = d.Server, port = d.Port, database = d.Database, login = d.Login, password = d.Password });
        Assert.True(r.StatusCode == HttpStatusCode.NoContent, $"expected 204, got {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await DbAsync(fx, db => db.LegacyLinks.IgnoreQueryFilters().Where(l => l.TenantId == client).Select(l => l.Id).SingleAsync());
    }

    /// <summary>A job of the link, starting (the scheduler's part done).</summary>
    private Task<Guid> JobAsync(Guid tenant, Guid link, LegacyJobKind kind, LegacyJobStatus status = LegacyJobStatus.Starting, Action<LegacyImportJob>? set = null) =>
        DbAsync(fx, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var j = new LegacyImportJob { TenantId = tenant, LinkId = link, Kind = kind, Status = status, StartedBy = "Owner Person", CreatedAt = now, StartedAt = now };
            set?.Invoke(j);
            db.LegacyImportJobs.Add(j);
            await db.SaveChangesAsync();
            return j.Id;
        });

    /// <summary>A check of the link that passed, measuring 1 MB (the import's rule only asks that one passed since the link was saved).</summary>
    private Task<Guid> PassedCheckAsync(Guid tenant, Guid link) => JobAsync(tenant, link, LegacyJobKind.Check, LegacyJobStatus.Done, j =>
    {
        j.MeasuredMb = 1;
        j.FinishedAt = j.NotifiedAt = DateTimeOffset.UtcNow;
    });

    private Task<LegacyImportJob> RowAsync(Guid id) => DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters().AsNoTracking().SingleAsync(j => j.Id == id));

    private static async Task<LegacyImportJob> DoneAsync(Task<LegacyImportJob> row)
    {
        var job = await row;
        Assert.True(job.Status == LegacyJobStatus.Done, $"{job.Kind} ended {job.Status}: {job.Error}");
        return job;
    }

    private static LegacyReport ReportOf(LegacyImportJob job) => JsonSerializer.Deserialize<LegacyReport>(job.ReportJson!, Web)!;

    private Task<int> AssetsAsync(Guid client) => DbAsync(fx, db => db.Assets.IgnoreQueryFilters().CountAsync(a => a.TenantId == client && !a.IsDeleted));

    /// <summary>Whether the client's record made from the 4CSQL key <paramref name="legacyRef"/> is removed (soft-deleted).</summary>
    private Task<bool> AssetRemovedAsync(Guid client, string legacyRef) =>
        DbAsync(fx, db => db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == client && a.LegacyRef == legacyRef).Select(a => a.IsDeleted).SingleAsync());

    private Task<bool> WorkOrderRemovedAsync(Guid client, string legacyRef) =>
        DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.TenantId == client && w.LegacyRef == legacyRef).Select(w => w.IsDeleted).SingleAsync());

    private Task ShadowOnAsync(Guid client) =>
        DbAsync(fx, db => db.Tenants.Where(t => t.Id == client).ExecuteUpdateAsync(s => s.SetProperty(t => t.ShadowSince, DateTimeOffset.UtcNow.AddDays(-1))));

    private Task<List<OperatorLogEntry>> LogAsync(Guid client) =>
        DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == client).OrderBy(e => e.At).ToListAsync());

    private static async Task<string> Refused(HttpResponseMessage r, HttpStatusCode status)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("title").GetString()!;
    }

    private static Task<HttpResponseMessage> CheckAsync(HttpClient owner, Guid client, bool fromLink) => owner.PostAsJsonAsync($"{Base(client)}/check", new { fromLink });
    private static Task<HttpResponseMessage> ImportAsync(HttpClient owner, Guid client, bool fromLink) => owner.PostAsJsonAsync($"{Base(client)}/import", new { fromLink });

    /// <summary>
    /// A client imported from its link: saved, a passed check, then an import run by the machine. The client is in setup with the synthetic
    /// database's 120 assets.
    /// </summary>
    private async Task<(Guid Client, Guid Link)> ImportedAsync(Details d)
    {
        var owner = await OwnerAsync();
        var client = await BareClientAsync();
        var link = await LinkAsync(owner, client, d);
        await PassedCheckAsync(client, link);
        var import = await JobAsync(client, link, LegacyJobKind.Import);
        await RunAsync(import);
        await DoneAsync(RowAsync(import));
        Assert.Equal(120, await AssetsAsync(client));
        return (client, link);
    }

    // ---------------- The rule of a sync: no database needed ----------------

    [Fact]
    public void Can_sync_refuses_in_order()
    {
        var since = DateTimeOffset.UtcNow.AddDays(-1);
        var ok = new LegacySyncFacts(Active: true, State: SubscriptionState.Active, WentLiveAt: null, ShadowSince: since, LinkSaved: true, UsedMb: 1000, LimitMb: 9216, LastCheckMb: 500);
        Assert.Null(LegacyImportRules.CanSync(ok));

        // Each refusal wins over every one after it: not writable, live, shadow off, no link, then room.
        var all = ok with { Active = false, WentLiveAt = since, ShadowSince = null, LinkSaved = false, UsedMb = 9216 };
        Assert.Equal(NotWritable, LegacyImportRules.CanSync(all));
        Assert.Equal(NotWritable, LegacyImportRules.CanSync(ok with { State = SubscriptionState.ReadOnly }));
        Assert.Equal(AlreadyLive, LegacyImportRules.CanSync(all with { Active = true }));
        Assert.Equal(NotShadow, LegacyImportRules.CanSync(all with { Active = true, WentLiveAt = null }));
        Assert.Equal(NoLink, LegacyImportRules.CanSync(all with { Active = true, WentLiveAt = null, ShadowSince = since }));
        Assert.Equal("This import needs about 0.0 GB; the database has 0.0 GB left under its limit.",
            LegacyImportRules.CanSync(all with { Active = true, WentLiveAt = null, ShadowSince = since, LinkSaved = true }));

        // D15: what is used now, plus the larger of 50 MB and a tenth of the last check, within the limit.
        Assert.Null(LegacyImportRules.CanSync(ok with { UsedMb = 9216 - 50 }));
        Assert.NotNull(LegacyImportRules.CanSync(ok with { UsedMb = 9216 - 49 }));
        Assert.Null(LegacyImportRules.CanSync(ok with { LastCheckMb = 2000, UsedMb = 9216 - 200 }));
        Assert.Equal("This import needs about 0.2 GB; the database has 0.2 GB left under its limit.",
            LegacyImportRules.CanSync(ok with { LastCheckMb = 2000, UsedMb = 9216 - 199 }));

        Assert.Equal("Shadow sync is off for this client.", NotShadow);
        Assert.Equal("Save the live link first.", NoLink);
        Assert.Equal("Check the data from the live link first.", LinkNotChecked);
    }

    // ---------------- The machine and the link ----------------

    [SkippableFact]
    public async Task Test_link_reports_the_facts()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            var owner = await OwnerAsync();
            var client = await BareClientAsync();
            var support = await SignedInAsync(fx, await OperatorAsync(fx, OperatorRole.Support));

            // Without a link there is nothing to test; Support tests nothing.
            Assert.Equal(NoLink, await Refused(await owner.PostAsync($"{Base(client)}/link/test", null), HttpStatusCode.BadRequest));
            var link = await LinkAsync(owner, client, DetailsOf(await LegacyKit.ReaderAsync(source)));
            Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync($"{Base(client)}/link/test", null)).StatusCode);

            // An Owner queues the test: a TestLink job that reads the link, logged with no details.
            var id = Id(await Ok(await owner.PostAsync($"{Base(client)}/link/test", null)));
            var queued = await RowAsync(id);
            Assert.Equal((LegacyJobKind.TestLink, (Guid?)link, (Guid?)null), (queued.Kind, queued.LinkId, queued.BackupId));
            Assert.Single(await LogAsync(client), e => e.Action == "LegacyLinkTested");

            await RunQueuedAsync(id);
            var job = await DoneAsync(RowAsync(id));
            var facts = JsonSerializer.Deserialize<LinkFacts>(job.ReportJson!, Web)!;
            Assert.Equal(new SqlConnectionStringBuilder(source).InitialCatalog, facts.Database);
            Assert.True(facts.SizeMb > 0, $"{facts.SizeMb} MB");
            Assert.False(facts.Snapshot); // the synthetic database doesn't allow snapshot isolation, and CMX never switches it on
            Assert.Equal("6.108.1.1", facts.LegacyVersion);
            Assert.Matches(@"^\d+\.\d+\.\d+", facts.SqlVersion);
            Assert.False(string.IsNullOrWhiteSpace(facts.Edition));
            // An Owner sees the facts in the link's part of the page; the test wrote nothing to the client.
            var shown = (await Ok(await owner.GetAsync($"{Base(client)}/link"))).GetProperty("lastTest");
            Assert.Equal("Done", shown.GetProperty("status").GetString());
            Assert.Equal(facts.Database, shown.GetProperty("facts").GetProperty("database").GetString());
            Assert.Equal(0, await AssetsAsync(client));
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    [SkippableFact]
    public async Task A_writer_login_is_refused()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            var owner = await OwnerAsync();
            var client = await BareClientAsync();
            // The fixture's own login (sa): it could change the database, so nothing is read with it, not even by a check.
            var link = await LinkAsync(owner, client, DetailsOf(source));
            foreach (var kind in new[] { LegacyJobKind.TestLink, LegacyJobKind.Check })
            {
                var id = await JobAsync(client, link, kind);
                await RunAsync(id);
                var job = await RowAsync(id);
                Assert.Equal((LegacyJobStatus.Failed, LinkCanWrite), (job.Status, job.Error));
                Assert.Null(job.ReportJson);
            }
            Assert.Equal(0, await AssetsAsync(client));
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    [SkippableFact]
    public async Task A_wrong_password_fails_cleanly_and_says_nothing_secret()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            var owner = await OwnerAsync();
            var client = await BareClientAsync();
            var reader = DetailsOf(await LegacyKit.ReaderAsync(source));
            var wrong = reader with { Password = "Wr0ng;Pass='" + Guid.NewGuid().ToString("N") };
            var link = await LinkAsync(owner, client, wrong);
            var logged = fx.Logs.Count;

            var id = await JobAsync(client, link, LegacyJobKind.TestLink);
            await RunAsync(id);
            var job = await RowAsync(id);
            Assert.Equal((LegacyJobStatus.Failed, LinkLoginFailed), (job.Status, job.Error));
            // The machine logs which failure it was, as D12's line, and nothing of SQL Server's own words.
            var log = string.Join('\n', fx.Logs.Text.Split('\n').Skip(logged));
            Assert.Contains("link failed: LinkLoginFailed (SQL error 18456)", log);

            var page = await (await owner.GetAsync(Base(client))).Content.ReadAsStringAsync();
            var shown = await (await owner.GetAsync($"{Base(client)}/jobs/{id}")).Content.ReadAsStringAsync();
            var linkPart = await (await owner.GetAsync($"{Base(client)}/link")).Content.ReadAsStringAsync();
            Assert.Contains(LinkLoginFailed, page);
            foreach (var secret in new[] { wrong.Server, wrong.Login, wrong.Password, reader.Password })
                foreach (var text in new[] { job.Error!, fx.Logs.Text, page, shown, linkPart })
                    Assert.DoesNotContain(secret, text);
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    /// <summary>
    /// A table the link can't read, on a connection that stays open, is skipped, and the report says which in fixed words (D12, R27): never SQL
    /// Server's own, which can name the login. Here 4CSQL's <c>employees</c> is a view into a database the reader login can't enter, so its read
    /// fails with error 916 ("The server principal "&lt;login&gt;" is not able to access the database ...").
    /// </summary>
    [SkippableFact]
    public async Task A_skipped_table_says_nothing_of_the_login()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        var walled = new SqlConnectionStringBuilder(source) { InitialCatalog = $"Synthetic4Csql_{Guid.NewGuid():N}" }.ConnectionString;
        var walledName = new SqlConnectionStringBuilder(walled).InitialCatalog;
        try
        {
            await ImportMachineFixture.ExecAsync($"CREATE DATABASE [{walledName}]");
            await LegacyKit.ExecAsync(source, $"SELECT * INTO [{walledName}].dbo.employees FROM employees; DROP TABLE employees;");
            await LegacyKit.ExecAsync(source, $"CREATE VIEW employees AS SELECT * FROM [{walledName}].dbo.employees;");
            var reader = DetailsOf(await LegacyKit.ReaderAsync(source));
            var client = await BareClientAsync();
            var link = await LinkAsync(await OwnerAsync(), client, reader);

            var check = await JobAsync(client, link, LegacyJobKind.Check);
            await RunAsync(check);
            var job = await DoneAsync(RowAsync(check));
            Assert.DoesNotContain(reader.Login, job.ReportJson!, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Legacy query of employees skipped, treated as empty (SQL error 916)", ReportOf(job).Warnings);
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
            await Synthetic4Csql.DropAsync(walled);
        }
    }

    [SkippableFact]
    public async Task Check_then_import_from_the_link()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            var owner = await OwnerAsync();
            var client = await BareClientAsync();
            var reader = DetailsOf(await LegacyKit.ReaderAsync(source));
            var link = await LinkAsync(owner, client, reader);

            // An import from the link needs a check of it first.
            Assert.Equal(LinkNotChecked, await Refused(await ImportAsync(owner, client, fromLink: true), HttpStatusCode.BadRequest));

            // The check reads the link into the machine's own empty database, measures, and writes nothing to the client.
            var check = Id(await Ok(await CheckAsync(owner, client, fromLink: true)));
            var queued = await RowAsync(check);
            Assert.Equal((LegacyJobKind.Check, (Guid?)link, (Guid?)null), (queued.Kind, queued.LinkId, queued.BackupId));
            await RunQueuedAsync(check);
            var checkedJob = await DoneAsync(RowAsync(check));
            Assert.True(checkedJob.MeasuredMb > 0, $"{checkedJob.MeasuredMb} MB");
            Assert.Equal(120, ReportOf(checkedJob).Counts["Asset"].Created);
            Assert.False(ReportOf(checkedJob).Mirror);
            Assert.Equal(0, await AssetsAsync(client));
            // The client's page shows the link's check as it shows a backup's.
            var view = await Ok(await owner.GetAsync(Base(client)));
            Assert.Equal(check, view.GetProperty("linkCheck").GetProperty("id").GetGuid());
            Assert.Equal(link, view.GetProperty("jobs").EnumerateArray().Single(j => j.GetProperty("id").GetGuid() == check).GetProperty("linkId").GetGuid());
            var shown = await Ok(await owner.GetAsync($"{Base(client)}/jobs/{check}"));
            Assert.Equal(120, shown.GetProperty("report").GetProperty("counts").GetProperty("Asset").GetProperty("created").GetInt32());

            // The import: the client goes into setup and holds the 4CSQL data.
            var import = Id(await Ok(await ImportAsync(owner, client, fromLink: true)));
            Assert.Equal((LegacyJobKind.Import, (Guid?)link), ((await RowAsync(import)).Kind, (await RowAsync(import)).LinkId));
            await RunQueuedAsync(import);
            var imported = await DoneAsync(RowAsync(import));
            Assert.False(ReportOf(imported).Mirror);
            Assert.Equal(120, await AssetsAsync(client));
            Assert.NotNull(await DbAsync(fx, db => db.Tenants.Where(t => t.Id == client).Select(t => t.SetupSince).SingleAsync()));

            // D5: a link saved again (a new password, another database) asks for a new check before the next import.
            await LinkAsync(owner, client, reader);
            Assert.Equal(LinkNotChecked, await Refused(await ImportAsync(owner, client, fromLink: true), HttpStatusCode.BadRequest));
            // The machine holds to it too: an import queued before the change is refused when it starts.
            var late = await JobAsync(client, link, LegacyJobKind.Import);
            await RunAsync(late);
            Assert.Equal((LegacyJobStatus.Failed, LinkNotChecked), ((await RowAsync(late)).Status, (await RowAsync(late)).Error));
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    [SkippableFact]
    public async Task A_sync_mirrors_and_counts()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            var (client, link) = await ImportedAsync(DetailsOf(await LegacyKit.ReaderAsync(source)));
            await LegacyKit.ExecAsync(source, "DELETE FROM workorders WHERE WorkorderNo = N'W0300';");

            // A sync runs only while shadow sync is on.
            var off = await JobAsync(client, link, LegacyJobKind.Sync);
            await RunAsync(off);
            Assert.Equal((LegacyJobStatus.Failed, NotShadow), ((await RowAsync(off)).Status, (await RowAsync(off)).Error));
            Assert.False(await WorkOrderRemovedAsync(client, "wo:W0300"));

            await ShadowOnAsync(client);
            var id = await JobAsync(client, link, LegacyJobKind.Sync);
            await RunAsync(id);
            var report = ReportOf(await DoneAsync(RowAsync(id)));
            Assert.True(report.Mirror);
            Assert.Empty(report.Held);
            Assert.Equal(1, report.Counts["Work order"].Removed);
            Assert.All(report.Counts.Where(c => c.Key != "Work order"), c => Assert.Equal(0, c.Value.Removed));
            Assert.True(await WorkOrderRemovedAsync(client, "wo:W0300"));
            // The comparison is built as an import builds it, and CMX matches 4CSQL everywhere.
            Assert.Equal(12, report.Comparison.Count);
            Assert.All(report.Comparison, r => Assert.True(r.Matches, $"{r.Key}: 4CSQL {r.Source}, CMX {r.Cmx}"));
            Assert.Equal(299m, report.Comparison.Single(r => r.Key == "workOrders").Source);
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    /// <summary>
    /// Cuts the link in the middle of a read (M3-2): it takes an exclusive lock on <c>workorders</c> (as the server's sysadmin, on the synthetic
    /// database only; it changes nothing and rolls back), waits until the reader login's query of that table is blocked on the lock, then KILLs that
    /// session. The read is under way when the session dies, so the connection is no longer open when the error reaches <c>Legacy.Try</c>.
    /// </summary>
    private sealed class LinkCutter(string source, string login) : IAsyncDisposable
    {
        private SqlConnection? _hold;
        private Task? _cutting;

        /// <summary>The reader's session that was killed while its query waited on the lock; null when none was found.</summary>
        public short? Killed { get; private set; }

        /// <summary>The watch, ended once the session was killed (or none was found in a minute) and the lock let go.</summary>
        public Task Finished => _cutting ?? Task.CompletedTask;

        /// <summary>Takes the lock now (on the importer's own thread, before its next read), and starts watching for the blocked read.</summary>
        public void Start()
        {
            if (_hold is not null) return;
            _hold = new SqlConnection(source);
            _hold.Open();
            short holder;
            using (var take = new SqlCommand("BEGIN TRAN; SELECT COUNT(*) FROM workorders WITH (TABLOCKX, HOLDLOCK); SELECT @@SPID;", _hold))
            using (var r = take.ExecuteReader())
            {
                r.NextResult();
                r.Read();
                holder = r.GetInt16(0);
            }
            _cutting = CutAsync(holder);
        }

        private async Task CutAsync(short holder)
        {
            try
            {
                await using var c = new SqlConnection(ImportMachineFixture.Master);
                await c.OpenAsync();
                for (var waited = 0; waited < 600 && Killed is null; waited++)
                {
                    await using var find = new SqlCommand(
                        "SELECT TOP 1 r.session_id FROM sys.dm_exec_requests r JOIN sys.dm_exec_sessions s ON s.session_id = r.session_id " +
                        "WHERE s.login_name = @login AND r.blocking_session_id = @holder", c);
                    find.Parameters.AddWithValue("@login", login);
                    find.Parameters.AddWithValue("@holder", holder);
                    if (await find.ExecuteScalarAsync() is short victim)
                    {
                        await using var kill = new SqlCommand($"KILL {victim}", c);
                        await kill.ExecuteNonQueryAsync();
                        Killed = victim;
                    }
                    else await Task.Delay(100);
                }
            }
            finally
            {
                await using var end = new SqlCommand("IF @@TRANCOUNT > 0 ROLLBACK;", _hold);
                await end.ExecuteNonQueryAsync();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Finished;
            if (_hold is not null) await _hold.DisposeAsync();
        }
    }

    [SkippableFact]
    public async Task A_sync_that_loses_the_link_removes_nothing()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            var reader = DetailsOf(await LegacyKit.ReaderAsync(source));
            var (client, link) = await ImportedAsync(reader);
            await ShadowOnAsync(client);
            // A118 goes from 4CSQL with the work orders and the request that name it, so nothing that stays uses it.
            await LegacyKit.ExecAsync(source, "DELETE FROM assets WHERE AssetNumber = N'A118'; DELETE FROM workorders WHERE WorkorderNo IN (N'W0118', N'W0238'); " +
                "DELETE FROM worequest WHERE RequestNo = N'R0118';");
            var logged = fx.Logs.Count;

            // The link dies while the work pass reads work orders (the importer's "People and requests" stage).
            await using (var cutter = new LinkCutter(source, reader.Login))
            {
                string? last = null;
                var id = await JobAsync(client, link, LegacyJobKind.Sync);
                await RunAsync(id, p =>
                {
                    last = p.Stage;
                    if (p.Stage == "People and requests") cutter.Start();
                });
                await cutter.Finished;
                Assert.NotNull(cutter.Killed); // the read was waiting on the lock when its session was killed
                var job = await RowAsync(id);
                Assert.Equal((LegacyJobStatus.Failed, LinkUnreachable), (job.Status, job.Error));
                Assert.Null(job.ReportJson);
                Assert.Equal("People and requests", last); // no later stage started, the Remove stage least of all
            }
            // A SqlException reached the machine (Legacy.Try rethrew it: the connection was no longer open), not the closed-connection check.
            var log = string.Join('\n', fx.Logs.Text.Split('\n').Skip(logged));
            Assert.Matches(new Regex(@"link failed: LinkUnreachable \(SQL error -?\d+\)"), log);
            Assert.False(log.Contains(reader.Login, StringComparison.OrdinalIgnoreCase) || log.Contains(reader.Server, StringComparison.Ordinal), "the log names the link's login or server");
            Assert.False(await AssetRemovedAsync(client, "asset:A118"));
            Assert.False(await WorkOrderRemovedAsync(client, "wo:W0118"));
            Assert.Equal(120, await AssetsAsync(client));

            // The next sync reads everything and removes it.
            var next = await JobAsync(client, link, LegacyJobKind.Sync);
            await RunAsync(next);
            var report = ReportOf(await DoneAsync(RowAsync(next)));
            Assert.Equal(1, report.Counts["Asset"].Removed);
            Assert.True(await AssetRemovedAsync(client, "asset:A118"));
            Assert.True(await WorkOrderRemovedAsync(client, "wo:W0118"));
            Assert.Equal(119, await AssetsAsync(client));
        }
        finally { await Synthetic4Csql.DropAsync(source); }
    }

    [SkippableFact]
    public async Task Mixed_sources_are_refused()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        var owner = await OwnerAsync();
        var client = await BareClientAsync();
        // Nothing to read from the link before it is saved.
        Assert.Equal(NoLink, await Refused(await CheckAsync(owner, client, fromLink: true), HttpStatusCode.BadRequest));
        Assert.Equal(NoLink, await Refused(await ImportAsync(owner, client, fromLink: true), HttpStatusCode.BadRequest));
        // The link is never opened here: nothing below runs on the machine.
        var link = await LinkAsync(owner, client, new Details("10.9.8.7", 1433, "FourC", "ofoq_ro", "S3cret;x"));

        // D6, while shadow sync is on: a backup is neither checked nor imported, the link isn't imported (a sync does that), and the link can be checked.
        await ShadowOnAsync(client);
        Assert.Equal(StopShadowFirst, await Refused(await owner.PostAsync($"{Base(client)}/check", null), HttpStatusCode.BadRequest));
        Assert.Equal(StopShadowFirst, await Refused(await CheckAsync(owner, client, fromLink: false), HttpStatusCode.BadRequest));
        Assert.Equal(StopShadowFirst, await Refused(await ImportAsync(owner, client, fromLink: false), HttpStatusCode.BadRequest));
        Assert.Equal(UseSyncNow, await Refused(await ImportAsync(owner, client, fromLink: true), HttpStatusCode.BadRequest));
        Assert.Empty(await DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters().Where(j => j.TenantId == client).ToListAsync()));

        var check = Id(await Ok(await CheckAsync(owner, client, fromLink: true)));
        var job = await RowAsync(check);
        Assert.Equal((LegacyJobKind.Check, LegacyJobStatus.Queued, (Guid?)link, (Guid?)null), (job.Kind, job.Status, job.LinkId, job.BackupId));
        var logged = (await LogAsync(client)).Single(e => e.Action == "LegacyCheckQueued");
        Assert.DoesNotContain("10.9.8.7", logged.Changes ?? "");
    }

    /// <summary>A secrets store whose reads fail as AWS's does when the role may not read the secret: its words name the secret and the account.</summary>
    private sealed class UnreadableSecrets(ILegacyLinkSecrets inner) : ILegacyLinkSecrets
    {
        public const string Words = "User arn:aws:sts::000000000000:assumed-role/qz-task is not authorized to perform GetSecretValue on cmms/legacy-link/qz-words";
        public Task<string> SaveAsync(Guid organizationId, LegacyLinkDetails details, CancellationToken ct) => inner.SaveAsync(organizationId, details, ct);
        public Task<LegacyLinkDetails?> ReadAsync(string secretName, CancellationToken ct) => throw new Amazon.SecretsManager.AmazonSecretsManagerException(Words);
        public Task DeleteAsync(string secretName, CancellationToken ct) => inner.DeleteAsync(secretName, ct);
    }

    /// <summary>The app's services with the secrets store swapped (keyed services, which the machine asks for, still reach the app's).</summary>
    private sealed class SwappedSecrets(IServiceProvider inner, ILegacyLinkSecrets secrets) : IServiceProvider, IKeyedServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(ILegacyLinkSecrets) ? secrets : inner.GetService(serviceType);
        public object? GetKeyedService(Type serviceType, object? serviceKey) => ((IKeyedServiceProvider)inner).GetKeyedService(serviceType, serviceKey);
        public object GetRequiredKeyedService(Type serviceType, object? serviceKey) => ((IKeyedServiceProvider)inner).GetRequiredKeyedService(serviceType, serviceKey);
    }

    [SkippableFact]
    public async Task A_secrets_store_that_fails_ends_the_job_with_a_fixed_text()
    {
        Skip.IfNot(fx.Enabled, NeedsSql);
        var owner = await OwnerAsync();
        var client = await BareClientAsync();
        // The link is never opened: the read of its details fails first.
        var link = await LinkAsync(owner, client, new Details("10.9.8.7", 1433, "FourC", "ofoq_ro", "S3cret;x"));
        var id = await JobAsync(client, link, LegacyJobKind.TestLink);
        var logged = fx.Logs.Count;

        await ImportMachineWork.RunJobAsync(new SwappedSecrets(Services, new UnreadableSecrets(Services.GetRequiredService<ILegacyLinkSecrets>())), id, null, CancellationToken.None);

        var job = await RowAsync(id);
        Assert.Equal((LegacyJobStatus.Failed, LinkUnreadable), (job.Status, job.Error));
        Assert.Equal("The link's saved details couldn't be read. Save the link again.", LinkUnreadable);
        var shown = await (await owner.GetAsync($"{Base(client)}/jobs/{id}")).Content.ReadAsStringAsync() + await (await owner.GetAsync(Base(client))).Content.ReadAsStringAsync();
        foreach (var text in new[] { job.Error!, shown })
            Assert.DoesNotContain("qz-", text);
        // The store's own words go to the server log only, with the exception's type.
        var log = string.Join('\n', fx.Logs.Text.Split('\n').Skip(logged));
        Assert.Contains("AmazonSecretsManagerException", log);
        Assert.Contains(UnreadableSecrets.Words, log);
        foreach (var secret in new[] { "10.9.8.7", "ofoq_ro", "S3cret;x" })
            Assert.DoesNotContain(secret, log);
    }
}
