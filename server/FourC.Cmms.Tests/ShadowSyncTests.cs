using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static FourC.Cmms.Api.Features.LegacyImportTexts;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;
using static FourC.Cmms.Tests.Pm12;

namespace FourC.Cmms.Tests;

/// <summary>The secrets store with a hook on each delete: a test sees what the database says at the moment a secret goes.</summary>
public sealed class SpySecrets(ILegacyLinkSecrets inner) : ILegacyLinkSecrets
{
    public Func<string, Task>? OnDelete { get; set; }
    public Task<string> SaveAsync(Guid organizationId, LegacyLinkDetails details, CancellationToken ct) => inner.SaveAsync(organizationId, details, ct);
    public Task<LegacyLinkDetails?> ReadAsync(string secretName, CancellationToken ct) => inner.ReadAsync(secretName, ct);
    public async Task DeleteAsync(string secretName, CancellationToken ct)
    {
        if (OnDelete is { } hook) await hook(secretName);
        await inner.DeleteAsync(secretName, ct);
    }
}

/// <summary>
/// The fake machine, and a night window (in UTC) that opens three hours after the class starts and lasts an hour: a sync queued by a request
/// while these tests run is always outside it, and the nightly passes the tests run name instants inside it.
/// </summary>
public sealed class ShadowSyncFixture : ApiFixture
{
    public FakeImportMachine Machine { get; } = new();
    public DateTimeOffset Created { get; } = DateTimeOffset.UtcNow;
    public ImportWindow Window => new(TimeOnly.ParseExact(Created.AddHours(3).ToString("HH:mm", CultureInfo.InvariantCulture), "HH:mm", CultureInfo.InvariantCulture),
        TimeOnly.ParseExact(Created.AddHours(4).ToString("HH:mm", CultureInfo.InvariantCulture), "HH:mm", CultureInfo.InvariantCulture), "UTC", ImportWindow.Default.LargeMb);

    protected override void Configure(IWebHostBuilder b)
    {
        b.UseSetting("Import:NightTimeZone", "UTC");
        b.UseSetting("Import:NightStart", Created.AddHours(3).ToString("HH:mm", CultureInfo.InvariantCulture));
        b.UseSetting("Import:NightEnd", Created.AddHours(4).ToString("HH:mm", CultureInfo.InvariantCulture));
        b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IImportMachine>();
            s.AddSingleton<IImportMachine>(Machine);
            s.RemoveAll<ILegacyLinkSecrets>();
            s.AddSingleton<ILegacyLinkSecrets>(sp => new SpySecrets(new FolderLegacyLinkSecrets(
                Path.Combine(sp.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["Import:LocalDir"]!, "links"))));
        });
    }
}

/// <summary>
/// Shadow mode (0.45.0, Task 10): an Owner starts it (a first import from the live link), presses Sync now, stops it, or goes live; the
/// scheduler queues one sync per client per night, mails a failing streak once, and keeps the newest 30 syncs (D15 to D18).
/// </summary>
public class ShadowSyncTests(ShadowSyncFixture fx) : IClassFixture<ShadowSyncFixture>
{
    private const string Server = "10.9.8.7", Login = "ofoq_ro", Password = "S3cret;x";
    private static readonly string[] Secret = [Server, Login, Password];

    private static string Base(Guid client) => $"/api/operator/clients/{client}/data-import";

    private LegacyImportScheduler Scheduler => fx.Factory!.Services.GetRequiredService<LegacyImportScheduler>();
    private ILegacyLinkSecrets Secrets => fx.Factory!.Services.GetRequiredService<ILegacyLinkSecrets>();
    private SpySecrets Spy => (SpySecrets)Secrets;

    /// <summary>The first night the window opens after the class started: tests name instants a few minutes into it.</summary>
    private DateTimeOffset Open => LegacyImportRules.NextNight(fx.Created, fx.Window);

    private async Task<HttpClient> ConsoleAsync(OperatorRole role = OperatorRole.Owner) => await SignedInAsync(fx, await OperatorAsync(fx, role));

    private static async Task<string> Refused(HttpResponseMessage r, HttpStatusCode status)
    {
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString()!;
    }

    private static object Details() => new { server = Server, port = 1433, database = "FourC", login = Login, password = Password };

    private static async Task SavedAsync(HttpResponseMessage r) => Assert.True(r.StatusCode == HttpStatusCode.NoContent, $"expected 204, got {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");

