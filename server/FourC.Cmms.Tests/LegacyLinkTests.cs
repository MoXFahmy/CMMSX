using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Platform;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static FourC.Cmms.Api.Features.LegacyImportTexts;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;

namespace FourC.Cmms.Tests;

/// <summary>Everything the app logs in a test host: every line with its exception, for tests that look for what must never be there.</summary>
public sealed class CapturedLogs : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _lines = new();

    public int Count => _lines.Count;
    public string Text => string.Join('\n', _lines);

    public ILogger CreateLogger(string categoryName) => new Capture(categoryName, _lines);
    public void Dispose() { }

    private sealed class Capture(string category, ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue($"{category}: {formatter(state, exception)} {exception}");
    }
}

/// <summary>The app with its log captured. The secrets store is the folder one (no imports bucket here), under the fixture's own folder.</summary>
public sealed class LegacyLinkFixture : ApiFixture
{
    public CapturedLogs Logs { get; } = new();

    protected override void Configure(IWebHostBuilder b) => b.ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(Logs));
}

/// <summary>
/// A client's live link to its 4CSQL database (0.45.0, Task 8): an Owner saves it, the details live only in the secrets store, and nobody
/// else sees them; a practice copy uses another client's link; removing it follows D4; a shadow client keeps it.
/// </summary>
public class LegacyLinkTests(LegacyLinkFixture fx) : IClassFixture<LegacyLinkFixture>
{
    private const string Server = "10.9.8.7", Login = "ofoq_ro", Password = "S3cret;x";
    private static readonly string[] Secret = [Server, Login, Password];

    private static string Base(Guid client) => $"/api/operator/clients/{client}/data-import";
    private static string SecretOf(Guid client) => $"cmms/legacy-link/{client}";

    private static object Details(string server = Server, int? port = 1433, string database = "FourC", string login = Login, string password = Password) =>
        new { server, port, database, login, password };

    private ILegacyLinkSecrets Secrets => fx.Factory!.Services.GetRequiredService<ILegacyLinkSecrets>();

    private static async Task<string> Title(HttpResponseMessage r) =>
        JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString()!;

    private static async Task<string> Refused(HttpResponseMessage r, HttpStatusCode status)
    {
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await Title(r);
    }

    private static async Task SavedAsync(HttpResponseMessage r) => Assert.True(r.StatusCode == HttpStatusCode.NoContent, $"expected 204, got {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");

    private async Task<HttpClient> ConsoleAsync(OperatorRole role = OperatorRole.Owner) => await SignedInAsync(fx, await OperatorAsync(fx, role));

    private static Task<HttpResponseMessage> SaveAsync(HttpClient c, Guid client, object? details = null) => c.PutAsJsonAsync($"{Base(client)}/link", details ?? Details());

    private Task<LegacyLink?> RowAsync(Guid client) => DbAsync(fx, db => db.LegacyLinks.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(l => l.TenantId == client));

