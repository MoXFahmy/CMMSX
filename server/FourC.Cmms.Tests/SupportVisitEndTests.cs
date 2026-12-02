using System.Net;
using System.Net.Http.Json;
using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;

namespace FourC.Cmms.Tests;

/// <summary>
/// How a CWorks support visit ends (0.30.1, spec §6.3): with the console session it was opened from (signed out, idle, past its 8 hours, its
/// operator reset or deactivated), outside CWorks' allowed networks, and when the client stops being open to it; working in the client keeps
/// the console session alive, and the hourly job writes the end of a visit nobody was there to end.
/// </summary>
public class SupportVisitEndTests(ApiFixture fx, OperatorNetworkFixture net) : IClassFixture<ApiFixture>, IClassFixture<OperatorNetworkFixture>
{
    private const string Inside = "203.0.113.44:443";
    private const string Outside = "198.51.100.9:443";

    private static Task<HttpResponseMessage> OpenAsync(HttpClient console, Guid client) =>
        console.PostAsJsonAsync($"/api/operator/clients/{client}/open", new { reason = (string?)null });

    /// <summary>A console signed in as a new operator of <paramref name="role"/>, with <paramref name="org"/> open in it.</summary>
    private static async Task<(HttpClient Console, Op Operator)> InsideAsync(ApiFixture f, Loop.Org org, OperatorRole role = OperatorRole.Owner)
    {
        var op = await OperatorAsync(f, role);
        var c = await SignedInAsync(f, op);
        await Ok(await OpenAsync(c, org.Tenant));
        await Ok(await c.GetAsync("/api/work-orders"));
        return (c, op);
    }

    private static Task<SupportVisit> VisitAsync(ApiFixture f, Guid tenant) =>
        DbAsync(f, db => db.SupportVisits.IgnoreQueryFilters().AsNoTracking().SingleAsync(v => v.TenantId == tenant));