    /// <summary>A registered organization with nothing in it (a first import must find no work data).</summary>
    private async Task<Guid> BareClientAsync()
    {
        var c = fx.Client();
        await Ok(await c.PostAsJsonAsync("/api/auth/register", new { organizationName = "Loop Co", fullName = "Admin", email = Addr("bare"), password = "Passw0rd!x" }));
        return (await Ok(await c.GetAsync("/api/auth/me"))).GetProperty("tenant").GetProperty("id").GetGuid();
    }

    private Task<LegacyLink?> LinkRowAsync(Guid client) => DbAsync(fx, db => db.LegacyLinks.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(l => l.TenantId == client));
    private Task<Tenant> TenantAsync(Guid client) => DbAsync(fx, db => db.Tenants.AsNoTracking().SingleAsync(t => t.Id == client));
    private Task<LegacyImportJob> JobRowAsync(Guid id) => DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters().AsNoTracking().SingleAsync(j => j.Id == id));

    private Task<List<LegacyImportJob>> JobsAsync(Guid client, LegacyJobKind? kind = null) => DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters().AsNoTracking()
        .Where(j => j.TenantId == client && (kind == null || j.Kind == kind)).OrderBy(j => j.CreatedAt).ThenBy(j => j.Id).ToListAsync());

    private Task<List<OperatorLogEntry>> LogAsync(Guid tenant) =>
        DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == tenant).OrderBy(e => e.At).ToListAsync());

    private Task<Guid> JobAsync(Guid tenant, Guid link, LegacyJobKind kind, LegacyJobStatus status, Action<LegacyImportJob>? set = null) => DbAsync(fx, async db =>
    {
        var j = new LegacyImportJob { TenantId = tenant, LinkId = link, Kind = kind, Status = status, StartedBy = "Owner Person", CreatedAt = DateTimeOffset.UtcNow };
        set?.Invoke(j);
        db.LegacyImportJobs.Add(j);
        await db.SaveChangesAsync();
        return j.Id;
    });

    /// <summary>A check of the link that passed (created now, so after the link was saved), measuring <paramref name="mb"/>.</summary>
    private Task<Guid> PassedCheckAsync(Guid tenant, Guid link, long mb) => JobAsync(tenant, link, LegacyJobKind.Check, LegacyJobStatus.Done, j =>
    {
        j.MeasuredMb = mb;
        j.StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        j.FinishedAt = j.NotifiedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
    });

    /// <summary>
    /// A client in shadow sync: set up (it has been imported once), its link saved and checked (<paramref name="checkMb"/>), started by
    /// <paramref name="startedBy"/>.
    /// </summary>
    private async Task<(Guid Tenant, Guid Link, Loop.Org Org)> ShadowClientAsync(HttpClient owner, long checkMb = 50, Op? startedBy = null, Func<Loop.Org, Task>? seed = null)
    {
        var org = await OrgAsync(fx, emailOn: false);
        if (seed is not null) await seed(org); // before the stage: a look-only organization takes no changes
        await SavedAsync(await owner.PutAsJsonAsync($"{Base(org.Tenant)}/link", Details()));
        var link = (await LinkRowAsync(org.Tenant))!;
        await PassedCheckAsync(org.Tenant, link.Id, checkMb);
        await DbAsync(fx, async db =>
        {
            await db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.SetupSince, DateTimeOffset.UtcNow.AddDays(-2)).SetProperty(t => t.ShadowSince, DateTimeOffset.UtcNow.AddDays(-2)));
            await db.LegacyLinks.IgnoreQueryFilters().Where(l => l.Id == link.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.ShadowStartedById, startedBy == null ? (Guid?)null : startedBy.Id).SetProperty(l => l.ShadowStartedByName, startedBy == null ? null : "Owner Person"));
            return 0;
        });
        return (org.Tenant, link.Id, org);
    }

    /// <summary>
    /// The scheduler works across every client, so each scheduler test starts with nothing open and no other client in shadow sync: what
    /// earlier tests left is ended and counted as announced.
    /// </summary>
    private Task QuietAsync() => DbAsync(fx, async db =>
    {
        var now = DateTimeOffset.UtcNow;
        await db.LegacyImportJobs.IgnoreQueryFilters().Where(j => LegacyImportRules.OpenStatuses.Contains(j.Status))
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, LegacyJobStatus.Failed).SetProperty(j => j.FinishedAt, now));
        await db.LegacyImportJobs.IgnoreQueryFilters().Where(j => j.NotifiedAt == null).ExecuteUpdateAsync(s => s.SetProperty(j => j.NotifiedAt, now));
        return await db.Tenants.Where(t => t.ShadowSince != null).ExecuteUpdateAsync(s => s.SetProperty(t => t.ShadowSince, (DateTimeOffset?)null));
    });

    /// <summary>Puts the client in shadow sync again after <see cref="QuietAsync"/> (a nightly test names which clients it uses).</summary>
    private Task InShadowAsync(params Guid[] clients) => DbAsync(fx, db => db.Tenants.Where(t => clients.Contains(t.Id))
        .ExecuteUpdateAsync(s => s.SetProperty(t => t.ShadowSince, DateTimeOffset.UtcNow.AddDays(-2))));

    private Task EndOpenAsync(Guid client, LegacyJobStatus status = LegacyJobStatus.Done) => DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters()
        .Where(j => j.TenantId == client && LegacyImportRules.OpenStatuses.Contains(j.Status))
        .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, status).SetProperty(j => j.FinishedAt, DateTimeOffset.UtcNow).SetProperty(j => j.NotifiedAt, DateTimeOffset.UtcNow)));

    // ---------------- Start ----------------

    [SkippableFact]
    public async Task Start_needs_a_checked_link()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var op = await OperatorAsync(fx, OperatorRole.Owner);
        var owner = await SignedInAsync(fx, op);
        var client = await BareClientAsync();

        // A job waiting does not hide that there is no link: the link is asked about first.
        await DbAsync(fx, async db =>
        {
            db.LegacyImportJobs.Add(new LegacyImportJob { TenantId = client, BackupId = Guid.NewGuid(), Kind = LegacyJobKind.Import, Status = LegacyJobStatus.Waiting,
                NotBefore = DateTimeOffset.UtcNow.AddDays(30), StartedBy = "Owner Person", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            return 0;
        });
        Assert.Equal(NoLink, await Refused(await owner.PostAsync($"{Base(client)}/shadow/start", null), HttpStatusCode.BadRequest));
        await DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters().Where(j => j.TenantId == client).ExecuteDeleteAsync());

        // No link, then a link nobody has checked.
        Assert.Equal(NoLink, await Refused(await owner.PostAsync($"{Base(client)}/shadow/start", null), HttpStatusCode.BadRequest));
        await SavedAsync(await owner.PutAsJsonAsync($"{Base(client)}/link", Details()));
        Assert.Equal(LinkNotChecked, await Refused(await owner.PostAsync($"{Base(client)}/shadow/start", null), HttpStatusCode.BadRequest));
        Assert.Null((await TenantAsync(client)).ShadowSince);
        Assert.Empty(await JobsAsync(client));

        // After a passed check: an import of the link is queued and shadow sync is on.
        var link = (await LinkRowAsync(client))!;
        await PassedCheckAsync(client, link.Id, 40);
        var answer = await Ok(await owner.PostAsync($"{Base(client)}/shadow/start", null));
        var job = await JobRowAsync(answer.GetProperty("id").GetGuid());
        Assert.Equal((LegacyJobKind.Import, link.Id, (Guid?)null, LegacyJobStatus.Queued), (job.Kind, job.LinkId, job.BackupId, job.Status));
        Assert.Equal(op.Id, job.OperatorId);
        var tenant = await TenantAsync(client);
        Assert.NotNull(tenant.ShadowSince);
        var row = (await LinkRowAsync(client))!;
        Assert.Equal((op.Id, "Owner Person"), (row.ShadowStartedById, row.ShadowStartedByName));
        var log = await LogAsync(client);
        Assert.Single(log, e => e.Action == "ShadowSyncStarted");
        Assert.DoesNotContain(log, e => e.Action == "LegacyImportQueued");
        foreach (var s in Secret) Assert.DoesNotContain(s, string.Join('\n', log.Select(e => e.Changes)));

        // Not twice: it is on (and an import is waiting).
        await EndOpenAsync(client);
        Assert.Equal(ShadowAlready, await Refused(await owner.PostAsync($"{Base(client)}/shadow/start", null), HttpStatusCode.BadRequest));
    }

    [SkippableFact]
    public async Task Start_refuses_a_practice_copy_and_a_support_operator()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var client = await BareClientAsync();
        await SavedAsync(await owner.PutAsJsonAsync($"{Base(client)}/link", Details()));
        await PassedCheckAsync(client, (await LinkRowAsync(client))!.Id, 40);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == client).ExecuteUpdateAsync(s => s.SetProperty(t => t.Practice, true)));

        Assert.Equal(PracticeNoShadow, await Refused(await owner.PostAsync($"{Base(client)}/shadow/start", null), HttpStatusCode.BadRequest));
        Assert.Null((await TenantAsync(client)).ShadowSince);

        // Support reads only: none of the three routes is theirs.
        var support = await ConsoleAsync(OperatorRole.Support);
        foreach (var route in new[] { "start", "sync", "stop" })
            Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync($"{Base(client)}/shadow/{route}", new { applyRemovals = false, final = false })).StatusCode);
    }

    // ---------------- Sync now ----------------

    [SkippableFact]
    public async Task Sync_now_waits_for_the_night_when_large_unless_final()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var (client, _, _) = await ShadowClientAsync(owner, checkMb: 250);

        // Large: it waits for the night.
        var waits = await Ok(await owner.PostAsJsonAsync($"{Base(client)}/shadow/sync", new { applyRemovals = false, final = false }));
        var job = await JobRowAsync(waits.GetProperty("id").GetGuid());
        Assert.Equal((LegacyJobKind.Sync, LegacyJobStatus.Waiting, false, false), (job.Kind, job.Status, job.ApplyRemovals, job.Final));
        Assert.Equal(Open, job.NotBefore);
        Assert.Contains(await LogAsync(client), e => e.Action == "SyncNow");

        // Open: a second is refused; once it has ended, Final goes at once, and says what it lets through.
        Assert.Equal(AlreadyQueued, await Refused(await owner.PostAsJsonAsync($"{Base(client)}/shadow/sync", new { applyRemovals = false, final = false }), HttpStatusCode.Conflict));
        await EndOpenAsync(client);
        var final = await Ok(await owner.PostAsJsonAsync($"{Base(client)}/shadow/sync", new { applyRemovals = true, final = true }));
        var now = await JobRowAsync(final.GetProperty("id").GetGuid());
        Assert.Equal((LegacyJobStatus.Queued, true, true), (now.Status, now.ApplyRemovals, now.Final));
        Assert.Null(now.NotBefore);
        var log = await LogAsync(client);
        Assert.Single(log, e => e.Action == "FinalSync");
        Assert.Single(log, e => e.Action == "SyncNow");
        Assert.Single(log, e => e.Action == "RemovalsLetThrough");
    }

    [SkippableFact]
    public async Task Sync_now_is_refused_when_shadow_is_off_or_there_is_no_link()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var org = await OrgAsync(fx, emailOn: false);

        Assert.Equal(NotShadow, await Refused(await owner.PostAsJsonAsync($"{Base(org.Tenant)}/shadow/sync", new { applyRemovals = false, final = false }), HttpStatusCode.BadRequest));
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.ShadowSince, DateTimeOffset.UtcNow)));
        Assert.Equal(NoLink, await Refused(await owner.PostAsJsonAsync($"{Base(org.Tenant)}/shadow/sync", new { applyRemovals = false, final = false }), HttpStatusCode.BadRequest));
        Assert.Empty(await JobsAsync(org.Tenant));
    }

    // ---------------- Nightly ----------------

    [SkippableFact]
    public async Task Nightly_queues_one_sync_per_client_per_night()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var owner = await ConsoleAsync();
        var (a, linkA, _) = await ShadowClientAsync(owner);
        var (b, _, _) = await ShadowClientAsync(owner);
        var (busy, linkBusy, _) = await ShadowClientAsync(owner);
        await QuietAsync();
        await InShadowAsync(a, b, busy);
        // The busy client has an import waiting (for a night far away): open, but never started by these passes.
        var import = await JobAsync(busy, linkBusy, LegacyJobKind.Import, LegacyJobStatus.Waiting, j => j.NotBefore = fx.Created.AddDays(30));
        async Task<int> SyncsAsync(Guid c) => (await JobsAsync(c, LegacyJobKind.Sync)).Count;

        await Scheduler.RunOnceAsync(Open.AddMinutes(10), default);
        Assert.Equal((1, 1, 0), (await SyncsAsync(a), await SyncsAsync(b), await SyncsAsync(busy)));
        var sync = Assert.Single(await JobsAsync(a, LegacyJobKind.Sync));
        Assert.Equal(("Nightly sync", (Guid?)null, linkA, false, false), (sync.StartedBy, sync.OperatorId, sync.LinkId, sync.ApplyRemovals, sync.Final));

        // Not again the same night.
        await Scheduler.RunOnceAsync(Open.AddMinutes(20), default);
        Assert.Equal((1, 1, 0), (await SyncsAsync(a), await SyncsAsync(b), await SyncsAsync(busy)));

        // The busy client's job ends: its sync is queued at the next pass of the same night, the others' are left alone.
        await EndOpenAsync(a);
        await EndOpenAsync(b);
        await DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters().Where(j => j.Id == import).ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, LegacyJobStatus.Done)
            .SetProperty(j => j.FinishedAt, DateTimeOffset.UtcNow).SetProperty(j => j.NotifiedAt, DateTimeOffset.UtcNow)));
        await Scheduler.RunOnceAsync(Open.AddMinutes(50), default);
        Assert.Equal((1, 1, 1), (await SyncsAsync(a), await SyncsAsync(b), await SyncsAsync(busy)));

        // In the day: none.
        await EndOpenAsync(busy);
        await Scheduler.RunOnceAsync(Open.AddHours(20), default);
        Assert.Equal((1, 1, 1), (await SyncsAsync(a), await SyncsAsync(b), await SyncsAsync(busy)));

        // The next night each gets its next one.
        await Scheduler.RunOnceAsync(Open.AddHours(24).AddMinutes(10), default);
        Assert.Equal((2, 2, 2), (await SyncsAsync(a), await SyncsAsync(b), await SyncsAsync(busy)));
    }

    [SkippableFact]
    public async Task Nightly_skips_clients_that_are_live_inactive_or_without_a_link()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var owner = await ConsoleAsync();
        var (live, _, _) = await ShadowClientAsync(owner);
        var (inactive, _, _) = await ShadowClientAsync(owner);
        var (unlinked, _, _) = await ShadowClientAsync(owner);
        var (on, _, _) = await ShadowClientAsync(owner);
        await QuietAsync();
        await InShadowAsync(live, inactive, unlinked, on);
        await DbAsync(fx, async db =>
        {
            await db.Tenants.Where(t => t.Id == live).ExecuteUpdateAsync(s => s.SetProperty(t => t.WentLiveAt, DateTimeOffset.UtcNow));
            await db.Tenants.Where(t => t.Id == inactive).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsActive, false));
            return await db.LegacyLinks.IgnoreQueryFilters().Where(l => l.TenantId == unlinked).ExecuteDeleteAsync();
        });

        await Scheduler.RunOnceAsync(Open.AddMinutes(10), default);

        Assert.Single(await JobsAsync(on, LegacyJobKind.Sync));
        foreach (var other in new[] { live, inactive, unlinked }) Assert.Empty(await JobsAsync(other, LegacyJobKind.Sync));
    }

    // ---------------- Failures and what is kept ----------------

    private Task<Guid> EndedSyncAsync(Guid tenant, Guid link, LegacyJobStatus status, DateTimeOffset finished, bool announced = false, string? error = null) =>
        JobAsync(tenant, link, LegacyJobKind.Sync, status, j =>
        {
            j.StartedBy = "Nightly sync"; j.CreatedAt = finished.AddMinutes(-30); j.StartedAt = finished.AddMinutes(-20); j.FinishedAt = finished; j.Error = error;
            if (announced) j.NotifiedAt = finished;
        });

    [SkippableFact]
    public async Task Two_failed_nights_mail_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var op = await OperatorAsync(fx, OperatorRole.Owner);
        var owner = await SignedInAsync(fx, op);
        var (client, link, _) = await ShadowClientAsync(owner, startedBy: op);
        await QuietAsync(); // not in shadow sync now: only the announcing is under test, no nightly sync is queued
        var night = DateTimeOffset.UtcNow.AddDays(-3);

        // A sync that ended is announced in the log, and mails nobody on its own (a sync, any outcome).
        var first = await EndedSyncAsync(client, link, LegacyJobStatus.Failed, night, error: LinkUnreachable);
        await Scheduler.RunOnceAsync(night.AddMinutes(1), default);
        Assert.Empty(await RowsAsync(fx, op.Email));
        Assert.NotNull((await JobRowAsync(first)).NotifiedAt);
        Assert.Single(await LogAsync(client), e => e.Action == LegacyImportScheduler.EndedAction);

        // The second failure in a row mails the operator who started shadow sync, once.
        await EndedSyncAsync(client, link, LegacyJobStatus.Failed, night.AddDays(1), error: LinkUnreachable);
        await Scheduler.RunOnceAsync(night.AddDays(1).AddMinutes(1), default);
        var mail = Assert.Single(await RowsAsync(fx, op.Email));
        Assert.Equal("4CSQL shadow sync is failing: Loop Co", mail.Subject);
        Assert.Contains(LinkUnreachable, mail.TextBody);
        Assert.Contains($"https://cmms.test/operator/clients/{client}", mail.TextBody);
        foreach (var s in Secret) { Assert.DoesNotContain(s, mail.TextBody); Assert.DoesNotContain(s, mail.HtmlBody); }

        // The third is the same streak: no more mail.
        await EndedSyncAsync(client, link, LegacyJobStatus.Failed, night.AddDays(2), error: LinkUnreachable);
        await Scheduler.RunOnceAsync(night.AddDays(2).AddMinutes(1), default);
        Assert.Single(await RowsAsync(fx, op.Email));

        // A night that worked ends the streak; two failures after it are a new one.
        await EndedSyncAsync(client, link, LegacyJobStatus.Done, night.AddDays(3));
        await EndedSyncAsync(client, link, LegacyJobStatus.Failed, night.AddDays(4), error: LinkUnreachable);
        await Scheduler.RunOnceAsync(night.AddDays(4).AddMinutes(1), default);
        Assert.Single(await RowsAsync(fx, op.Email));
        await EndedSyncAsync(client, link, LegacyJobStatus.Failed, night.AddDays(5), error: LinkUnreachable);
        await Scheduler.RunOnceAsync(night.AddDays(5).AddMinutes(1), default);
        Assert.Equal(2, (await RowsAsync(fx, op.Email)).Count);
    }

    [SkippableFact]
    public async Task A_test_of_the_link_mails_nobody()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var op = await OperatorAsync(fx, OperatorRole.Owner);
        var owner = await SignedInAsync(fx, op);
        var (client, link, _) = await ShadowClientAsync(owner, startedBy: op);
        await QuietAsync();
        var now = DateTimeOffset.UtcNow;
        var done = await JobAsync(client, link, LegacyJobKind.TestLink, LegacyJobStatus.Done, j => { j.OperatorId = op.Id; j.StartedAt = now.AddMinutes(-2); j.FinishedAt = now; });
        var failed = await JobAsync(client, link, LegacyJobKind.TestLink, LegacyJobStatus.Failed, j => { j.OperatorId = op.Id; j.FinishedAt = now; j.Error = LinkLoginFailed; });

        await Scheduler.RunOnceAsync(now.AddMinutes(1), default);

        Assert.Empty(await RowsAsync(fx, op.Email));
        Assert.NotNull((await JobRowAsync(done)).NotifiedAt);
        Assert.NotNull((await JobRowAsync(failed)).NotifiedAt);
        Assert.Equal(2, (await LogAsync(client)).Count(e => e.Action == LegacyImportScheduler.EndedAction));
    }

    [SkippableFact]
    public async Task Thirty_syncs_are_kept()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var owner = await ConsoleAsync();
        var (client, link, _) = await ShadowClientAsync(owner);
        await QuietAsync();
        var start = DateTimeOffset.UtcNow.AddDays(-40);
        for (var i = 0; i < 32; i++) await EndedSyncAsync(client, link, i % 2 == 0 ? LegacyJobStatus.Done : LegacyJobStatus.Stopped, start.AddDays(i), announced: true);
        // Other kinds are never pruned, however old.
        var importId = await JobAsync(client, link, LegacyJobKind.Import, LegacyJobStatus.Done, j => { j.CreatedAt = start.AddDays(-5); j.FinishedAt = j.NotifiedAt = start.AddDays(-5); });
        var checkId = await JobAsync(client, link, LegacyJobKind.Check, LegacyJobStatus.Done, j => { j.CreatedAt = start.AddDays(-6); j.FinishedAt = j.NotifiedAt = start.AddDays(-6); });

        await Scheduler.RunOnceAsync(DateTimeOffset.UtcNow, default);

        var kept = await JobsAsync(client, LegacyJobKind.Sync);
        Assert.Equal(30, kept.Count);
        Assert.Equal(start.AddDays(2), kept[0].FinishedAt); // the two oldest went
        Assert.Equal(start.AddDays(31), kept[^1].FinishedAt);
        Assert.NotNull(await JobRowAsync(importId));
        Assert.NotNull(await JobRowAsync(checkId));
    }

    // ---------------- Stop and Go live ----------------

    [SkippableFact]
    public async Task Stop_keeps_the_data_and_setup()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await QuietAsync();
        var owner = await ConsoleAsync();
        var (client, link, shadow) = await ShadowClientAsync(owner);
        var (running, runningLink, _) = await ShadowClientAsync(owner);
        await QuietAsync();
        await InShadowAsync(client, running);
        var setupSince = (await TenantAsync(client)).SetupSince;
        var queued = await JobAsync(client, link, LegacyJobKind.Sync, LegacyJobStatus.Queued);
        var going = await JobAsync(running, runningLink, LegacyJobKind.Sync, LegacyJobStatus.Running, j => { j.StartedAt = DateTimeOffset.UtcNow; j.HeartbeatAt = DateTimeOffset.UtcNow; });
        var site = Id((await Ok(await shadow.Admin.GetAsync("/api/sites"))).EnumerateArray().First());

        Assert.True((await owner.PostAsync($"{Base(client)}/shadow/stop", null)).IsSuccessStatusCode);
        Assert.True((await owner.PostAsync($"{Base(running)}/shadow/stop", null)).IsSuccessStatusCode);

        var tenant = await TenantAsync(client);
        Assert.Null(tenant.ShadowSince);
        Assert.Equal(setupSince, tenant.SetupSince);
        Assert.Equal(LegacyJobStatus.Stopped, (await JobRowAsync(queued)).Status);
        Assert.NotNull((await JobRowAsync(queued)).FinishedAt);
        Assert.Equal(LegacyJobStatus.Running, (await JobRowAsync(going)).Status); // a running one goes on
        Assert.NotNull(await LinkRowAsync(client)); // the setup stays: the link, and what was copied
        Assert.Single(await LogAsync(client), e => e.Action == "ShadowSyncStopped");
        Assert.Equal(site, Id((await Ok(await shadow.Admin.GetAsync("/api/sites"))).EnumerateArray().First()));

        // No nightly sync for it now; asking again is told it is off.
        await EndOpenAsync(running);
        await Scheduler.RunOnceAsync(Open.AddMinutes(10), default);
        Assert.DoesNotContain(await JobsAsync(client, LegacyJobKind.Sync), j => j.StartedBy == "Nightly sync");
        Assert.Equal(NotShadow, await Refused(await owner.PostAsync($"{Base(client)}/shadow/stop", null), HttpStatusCode.BadRequest));
    }

    [SkippableFact]
    public async Task Go_live_removes_the_link()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        Guid pm = default;
        var (client, link, _) = await ShadowClientAsync(owner, seed: async org =>
        {
            var asset = await AssetAsync(org.Admin, org.Site, "Pump");
            pm = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, await TemplateAsync(org.Admin, "W"), Today.AddDays(-20), asset, extra: new() { ["unit"] = "Week" })));
        });
        var finished = await JobAsync(client, link, LegacyJobKind.Sync, LegacyJobStatus.Done, j => { j.FinishedAt = j.NotifiedAt = DateTimeOffset.UtcNow; });
        var secretName = $"cmms/legacy-link/{client}";
        Assert.NotNull(await Secrets.ReadAsync(secretName, CancellationToken.None));

        var done = await Ok(await owner.PostAsync($"{Base(client)}/go-live", null));

        Assert.True(done.GetProperty("ok").GetBoolean());
        var tenant = await TenantAsync(client);
        Assert.Null(tenant.ShadowSince);
        Assert.Null(tenant.SetupSince);
        Assert.NotNull(tenant.WentLiveAt);
        Assert.Null(await LinkRowAsync(client));
        Assert.Null(await Secrets.ReadAsync(secretName, CancellationToken.None));
        Assert.NotNull(await JobRowAsync(finished)); // history stays
        var log = await LogAsync(client);
        Assert.Single(log, e => e.Action == "WentLive");
        var removed = Assert.Single(log, e => e.Action == "LegacyLinkRemoved");
        Assert.Contains("Go live", removed.Changes + removed.Reason);
        // The PM rule of the setup stage still holds: one occurrence is due, not one per missed week.
        var schedule = await DbAsync(fx, db => db.PmSchedules.IgnoreQueryFilters().AsNoTracking().FirstAsync(s => s.Id == pm));
        Assert.Equal(Today.AddDays(-6), schedule.NextDueDate);
    }

    [SkippableFact]
    public async Task Go_live_deletes_the_secret_only_after_it_is_saved()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var (client, _, _) = await ShadowClientAsync(owner);
        var practice = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == practice.Tenant)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Practice, true).SetProperty(t => t.SetupSince, DateTimeOffset.UtcNow.AddDays(-1))));
        await SavedAsync(await owner.PutAsJsonAsync($"{Base(practice.Tenant)}/link/shared", new { fromClientId = client }));
        // What the database says at the moment the secret is deleted: Go live must be saved by then, and the owner's row is still there (it goes last).
        var seen = new List<(bool Live, bool OwnRow)>();
        Spy.OnDelete = async _ =>
        {
            var t = await TenantAsync(client);
            seen.Add((t.WentLiveAt is not null, await LinkRowAsync(client) is not null));
        };
        try { Assert.True((await owner.PostAsync($"{Base(client)}/go-live", null)).IsSuccessStatusCode); }
        finally { Spy.OnDelete = null; }

        var deleted = Assert.Single(seen);
        Assert.Equal((true, true), deleted); // saved: the tenant is live, and the owner's row still names the secret while it goes
        Assert.Null(await LinkRowAsync(client)); // the owner's row goes after the secret
        Assert.Null(await LinkRowAsync(practice.Tenant)); // the sharer's row goes with the secret
        Assert.Null(await Secrets.ReadAsync($"cmms/legacy-link/{client}", CancellationToken.None));
    }

    [SkippableFact]
    public async Task Go_live_whose_secret_delete_fails_keeps_the_row_and_delete_link_finishes_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var (client, _, _) = await ShadowClientAsync(owner);
        var practice = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == practice.Tenant)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Practice, true).SetProperty(t => t.SetupSince, DateTimeOffset.UtcNow.AddDays(-1))));
        await SavedAsync(await owner.PutAsJsonAsync($"{Base(practice.Tenant)}/link/shared", new { fromClientId = client }));
        var failed = 0;
        Spy.OnDelete = _ => { failed++; throw new IOException("the store is down"); };
        try { Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"{Base(client)}/go-live", null)).StatusCode); }
        finally { Spy.OnDelete = null; }

        Assert.Equal(1, failed);
        var tenant = await TenantAsync(client);
        Assert.NotNull(tenant.WentLiveAt);
        Assert.Null(tenant.ShadowSince);
        Assert.NotNull(await LinkRowAsync(client)); // still the owner's: nothing is left without one
        Assert.NotNull(await LinkRowAsync(practice.Tenant));
        Assert.NotNull(await Secrets.ReadAsync($"cmms/legacy-link/{client}", CancellationToken.None));
        var log = await LogAsync(client);
        Assert.Single(log, e => e.Action == "LegacyLinkRemoveFailed");
        Assert.DoesNotContain(log, e => e.Action == "LegacyLinkRemoved");
        foreach (var x in Secret) Assert.DoesNotContain(x, string.Join('\n', log.Select(e => e.Changes)));

        // The client is live, and DELETE /link still finishes it: the row, the secret and the practice copy's row.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Base(client)}/link")).StatusCode);
        Assert.Null(await LinkRowAsync(client));
        Assert.Null(await LinkRowAsync(practice.Tenant));
        Assert.Null(await Secrets.ReadAsync($"cmms/legacy-link/{client}", CancellationToken.None));
    }

    [SkippableFact]
    public async Task Go_live_of_a_practice_copy_keeps_the_shared_secret()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await ConsoleAsync();
        var (source, _, _) = await ShadowClientAsync(owner);
        var practice = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == practice.Tenant)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Practice, true).SetProperty(t => t.SetupSince, DateTimeOffset.UtcNow.AddDays(-1))));
        await SavedAsync(await owner.PutAsJsonAsync($"{Base(practice.Tenant)}/link/shared", new { fromClientId = source }));
        var secretName = $"cmms/legacy-link/{source}";

        Assert.True((await owner.PostAsync($"{Base(practice.Tenant)}/go-live", null)).IsSuccessStatusCode);

        Assert.Null(await LinkRowAsync(practice.Tenant)); // the practice row goes
        Assert.NotNull(await LinkRowAsync(source)); // the source's row and secret stay
        Assert.NotNull(await Secrets.ReadAsync(secretName, CancellationToken.None));
        Assert.NotNull((await TenantAsync(practice.Tenant)).WentLiveAt);
        Assert.Contains(await LogAsync(practice.Tenant), e => e.Action == "LegacyLinkRemoved");
    }
}