    private Task<List<OperatorLogEntry>> LogAsync(Guid client) =>
        DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == client).OrderBy(e => e.At).ToListAsync());

    private Task MakePracticeAsync(Guid client) => DbAsync(fx, db => db.Tenants.Where(t => t.Id == client).ExecuteUpdateAsync(s => s.SetProperty(t => t.Practice, true)));

    /// <summary>A client with a link of its own, saved the way the console saves it.</summary>
    private async Task<Loop.Org> LinkedClientAsync(HttpClient owner)
    {
        var org = await OrgAsync(fx, emailOn: false);
        await SavedAsync(await SaveAsync(owner, org.Tenant));
        return org;
    }

    private Task<Guid> JobAsync(Guid tenant, Guid link, LegacyJobKind kind, LegacyJobStatus status, DateTimeOffset? finished, string? report = null) => DbAsync(fx, async db =>
    {
        var j = new LegacyImportJob
        {
            TenantId = tenant, LinkId = link, Kind = kind, Status = status, StartedBy = "Owner Person", CreatedAt = DateTimeOffset.UtcNow, FinishedAt = finished, ReportJson = report,
        };
        db.LegacyImportJobs.Add(j);
        await db.SaveChangesAsync();
        return j.Id;
    });

    [SkippableFact]
    public async Task The_view_keeps_syncs_in_their_own_list_so_they_never_push_an_import_out_of_the_jobs()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var org = await LinkedClientAsync(owner);
        var link = (await RowAsync(org.Tenant))!.Id;
        var start = DateTimeOffset.UtcNow.AddDays(-2);
        var import = await DbAsync(fx, async db =>
        {
            for (var i = 0; i < 32; i++)
                db.LegacyImportJobs.Add(new LegacyImportJob
                {
                    TenantId = org.Tenant, LinkId = link, Kind = LegacyJobKind.Sync, Status = LegacyJobStatus.Done, StartedBy = "Nightly sync",
                    CreatedAt = start.AddMinutes(i), FinishedAt = start.AddMinutes(i).AddSeconds(30),
                });
            var j = new LegacyImportJob
            {
                TenantId = org.Tenant, LinkId = link, Kind = LegacyJobKind.Import, Status = LegacyJobStatus.Done, StartedBy = "Owner Person",
                CreatedAt = start.AddMinutes(60), FinishedAt = start.AddMinutes(61),
            };
            db.LegacyImportJobs.Add(j);
            await db.SaveChangesAsync();
            return j.Id;
        });

        var view = await Ok(await owner.GetAsync(Base(org.Tenant)));
        var jobs = view.GetProperty("jobs").EnumerateArray().ToList();
        Assert.Equal(import, Id(Assert.Single(jobs)));
        Assert.DoesNotContain(jobs, j => j.GetProperty("kind").GetString() == "Sync");
        var syncs = view.GetProperty("syncs").EnumerateArray().ToList();
        Assert.Equal(30, syncs.Count);
        Assert.All(syncs, j => Assert.Equal("Sync", j.GetProperty("kind").GetString()));
        // The newest 30 of the 32, newest first.
        Assert.Equal(syncs.Select(j => j.GetProperty("createdAt").GetDateTimeOffset()).OrderByDescending(t => t), syncs.Select(j => j.GetProperty("createdAt").GetDateTimeOffset()));
        Assert.Equal(start.AddMinutes(31), syncs[0].GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(start.AddMinutes(2), syncs[^1].GetProperty("createdAt").GetDateTimeOffset());
        // What was last used still counts the syncs.
        Assert.NotEqual(JsonValueKind.Null, view.GetProperty("link").GetProperty("lastUsedAt").ValueKind);
    }

    [SkippableFact]
    public async Task Owner_saves_support_sees_only_that_it_exists()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var op = await OperatorAsync(fx, OperatorRole.Owner);
        var owner = await SignedInAsync(fx, op);
        var support = await ConsoleAsync(OperatorRole.Support);

        // Nothing saved yet.
        var none = await Ok(await support.GetAsync($"{Base(org.Tenant)}/link"));
        Assert.False(none.GetProperty("saved").GetBoolean());
        Assert.Equal(JsonValueKind.Null, none.GetProperty("savedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, none.GetProperty("lastTest").ValueKind);

        await SavedAsync(await SaveAsync(owner, org.Tenant));

        // The details are in the secrets store, whole; the row names the secret and holds no details.
        Assert.Equal(new LegacyLinkDetails(Server, 1433, "FourC", Login, Password), await Secrets.ReadAsync(SecretOf(org.Tenant), CancellationToken.None));
        var row = (await RowAsync(org.Tenant))!;
        Assert.Equal((SecretOf(org.Tenant), (Guid?)null, "Owner Person", (Guid?)op.Id), (row.SecretName, row.SharedFromTenantId, row.SavedBy, row.SavedById));
        var columns = await DbAsync(fx, db => Task.FromResult(db.Model.FindEntityType(typeof(LegacyLink))!.GetProperties().Select(p => p.Name).ToList()));
        Assert.DoesNotContain(columns, c => c is "Server" or "Port" or "Database" or "Login" or "Password" or "UserName" or "Details");
        var rowJson = JsonSerializer.Serialize(row);
        foreach (var s in Secret) Assert.DoesNotContain(s, rowJson);

        // Jobs of the link: what was last used counts a check, import or sync that ended; the newest test is the test.
        var now = DateTimeOffset.UtcNow;
        await JobAsync(org.Tenant, row.Id, LegacyJobKind.Check, LegacyJobStatus.Done, now.AddHours(-3));
        var newestUse = now.AddHours(-1);
        await JobAsync(org.Tenant, row.Id, LegacyJobKind.Sync, LegacyJobStatus.Failed, newestUse);
        await JobAsync(org.Tenant, row.Id, LegacyJobKind.TestLink, LegacyJobStatus.Done, now.AddMinutes(-30), """{"serverVersion":"15.0.4","databaseMb":812}""");
        await JobAsync(org.Tenant, row.Id, LegacyJobKind.Import, LegacyJobStatus.Queued, null); // not ended

        var asOwner = await Ok(await owner.GetAsync($"{Base(org.Tenant)}/link"));
        Assert.True(asOwner.GetProperty("saved").GetBoolean());
        Assert.Equal("Owner Person", asOwner.GetProperty("savedBy").GetString());
        Assert.Equal(JsonValueKind.Null, asOwner.GetProperty("sharedFrom").ValueKind);
        Assert.Equal(newestUse.ToUnixTimeMilliseconds(), asOwner.GetProperty("lastUsedAt").GetDateTimeOffset().ToUnixTimeMilliseconds());
        var test = asOwner.GetProperty("lastTest");
        Assert.Equal("Done", test.GetProperty("status").GetString());
        Assert.Equal("15.0.4", test.GetProperty("facts").GetProperty("serverVersion").GetString());

        // Support sees that a link exists, who saved it and when, and whether the last test passed: no facts.
        var asSupport = await Ok(await support.GetAsync($"{Base(org.Tenant)}/link"));
        Assert.True(asSupport.GetProperty("saved").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, asSupport.GetProperty("savedAt").ValueKind);
        Assert.Equal("Done", asSupport.GetProperty("lastTest").GetProperty("status").GetString());
        Assert.False(asSupport.GetProperty("lastTest").TryGetProperty("facts", out _));
        Assert.DoesNotContain("15.0.4", asSupport.GetRawText());
        // The client page's own answer carries the same, and never a TestLink job's report for Support.
        var view = await Ok(await support.GetAsync(Base(org.Tenant)));
        Assert.True(view.GetProperty("link").GetProperty("saved").GetBoolean());
        Assert.False(view.GetProperty("link").GetProperty("lastTest").TryGetProperty("facts", out _));
        var testJob = (await DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters().AsNoTracking().SingleAsync(j => j.TenantId == org.Tenant && j.Kind == LegacyJobKind.TestLink))).Id;
        Assert.DoesNotContain("15.0.4", await (await support.GetAsync($"{Base(org.Tenant)}/jobs/{testJob}")).Content.ReadAsStringAsync());
        Assert.Contains("15.0.4", await (await owner.GetAsync($"{Base(org.Tenant)}/jobs/{testJob}")).Content.ReadAsStringAsync());

        // Support changes nothing.
        Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(support, org.Tenant, Details(server: "10.1.1.1"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PutAsJsonAsync($"{Base(org.Tenant)}/link/shared", new { fromClientId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.DeleteAsync($"{Base(org.Tenant)}/link")).StatusCode);
        Assert.Equal(Server, (await Secrets.ReadAsync(SecretOf(org.Tenant), CancellationToken.None))!.Server);
        Assert.NotNull(await RowAsync(org.Tenant));
        // And nobody signed out of the console reaches it.
        Assert.Equal(HttpStatusCode.Unauthorized, (await fx.Client().GetAsync($"{Base(org.Tenant)}/link")).StatusCode);
    }

    [SkippableFact]
    public async Task Nothing_secret_leaks()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var owner = await ConsoleAsync();
        var texts = new List<string>();
        async Task<string> Text(HttpResponseMessage r) { var t = await r.Content.ReadAsStringAsync(); texts.Add(t); return t; }

        // The sink works: a line logged by anyone is in it.
        fx.Factory!.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Test").LogWarning("the sink sees this marker");
        Assert.Contains("the sink sees this marker", fx.Logs.Text);

        await Text(await SaveAsync(owner, org.Tenant)); // first save
        await Text(await SaveAsync(owner, org.Tenant)); // and a change
        await Text(await owner.GetAsync($"{Base(org.Tenant)}/link"));
        await Text(await owner.GetAsync(Base(org.Tenant)));
        // A refusal does not echo what was sent.
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(owner, org.Tenant, Details(port: 0))).StatusCode);
        await Text(await SaveAsync(owner, org.Tenant, Details(port: 70000)));
        await Text(await SaveAsync(owner, org.Tenant, Details(password: new string('p', 129) + Password)));
        await Text(await owner.DeleteAsync($"{Base(org.Tenant)}/link"));

        var log = (await LogAsync(org.Tenant)).Select(e => $"{e.Action}|{e.Changes}|{e.Reason}|{e.ClientName}|{e.OperatorName}").ToList();
        Assert.Contains(log, l => l.StartsWith("LegacyLinkSaved|", StringComparison.Ordinal));
        Assert.Contains(log, l => l.StartsWith("LegacyLinkChanged|", StringComparison.Ordinal));
        Assert.Contains(log, l => l.StartsWith("LegacyLinkRemoved|", StringComparison.Ordinal));
        var everything = string.Join('\n', texts.Concat(log)) + "\n" + fx.Logs.Text;
        foreach (var s in Secret) Assert.DoesNotContain(s, everything);
    }

    [SkippableFact]
    public async Task The_details_are_checked_and_the_port_defaults()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var owner = await ConsoleAsync();

        foreach (var bad in new[]
        {
            Details(server: ""), Details(server: "   "), Details(server: new string('s', 254)), Details(port: 0), Details(port: 65536), Details(port: -1),
            Details(database: ""), Details(database: new string('d', 129)), Details(login: ""), Details(login: new string('l', 129)),
            Details(password: ""), Details(password: new string('p', 129)),
            new { server = Server, port = 1433, database = "FourC", login = Login }, // no password at all
        })
            Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(owner, org.Tenant, bad)).StatusCode);
        Assert.Null(await RowAsync(org.Tenant));
        Assert.Null(await Secrets.ReadAsync(SecretOf(org.Tenant), CancellationToken.None));
        Assert.Empty(await LogAsync(org.Tenant));

        // The limits themselves pass, and a missing port is 1433.
        await SavedAsync(await SaveAsync(owner, org.Tenant, Details(server: new string('s', 253), port: 65535, database: new string('d', 128), login: new string('l', 128), password: new string('p', 128))));
        Assert.Equal(65535, (await Secrets.ReadAsync(SecretOf(org.Tenant), CancellationToken.None))!.Port);
        await SavedAsync(await SaveAsync(owner, org.Tenant, new { server = Server, database = "FourC", login = Login, password = Password }));
        Assert.Equal(1433, (await Secrets.ReadAsync(SecretOf(org.Tenant), CancellationToken.None))!.Port);
        // The same client twice: one row, changed.
        Assert.Equal(1, await DbAsync(fx, db => db.LegacyLinks.IgnoreQueryFilters().CountAsync(l => l.TenantId == org.Tenant)));
        Assert.Equal(new[] { "LegacyLinkSaved", "LegacyLinkChanged" }, (await LogAsync(org.Tenant)).Select(e => e.Action).ToArray());
        Assert.All(await LogAsync(org.Tenant), e => Assert.Null(e.Changes));

        // A client that isn't there.
        Assert.Equal(HttpStatusCode.NotFound, (await SaveAsync(owner, Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.DeleteAsync($"{Base(Guid.NewGuid())}/link")).StatusCode);
    }

    [SkippableFact]
    public async Task Use_the_link_of_needs_a_practice_copy()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var source = await LinkedClientAsync(owner);
        var bare = await OrgAsync(fx, emailOn: false); // no link of its own
        Task<HttpResponseMessage> Share(Guid target, Guid from) => owner.PutAsJsonAsync($"{Base(target)}/link/shared", new { fromClientId = from });

        // A client that isn't a practice copy can't.
        var live = await OrgAsync(fx, emailOn: false);
        Assert.Equal(NeedsPractice, await Refused(await Share(live.Tenant, source.Tenant), HttpStatusCode.BadRequest));
        Assert.Equal("Only a practice copy can use another client's link.", NeedsPractice);
        Assert.Null(await RowAsync(live.Tenant));

        // A source with no link of its own: none at all, one that doesn't exist, itself, or one that only shares.
        var practice = await OrgAsync(fx, emailOn: false);
        await MakePracticeAsync(practice.Tenant);
        Assert.Equal(NoOwnLink, await Refused(await Share(practice.Tenant, bare.Tenant), HttpStatusCode.BadRequest));
        Assert.Equal(NoOwnLink, await Refused(await Share(practice.Tenant, Guid.NewGuid()), HttpStatusCode.BadRequest));
        Assert.Equal("That client has no live link of its own.", NoOwnLink);
        Assert.Null(await RowAsync(practice.Tenant));

        // A practice copy takes the source's secret, and no second secret is made.
        await SavedAsync(await Share(practice.Tenant, source.Tenant));
        var row = (await RowAsync(practice.Tenant))!;
        Assert.Equal((SecretOf(source.Tenant), (Guid?)source.Tenant), (row.SecretName, row.SharedFromTenantId));
        Assert.Null(await Secrets.ReadAsync(SecretOf(practice.Tenant), CancellationToken.None));
        var shown = await Ok(await owner.GetAsync($"{Base(practice.Tenant)}/link"));
        Assert.True(shown.GetProperty("saved").GetBoolean());
        Assert.Equal(source.Tenant, shown.GetProperty("sharedFrom").GetProperty("id").GetGuid());
        Assert.Equal("Loop Co", shown.GetProperty("sharedFrom").GetProperty("name").GetString());
        var logged = (await LogAsync(practice.Tenant)).Single(e => e.Action == "LegacyLinkShared");
        foreach (var s in Secret) Assert.DoesNotContain(s, logged.Changes ?? "");

        // A copy that only shares can't be the source of another, and a client can't use its own link.
        var second = await OrgAsync(fx, emailOn: false);
        await MakePracticeAsync(second.Tenant);
        Assert.Equal(NoOwnLink, await Refused(await Share(second.Tenant, practice.Tenant), HttpStatusCode.BadRequest));
        Assert.Equal(LinkFromSelf, await Refused(await Share(practice.Tenant, practice.Tenant), HttpStatusCode.BadRequest));

        // The copy's own link replaces what it shared; the source's secret is untouched.
        await SavedAsync(await SaveAsync(owner, practice.Tenant, Details(server: "10.1.2.3")));
        var own = (await RowAsync(practice.Tenant))!;
        Assert.Equal((SecretOf(practice.Tenant), (Guid?)null), (own.SecretName, own.SharedFromTenantId));
        Assert.Equal(Server, (await Secrets.ReadAsync(SecretOf(source.Tenant), CancellationToken.None))!.Server);
        // And sharing again replaces its own: the secret it made goes with it.
        await SavedAsync(await Share(practice.Tenant, source.Tenant));
        Assert.Null(await Secrets.ReadAsync(SecretOf(practice.Tenant), CancellationToken.None));
        Assert.Equal(SecretOf(source.Tenant), (await RowAsync(practice.Tenant))!.SecretName);
    }

    [SkippableFact]
    public async Task Removing_an_owned_link_removes_its_sharers()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var source = await LinkedClientAsync(owner);
        var first = await OrgAsync(fx, emailOn: false);
        var second = await OrgAsync(fx, emailOn: false);
        foreach (var p in new[] { first, second })
        {
            await MakePracticeAsync(p.Tenant);
            await SavedAsync(await owner.PutAsJsonAsync($"{Base(p.Tenant)}/link/shared", new { fromClientId = source.Tenant }));
        }
        var name = SecretOf(source.Tenant);

        // A client with no link has nothing to remove.
        var none = await OrgAsync(fx, emailOn: false);
        Assert.Equal(NoLink, await Refused(await owner.DeleteAsync($"{Base(none.Tenant)}/link"), HttpStatusCode.NotFound));

        // Removing a copy's link leaves the secret, the source and the other copy alone.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Base(first.Tenant)}/link")).StatusCode);
        Assert.Null(await RowAsync(first.Tenant));
        Assert.NotNull(await Secrets.ReadAsync(name, CancellationToken.None));
        Assert.NotNull(await RowAsync(source.Tenant));
        Assert.NotNull(await RowAsync(second.Tenant));
        Assert.False((await Ok(await owner.GetAsync($"{Base(first.Tenant)}/link"))).GetProperty("saved").GetBoolean());

        // Removing the source's link removes the secret and every row that shared it.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Base(source.Tenant)}/link")).StatusCode);
        Assert.Null(await Secrets.ReadAsync(name, CancellationToken.None));
        Assert.Null(await RowAsync(source.Tenant));
        Assert.Null(await RowAsync(second.Tenant));
        Assert.Contains((await LogAsync(source.Tenant)), e => e.Action == "LegacyLinkRemoved");
        Assert.Contains((await LogAsync(first.Tenant)), e => e.Action == "LegacyLinkRemoved");
        Assert.Contains((await LogAsync(second.Tenant)), e => e.Action == "LegacyLinkRemoved"); // the copy that went with the secret is logged too
        // Support removes nothing.
        var again = await LinkedClientAsync(owner);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await ConsoleAsync(OperatorRole.Support)).DeleteAsync($"{Base(again.Tenant)}/link")).StatusCode);
        Assert.NotNull(await RowAsync(again.Tenant));
    }

    [SkippableFact]
    public async Task A_shadow_client_keeps_its_link()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var org = await LinkedClientAsync(owner);

        // The page shows no shadow sync until it starts, then who started it and since when.
        Assert.Equal(JsonValueKind.Null, (await Ok(await owner.GetAsync(Base(org.Tenant)))).GetProperty("shadow").ValueKind);
        var since = DateTimeOffset.UtcNow.AddDays(-2);
        await DbAsync(fx, async db =>
        {
            await db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.ShadowSince, since));
            await db.LegacyLinks.IgnoreQueryFilters().Where(l => l.TenantId == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(l => l.ShadowStartedByName, "Owner Person"));
            return 0;
        });
        var shadow = (await Ok(await owner.GetAsync(Base(org.Tenant)))).GetProperty("shadow");
        Assert.Equal(since.ToUnixTimeMilliseconds(), shadow.GetProperty("since").GetDateTimeOffset().ToUnixTimeMilliseconds());
        Assert.Equal("Owner Person", shadow.GetProperty("startedBy").GetString());

        Assert.Equal(StopShadowFirst, await Refused(await owner.DeleteAsync($"{Base(org.Tenant)}/link"), HttpStatusCode.BadRequest));
        Assert.Equal("Stop shadow sync first.", StopShadowFirst);
        Assert.Equal("Use Sync now.", UseSyncNow);
        Assert.NotNull(await RowAsync(org.Tenant));
        Assert.NotNull(await Secrets.ReadAsync(SecretOf(org.Tenant), CancellationToken.None));
        Assert.DoesNotContain(await LogAsync(org.Tenant), e => e.Action == "LegacyLinkRemoved");
        // It can still be changed (a new password), which a shadow client needs.
        await SavedAsync(await SaveAsync(owner, org.Tenant, Details(password: "n3w;pass")));
        Assert.Equal("n3w;pass", (await Secrets.ReadAsync(SecretOf(org.Tenant), CancellationToken.None))!.Password);
    }

    private Task ShadowOnAsync(Guid client) =>
        DbAsync(fx, db => db.Tenants.Where(t => t.Id == client).ExecuteUpdateAsync(s => s.SetProperty(t => t.ShadowSince, DateTimeOffset.UtcNow.AddDays(-1))));

    private async Task<int> ChangedCountAsync(Guid client) => (await LogAsync(client)).Count(e => e.Action == "LegacyLinkChanged");

    [SkippableFact]
    public async Task During_shadow_sync_the_link_takes_a_new_login_but_keeps_its_server_and_database()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var org = await OrgAsync(fx, emailOn: false);
        const string host = "Db-Ofoq.example.test";
        await SavedAsync(await SaveAsync(owner, org.Tenant, Details(server: host)));
        var hash = (await RowAsync(org.Tenant))!.TargetHash;
        Assert.Matches("^[0-9a-f]{64}$", hash!);
        await ShadowOnAsync(org.Tenant);

        // The same target with a new login and password: saved, and the target's hash is the same.
        await SavedAsync(await SaveAsync(owner, org.Tenant, Details(server: host, login: "ofoq_ro2", password: "n3w;pass")));
        Assert.Equal(("ofoq_ro2", "n3w;pass"), ((await Secrets.ReadAsync(SecretOf(org.Tenant), CancellationToken.None))!.Login, (await Secrets.ReadAsync(SecretOf(org.Tenant), CancellationToken.None))!.Password));
        Assert.Equal(hash, (await RowAsync(org.Tenant))!.TargetHash);
        // A server or database that differs only in case or spaces is the same target.
        await SavedAsync(await SaveAsync(owner, org.Tenant, Details(server: "  DB-OFOQ.Example.TEST ", database: " fourc", password: "n3w;pass")));
        Assert.Equal(hash, (await RowAsync(org.Tenant))!.TargetHash);

        // Another database, port or server is refused with the fixed text, before anything is saved or logged.
        var before = await Secrets.ReadAsync(SecretOf(org.Tenant), CancellationToken.None);
        var changed = await ChangedCountAsync(org.Tenant);
        foreach (var other in new[] { Details(server: host, database: "FourC_Old"), Details(server: host, port: 14330), Details(server: "10.1.2.3") })
        {
            var r = await SaveAsync(owner, org.Tenant, other);
            Assert.Equal(ShadowSameTarget, await Refused(r, HttpStatusCode.BadRequest));
        }
        Assert.Equal("While shadow sync is on, the link can take a new login or password, not another server or database. Stop shadow sync first.", ShadowSameTarget);
        Assert.Equal(before, await Secrets.ReadAsync(SecretOf(org.Tenant), CancellationToken.None));
        Assert.Equal(changed, await ChangedCountAsync(org.Tenant));
        Assert.Equal(hash, (await RowAsync(org.Tenant))!.TargetHash);

        // A row saved before the target was kept has no hash: any target is taken, and the row gets its hash.
        await DbAsync(fx, db => db.LegacyLinks.IgnoreQueryFilters().Where(l => l.TenantId == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(l => l.TargetHash, (string?)null)));
        await SavedAsync(await SaveAsync(owner, org.Tenant, Details(server: host, database: "FourC_Old")));
        var kept = (await RowAsync(org.Tenant))!.TargetHash;
        Assert.Matches("^[0-9a-f]{64}$", kept!);
        Assert.NotEqual(hash, kept);
        Assert.Equal("FourC_Old", (await Secrets.ReadAsync(SecretOf(org.Tenant), CancellationToken.None))!.Database);
    }

    [SkippableFact]
    public async Task Outside_shadow_sync_the_link_can_point_anywhere_and_its_hash_is_never_shown()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var org = await LinkedClientAsync(owner);
        var first = (await RowAsync(org.Tenant))!.TargetHash!;

        await SavedAsync(await SaveAsync(owner, org.Tenant, Details(database: "FourC_Other")));
        var second = (await RowAsync(org.Tenant))!.TargetHash!;
        Assert.Matches("^[0-9a-f]{64}$", second);
        Assert.NotEqual(first, second);
        Assert.Equal("FourC_Other", (await Secrets.ReadAsync(SecretOf(org.Tenant), CancellationToken.None))!.Database);

        // No answer, operator-log entry or log line carries the hash.
        var link = await (await owner.GetAsync($"{Base(org.Tenant)}/link")).Content.ReadAsStringAsync();
        var page = await (await owner.GetAsync(Base(org.Tenant))).Content.ReadAsStringAsync();
        var log = string.Join('\n', (await LogAsync(org.Tenant)).Select(e => $"{e.Action}|{e.Changes}|{e.Reason}"));
        foreach (var text in new[] { link, page })
            Assert.DoesNotContain("targetHash", text, StringComparison.OrdinalIgnoreCase);
        foreach (var h in new[] { first, second })
            Assert.DoesNotContain(h, link + page + log + fx.Logs.Text, StringComparison.OrdinalIgnoreCase);
    }

    [SkippableFact]
    public async Task A_client_in_shadow_sync_cannot_use_another_clients_link()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var source = await LinkedClientAsync(owner);
        var org = await LinkedClientAsync(owner);
        await MakePracticeAsync(org.Tenant); // only a direct change can put a practice copy in shadow sync; the share is refused all the same
        await ShadowOnAsync(org.Tenant);

        Assert.Equal(StopShadowFirst, await Refused(await owner.PutAsJsonAsync($"{Base(org.Tenant)}/link/shared", new { fromClientId = source.Tenant }), HttpStatusCode.BadRequest));
        var row = (await RowAsync(org.Tenant))!;
        Assert.Equal((SecretOf(org.Tenant), (Guid?)null), (row.SecretName, row.SharedFromTenantId));
        Assert.NotNull(await Secrets.ReadAsync(SecretOf(org.Tenant), CancellationToken.None));
        Assert.DoesNotContain(await LogAsync(org.Tenant), e => e.Action == "LegacyLinkShared");

        // A live client in shadow sync is told the same.
        var live = await LinkedClientAsync(owner);
        await ShadowOnAsync(live.Tenant);
        Assert.Equal(StopShadowFirst, await Refused(await owner.PutAsJsonAsync($"{Base(live.Tenant)}/link/shared", new { fromClientId = source.Tenant }), HttpStatusCode.BadRequest));
        Assert.Null((await RowAsync(live.Tenant))!.SharedFromTenantId);
    }

    [Fact]
    public async Task The_folder_store_keeps_details_whole_and_refuses_other_names()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"links-{Guid.NewGuid():N}");
        try
        {
            var store = new FolderLegacyLinkSecrets(dir);
            var org = Guid.NewGuid();
            await store.DeleteAsync($"cmms/legacy-link/{org}", CancellationToken.None); // before anything was saved: the folder isn't there yet
            var d = new LegacyLinkDetails("db.example.test", 14330, "Fo\"ur;C", "ro 'login'", "p;w=\"x\"\\ é");
            Assert.Equal($"cmms/legacy-link/{org}", await store.SaveAsync(org, d, CancellationToken.None));
            Assert.Equal(d, await store.ReadAsync($"cmms/legacy-link/{org}", CancellationToken.None));
            // The value is camelCase JSON, as AWS holds it.
            var file = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Single();
            var json = JsonDocument.Parse(await File.ReadAllTextAsync(file)).RootElement;
            Assert.Equal(new[] { "server", "port", "database", "login", "password" }, json.EnumerateObject().Select(p => p.Name).ToArray());
            // Saving again replaces; deleting twice is not an error; a missing secret reads as null.
            await store.SaveAsync(org, d with { Port = 1 }, CancellationToken.None);
            Assert.Equal(1, (await store.ReadAsync($"cmms/legacy-link/{org}", CancellationToken.None))!.Port);
            await store.DeleteAsync($"cmms/legacy-link/{org}", CancellationToken.None);
            await store.DeleteAsync($"cmms/legacy-link/{org}", CancellationToken.None);
            Assert.Null(await store.ReadAsync($"cmms/legacy-link/{org}", CancellationToken.None));
            // Only a link's own name opens a file.
            foreach (var name in new[] { "../outside", "cmms/legacy-link/../x", "cmms/legacy-link/not-a-guid", "other/" + org, $"cmms/legacy-link/{org}/x", "" })
            {
                await Assert.ThrowsAsync<ArgumentException>(() => store.ReadAsync(name, CancellationToken.None));
                await Assert.ThrowsAsync<ArgumentException>(() => store.DeleteAsync(name, CancellationToken.None));
            }
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }
}