    /// <summary>The operator log's end lines for the client.</summary>
    private static Task<List<OperatorLogEntry>> EndLinesAsync(ApiFixture f, Guid client) =>
        DbAsync(f, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == client && e.Action == "ClientVisitEnded").ToListAsync());

    /// <summary>The client activity log's end lines.</summary>
    private static Task<List<AuditEntry>> ClientEndLinesAsync(ApiFixture f, Guid tenant) =>
        DbAsync(f, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == tenant && a.Action == "SupportVisitEnded").ToListAsync());

    private static Task<DateTimeOffset> ConsoleSeenAsync(ApiFixture f, SupportVisit visit) =>
        DbAsync(f, db => db.OperatorSessions.AsNoTracking().Where(s => s.Id == visit.OperatorSessionId).Select(s => s.LastSeenAt).SingleAsync());

    /// <summary>Forgets the client session's cached state, as 60 seconds would.</summary>
    private static void Forget(ApiFixture f, SupportVisit visit) =>
        f.Factory!.Services.GetRequiredService<IMemoryCache>().Remove($"session:{visit.UserSessionId}");

    /// <summary>Moves the visit's console session (its last use, or its 8-hour end) and forgets the cached state.</summary>
    private static async Task SetConsoleAsync(ApiFixture f, SupportVisit visit, DateTimeOffset? lastSeen = null, DateTimeOffset? expires = null)
    {
        await DbAsync(f, async db =>
        {
            var s = await db.OperatorSessions.FirstAsync(x => x.Id == visit.OperatorSessionId);
            if (lastSeen is { } seen) s.LastSeenAt = seen;
            if (expires is { } until) s.ExpiresAt = until;
            return await db.SaveChangesAsync();
        });
        Forget(f, visit);
    }

    private static async Task<int> CloseStaleAsync(ApiFixture f)
    {
        using var scope = f.Factory!.Services.CreateScope();
        return await SupportVisits.CloseStaleAsync(scope.ServiceProvider, DateTimeOffset.UtcNow, CancellationToken.None);
    }

    /// <summary>The visit ended <paramref name="how"/>, once in each log.</summary>
    private static async Task AssertEndedAsync(ApiFixture f, Guid tenant, string how)
    {
        var visit = await VisitAsync(f, tenant);
        Assert.Equal(how, visit.EndedHow);
        Assert.NotNull(visit.EndedAt);
        Assert.Contains(how, Assert.Single(await EndLinesAsync(f, tenant)).Changes);
        Assert.Contains(how, Assert.Single(await ClientEndLinesAsync(f, tenant)).Changes);
        Assert.NotNull(await DbAsync(f, db => db.UserSessions.IgnoreQueryFilters().Where(s => s.Id == visit.UserSessionId).Select(s => s.RevokedAt).SingleAsync()));
    }

    private static async Task AssertRefusedAsync(HttpClient c)
    {
        var r = await c.GetAsync("/api/work-orders");
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Equal("1", Assert.Single(r.Headers.GetValues(Sessions.RevokedHeader)));
    }

    [SkippableFact]
    public async Task Console_sign_out_ends_visits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (c, _) = await InsideAsync(fx, org);

        await Ok(await c.PostAsync("/api/operator/auth/sign-out", null));

        await AssertEndedAsync(fx, org.Tenant, SupportVisitEnds.ConsoleSignedOut);
        await AssertRefusedAsync(c);
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reset_or_deactivate_ends_visits(bool reset)
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (c, support) = await InsideAsync(fx, org, OperatorRole.Support);
        var owner = await SignedInAsync(fx, await OperatorAsync(fx)); // another Owner, in another browser

        await Ok(reset
            ? await owner.PostAsync($"/api/operator/operators/{support.Id}/reset-sign-in", null)
            : await owner.PutAsJsonAsync($"/api/operator/operators/{support.Id}", new { role = "Support", isActive = false }));

        await AssertRefusedAsync(c);
        await AssertEndedAsync(fx, org.Tenant, SupportVisitEnds.OperatorChanged);
    }

    /// <summary>The console's own hooks end those visits; a client request still ends one a hook missed, and names the operator change.</summary>
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_missed_hook_still_ends_with_the_operator_change(bool reset)
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (c, support) = await InsideAsync(fx, org, OperatorRole.Support);
        var visit = await VisitAsync(fx, org.Tenant);
        // What a reset or a deactivation saves, without the console's hook.
        await DbAsync(fx, async db =>
        {
            if (reset) await db.Operators.Where(o => o.Id == support.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.TotpConfirmedAt, (DateTimeOffset?)null));
            else await db.Operators.Where(o => o.Id == support.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.IsActive, false));
            return await db.OperatorSessions.Where(s => s.OperatorId == support.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTimeOffset.UtcNow));
        });
        Forget(fx, visit);

        await AssertRefusedAsync(c);
        await AssertEndedAsync(fx, org.Tenant, SupportVisitEnds.OperatorChanged);
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Console_idle_or_maximum_ends_visit(bool idle)
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (c, _) = await InsideAsync(fx, org);
        var visit = await VisitAsync(fx, org.Tenant);
        var now = DateTimeOffset.UtcNow;

        if (idle) await SetConsoleAsync(fx, visit, lastSeen: now.AddMinutes(-31));
        else await SetConsoleAsync(fx, visit, expires: now.AddMinutes(-1));

        await AssertRefusedAsync(c);
        await AssertEndedAsync(fx, org.Tenant, SupportVisitEnds.ConsoleSessionEnded);
    }

    [SkippableFact]
    public async Task Client_use_keeps_the_console_alive()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (c, _) = await InsideAsync(fx, org);
        var visit = await VisitAsync(fx, org.Tenant);
        await SetConsoleAsync(fx, visit, lastSeen: DateTimeOffset.UtcNow.AddMinutes(-2));

        await Ok(await c.GetAsync("/api/work-orders")); // the client app only: the console cookie isn't sent here

        Assert.InRange(DateTimeOffset.UtcNow - await ConsoleSeenAsync(fx, visit), TimeSpan.Zero, TimeSpan.FromSeconds(30));
        await Ok(await c.GetAsync("/api/operator/clients"));
        Assert.Null((await VisitAsync(fx, org.Tenant)).EndedAt);
    }

    /// <summary>A timer's call (X-Background, as the alert bell's) isn't the operator working: an open client tab doesn't keep the console signed in.</summary>
    [SkippableFact]
    public async Task Polling_does_not_keep_the_console_alive()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (c, _) = await InsideAsync(fx, org);
        var visit = await VisitAsync(fx, org.Tenant);
        await SetConsoleAsync(fx, visit, lastSeen: DateTimeOffset.UtcNow.AddMinutes(-2));

        using var poll = new HttpRequestMessage(HttpMethod.Get, "/api/work-orders");
        poll.Headers.Add(Sessions.BackgroundHeader, "1");
        await Ok(await c.SendAsync(poll));

        Assert.True(DateTimeOffset.UtcNow - await ConsoleSeenAsync(fx, visit) > TimeSpan.FromMinutes(1.5));
    }

    [SkippableFact]
    public async Task Outside_cworks_networks_ends_visit()
    {
        Skip.IfNot(net.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(net, emailOn: false);
        var op = await OperatorAsync(net);
        var c = net.Client();
        c.DefaultRequestHeaders.Add(OperatorNetworkFixture.Header, Inside);
        await Ok(await PasswordAsync(c, op.Email, OpPassword));
        await Ok(await c.PostAsJsonAsync("/api/operator/auth/code", new { code = Totp.Compute(op.Secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) }));
        await Ok(await OpenAsync(c, org.Tenant));
        await Ok(await c.GetAsync("/api/work-orders"));

        c.DefaultRequestHeaders.Remove(OperatorNetworkFixture.Header);
        c.DefaultRequestHeaders.Add(OperatorNetworkFixture.Header, Outside);

        await AssertRefusedAsync(c);
        await AssertEndedAsync(net, org.Tenant, SupportVisitEnds.Network);
    }

    /// <summary>Suspension from the console ends the client's visits as it commits (0.30.2): nobody has to wait for the hourly job.</summary>
    [SkippableFact]
    public async Task Suspension_ends_visits_at_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (c, _) = await InsideAsync(fx, org);

        await Ok(await c.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/suspend", new { reason = "Unpaid invoice" }));

        await AssertEndedAsync(fx, org.Tenant, SupportVisitEnds.ClientUnavailable);
        Assert.Equal("CWorks (Owner Person)", Assert.Single(await ClientEndLinesAsync(fx, org.Tenant)).UserName);
        await AssertRefusedAsync(c);
        Assert.Equal(0, await CloseStaleAsync(fx));
        await AssertEndedAsync(fx, org.Tenant, SupportVisitEnds.ClientUnavailable); // still one line in each log
    }

    /// <summary>
    /// Review Focus 5: a suspension whose hook missed (its sessions signed out and the client switched off, nothing ended the visit): the
    /// visit's own next request ends it, without the hourly job.
    /// </summary>
    [SkippableFact]
    public async Task A_signed_out_support_session_ends_its_visit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (c, _) = await InsideAsync(fx, org);
        var visit = await VisitAsync(fx, org.Tenant);
        await DbAsync(fx, async db =>
        {
            await db.UserSessions.IgnoreQueryFilters().Where(s => s.Id == visit.UserSessionId).ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTimeOffset.UtcNow));
            return await db.Tenants.Where(t => t.Id == org.Tenant)
                .ExecuteUpdateAsync(t => t.SetProperty(x => x.State, SubscriptionState.Suspended).SetProperty(x => x.IsActive, false));
        });
        Forget(fx, visit);

        await AssertRefusedAsync(c);

        await AssertEndedAsync(fx, org.Tenant, SupportVisitEnds.ClientUnavailable); // before any CloseStaleAsync
    }

    /// <summary>
    /// The console's last use is written (by the operator working in the console) after the client session's cached state was read: the visit
    /// is checked again from the database before it ends for an idle console, so a stale cache doesn't end a live visit near the 30-minute mark.
    /// </summary>
    [SkippableFact]
    public async Task Console_use_after_the_cache_filled_keeps_the_visit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (c, _) = await InsideAsync(fx, org);
        var visit = await VisitAsync(fx, org.Tenant);
        await SetConsoleAsync(fx, visit, lastSeen: DateTimeOffset.UtcNow.AddMinutes(-30).AddSeconds(15));
        using var poll = new HttpRequestMessage(HttpMethod.Get, "/api/work-orders");
        poll.Headers.Add(Sessions.BackgroundHeader, "1");
        await Ok(await c.SendAsync(poll)); // fills the cache with a console last use 29 min 45 s old

        // The operator uses the console: written straight to the database, the cached state untouched.
        await DbAsync(fx, db => db.OperatorSessions.Where(s => s.Id == visit.OperatorSessionId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSeenAt, DateTimeOffset.UtcNow)));
        await Task.Delay(TimeSpan.FromSeconds(16)); // the cached last use is now over 30 minutes old (the 60 s cache entry is still live)

        await Ok(await c.GetAsync("/api/work-orders"));
        Assert.Null((await VisitAsync(fx, org.Tenant)).EndedAt);
    }

    /// <summary>A client whose deletion has started gets nothing written into it while its rows go; the operator log keeps the visit's end.</summary>
    [SkippableFact]
    public async Task A_deleting_client_gets_no_end_line_of_its_own()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (c, _) = await InsideAsync(fx, org);
        // What starting a deletion saves: the record, and every session signed out.
        await DbAsync(fx, async db =>
        {
            db.ClientDeletions.Add(new ClientDeletion { ClientId = org.Tenant, ClientName = "Loop Co", Slug = "loop", DeletedAt = DateTimeOffset.UtcNow, DeletedBy = "Owner Person", Counts = "{}" });
            await db.SaveChangesAsync();
            return await db.UserSessions.IgnoreQueryFilters().Where(s => s.TenantId == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTimeOffset.UtcNow));
        });
        Forget(fx, await VisitAsync(fx, org.Tenant));

        Assert.True(await CloseStaleAsync(fx) >= 1); // before any request of the session could end it (it would, 0.30.2)
        await AssertRefusedAsync(c);

        Assert.Equal(SupportVisitEnds.ClientUnavailable, (await VisitAsync(fx, org.Tenant)).EndedHow);
        Assert.Contains(SupportVisitEnds.ClientUnavailable, Assert.Single(await EndLinesAsync(fx, org.Tenant)).Changes);
        Assert.Empty(await ClientEndLinesAsync(fx, org.Tenant));
    }

    [SkippableFact]
    public async Task Stale_visits_are_closed_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await InsideAsync(fx, org);
        var visit = await VisitAsync(fx, org.Tenant);
        await SetConsoleAsync(fx, visit, expires: DateTimeOffset.UtcNow.AddMinutes(-1)); // and nobody uses the client again

        Assert.True(await CloseStaleAsync(fx) >= 1);
        await AssertEndedAsync(fx, org.Tenant, SupportVisitEnds.ConsoleSessionEnded);

        Assert.Equal(0, await CloseStaleAsync(fx));
        await AssertEndedAsync(fx, org.Tenant, SupportVisitEnds.ConsoleSessionEnded); // still one line in each log
    }
}