/// <summary>The secrets store with a hook that runs just before each save: a client's deletion that starts while an Owner's save is under way.</summary>
public sealed class RacingSecrets(ILegacyLinkSecrets inner) : ILegacyLinkSecrets
{
    public Func<Guid, Task>? BeforeSave { get; set; }

    public async Task<string> SaveAsync(Guid organizationId, LegacyLinkDetails details, CancellationToken ct)
    {
        if (BeforeSave is { } hook) await hook(organizationId);
        return await inner.SaveAsync(organizationId, details, ct);
    }

    public Task<LegacyLinkDetails?> ReadAsync(string secretName, CancellationToken ct) => inner.ReadAsync(secretName, ct);
    public Task DeleteAsync(string secretName, CancellationToken ct) => inner.DeleteAsync(secretName, ct);
}

public sealed class RacingLinkFixture : ApiFixture
{
    protected override void Configure(IWebHostBuilder b) => b.ConfigureTestServices(s =>
    {
        var real = s.Single(d => d.ServiceType == typeof(ILegacyLinkSecrets));
        s.Remove(real);
        s.AddSingleton<ILegacyLinkSecrets>(sp => new RacingSecrets((ILegacyLinkSecrets)real.ImplementationFactory!(sp)));
    });
}

/// <summary>I8-1: a save that races a client's deletion must not leave the credentials in the secrets store.</summary>
public class LegacyLinkRaceTests(RacingLinkFixture fx) : IClassFixture<RacingLinkFixture>
{
    [SkippableFact]
    public async Task A_save_that_meets_a_deletion_leaves_no_secret()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var secrets = (RacingSecrets)fx.Factory!.Services.GetRequiredService<ILegacyLinkSecrets>();
        var owner = await SignedInAsync(fx, await OperatorAsync(fx, OperatorRole.Owner));
        var org = await OrgAsync(fx, emailOn: false);
        var url = $"/api/operator/clients/{org.Tenant}/data-import/link";
        var details = new { server = "10.9.8.7", port = 1433, database = "FourC", login = "ofoq_ro", password = "S3cret;x" };
        var name = $"cmms/legacy-link/{org.Tenant}";

        // The client already owns a link; the deletion starts, and its worker deletes the secret, after the save began and before it writes.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(url, details)).StatusCode);
        secrets.BeforeSave = async id =>
        {
            await DbAsync(fx, db =>
            {
                db.ClientDeletions.Add(new ClientDeletion { ClientId = id, ClientName = "Loop Co", Slug = "loop", DeletedAt = DateTimeOffset.UtcNow, DeletedBy = "Owner Person", Counts = "{}" });
                return db.SaveChangesAsync();
            });
            await secrets.DeleteAsync(name, CancellationToken.None);
        };
        try
        {
            var r = await owner.PutAsJsonAsync(url, details with { password = "n3w;pass" });
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        }
        finally { secrets.BeforeSave = null; }
        Assert.Null(await secrets.ReadAsync(name, CancellationToken.None));
    }
}
