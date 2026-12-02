using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Platform;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;

namespace FourC.Cmms.Tests;

/// <summary>Every client request rebuilds the claims from the database (the security stamp is checked each time), as a 5-minute refresh does.</summary>
public sealed class ClaimsRefreshFixture : ApiFixture
{
    protected override void Configure(IWebHostBuilder b) =>
        b.ConfigureTestServices(s => s.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero));
}

/// <summary>
/// Opening a client from the console (0.30.1, spec §6.2, §6.3, §6.7): the operator's browser is signed in to the client app as the
/// organization's hidden support account, every change in the visit shows as "CWorks (operator)", both logs record it, and Leave ends it.
/// </summary>
public class SupportVisitTests(ApiFixture fx, ClaimsRefreshFixture refresh) : IClassFixture<ApiFixture>, IClassFixture<ClaimsRefreshFixture>
{
    private const string VisitHeader = "X-Support-Visit";

    private static Task<HttpResponseMessage> OpenAsync(HttpClient console, Guid client, string? reason = null) =>
        console.PostAsJsonAsync($"/api/operator/clients/{client}/open", new { reason });

    private static async Task<HttpClient> ConsoleAsync(ApiFixture f, OperatorRole role) => await SignedInAsync(f, await OperatorAsync(f, role));

    private static Task<Guid> AccountAsync(ApiFixture f, Guid tenant) =>
        DbAsync(f, db => db.Users.IgnoreQueryFilters().Where(u => u.TenantId == tenant && u.IsSupportAccount).Select(u => u.Id).SingleAsync());

    private static Task<List<SupportVisit>> VisitsAsync(ApiFixture f, Guid tenant) =>
        DbAsync(f, db => db.SupportVisits.IgnoreQueryFilters().AsNoTracking().Where(v => v.TenantId == tenant).OrderBy(v => v.StartedAt).ToListAsync());

    private static Task<List<OperatorLogEntry>> LogAsync(ApiFixture f, Guid client) =>
        DbAsync(f, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == client).OrderBy(e => e.At).ToListAsync());

    private static Task<List<AuditEntry>> EventsAsync(ApiFixture f, Guid tenant, string entityType, Guid entityId) =>
        DbAsync(f, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == tenant && a.EntityType == entityType && a.EntityId == entityId).ToListAsync());

    private static async Task<Guid> AssetAsync(HttpClient c, Loop.Org org, string name) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/assets", new { name, siteId = org.Site, locationId = org.Location, status = "Active", criticality = "High", warrantyType = "None" })));

    private static async Task<string> TitleOf(HttpResponseMessage r) =>
        JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString()!;

    [SkippableTheory]
    [InlineData(OperatorRole.Owner)]
    [InlineData(OperatorRole.Support)]
    public async Task Owner_and_support_can_open(OperatorRole role)
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx, role);

        await Ok(await OpenAsync(c, org.Tenant));

        var r = await c.GetAsync("/api/auth/me");
        var me = await Ok(r);
        var support = me.GetProperty("support");
        Assert.Equal(org.Tenant, support.GetProperty("clientId").GetGuid());
        Assert.Equal("Loop Co", support.GetProperty("clientName").GetString());
        Assert.Equal($"{role} Person", support.GetProperty("operatorName").GetString());
        var visit = Assert.Single(await VisitsAsync(fx, org.Tenant));
        Assert.Equal(visit.Id, support.GetProperty("visitId").GetGuid());
        Assert.Equal(visit.Id.ToString(), Assert.Single(r.Headers.GetValues(VisitHeader)));
        Assert.Equal(Permissions.All.Select(p => p.Code).Order(), me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!).Order());
        await Ok(await c.GetAsync("/api/work-orders"));
        // The support account has no devices of its own to list or sign out (R6).
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/auth/me/devices")).StatusCode);

        // An ordinary person's /me says no visit.
        Assert.Equal(JsonValueKind.Null, (await Ok(await org.Admin.GetAsync("/api/auth/me"))).GetProperty("support").ValueKind);
    }

    [SkippableFact]
    public async Task Changes_show_the_operator()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx, OperatorRole.Owner);
        await Ok(await OpenAsync(c, org.Tenant));

        var asset = await AssetAsync(c, org, "Pump in a visit");

        var created = Assert.Single(await EventsAsync(fx, org.Tenant, "Asset", asset), e => e.Action == "Created");
        Assert.Equal("CWorks (Owner Person)", created.UserName);
        Assert.Equal(await AccountAsync(fx, org.Tenant), created.UserId);
    }

    /// <summary>R28: a request raised in a visit names the operator and never carries the hidden account's made-up address or phone.</summary>
    [SkippableFact]
    public async Task Work_request_in_a_visit_stores_no_support_address()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx, OperatorRole.Owner);
        await Ok(await OpenAsync(c, org.Tenant));
        object Request(string title) => new { title, siteId = org.Site, locationId = org.Location, priority = "Low", type = "Corrective" };

        var inVisit = Id(await Ok(await c.PostAsJsonAsync("/api/work-requests", Request("Light flickers (visit)"))));
        var byPerson = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-requests", Request("Light flickers (admin)"))));

        var visit = await DbAsync(fx, db => db.WorkRequests.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == inVisit));
        Assert.Equal("CWorks (Owner Person)", visit.RequesterName);
        Assert.Null(visit.RequesterEmail);
        Assert.Null(visit.RequesterPhone);
        Assert.Equal(JsonValueKind.Null, (await Ok(await c.GetAsync($"/api/work-requests/{inVisit}"))).GetProperty("requesterEmail").ValueKind);
        // The organization's own people still get their name and address copied in.
        var own = await DbAsync(fx, db => db.WorkRequests.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == byPerson));
        Assert.Equal("Admin", own.RequesterName);
        Assert.Equal(org.AdminEmail, own.RequesterEmail);
    }

    [SkippableFact]
    public async Task Name_survives_claims_refresh()
    {
        Skip.IfNot(refresh.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(refresh, emailOn: false);
        var c = await ConsoleAsync(refresh, OperatorRole.Owner);
        await Ok(await OpenAsync(c, org.Tenant));
        await Ok(await c.GetAsync("/api/auth/me")); // the claims are rebuilt on every request here: full_name is "CWorks support" again

        var asset = await AssetAsync(c, org, "Pump after a refresh");

        var created = Assert.Single(await EventsAsync(refresh, org.Tenant, "Asset", asset), e => e.Action == "Created");
        Assert.Equal("CWorks (Owner Person)", created.UserName);
    }

    [SkippableFact]
    public async Task Opening_is_logged_twice()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx, OperatorRole.Owner);

        await Ok(await OpenAsync(c, org.Tenant, "  Training for the stores team  "));

        var opened = Assert.Single(await LogAsync(fx, org.Tenant), e => e.Action == "ClientOpened");
        Assert.Equal("Training for the stores team", opened.Reason);
        Assert.Equal("Owner Person", opened.OperatorName);
        Assert.Equal("Loop Co", opened.ClientName);
        var account = await AccountAsync(fx, org.Tenant);
        var events = await EventsAsync(fx, org.Tenant, "AppUser", account);
        var started = Assert.Single(events, e => e.Action == "SupportVisitStarted");
        Assert.Equal("CWorks (Owner Person)", started.UserName);
        Assert.Equal(account, started.UserId);
        using var changes = JsonDocument.Parse(started.Changes!);
        Assert.Equal("Owner Person", changes.RootElement.GetProperty("operatorName").GetString());
        Assert.Equal("Training for the stores team", changes.RootElement.GetProperty("reason").GetString());
        Assert.DoesNotContain(events, e => e.Action == "SignedIn");
        Assert.Equal("Training for the stores team", Assert.Single(await VisitsAsync(fx, org.Tenant)).Reason);

        // The client's page in the console lists the visit.
        var page = await Ok(await c.GetAsync($"/api/operator/clients/{org.Tenant}"));
        var listed = Assert.Single(page.GetProperty("visits").EnumerateArray());
        Assert.Equal(["operatorName", "startedAt", "endedAt", "endedHow", "reason"], listed.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("Owner Person", listed.GetProperty("operatorName").GetString());
    }

    [SkippableFact]
    public async Task Refused_for_suspended_deleting_or_pending()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var c = await ConsoleAsync(fx, OperatorRole.Owner);

        var suspended = await OrgAsync(fx, emailOn: false);
        await Ok(await c.PostAsJsonAsync($"/api/operator/clients/{suspended.Tenant}/suspend", new { reason = "Unpaid invoice" }));
        var r = await OpenAsync(c, suspended.Tenant);
        await Bad(r);
        Assert.Equal("Reactivate the client first.", await TitleOf(r));

        var deleting = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, db =>
        {
            db.ClientDeletions.Add(new ClientDeletion { ClientId = deleting.Tenant, ClientName = "Loop Co", Slug = "loop", DeletedAt = DateTimeOffset.UtcNow, DeletedBy = "Owner Person", Counts = "{}" });
            return db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(c, deleting.Tenant)).StatusCode);

        var pending = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == pending.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.SignUpPendingSince, DateTimeOffset.UtcNow)));
        r = await OpenAsync(c, pending.Tenant);
        await Bad(r);
        Assert.Equal("This organization hasn't confirmed its sign-up.", await TitleOf(r));

        var active = await OrgAsync(fx, emailOn: false);
        await Bad(await OpenAsync(c, active.Tenant, new string('x', 201)));

        foreach (var t in new[] { suspended.Tenant, deleting.Tenant, pending.Tenant, active.Tenant }) Assert.Empty(await VisitsAsync(fx, t));
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode); // no client sign-in was written
    }

    [SkippableFact]
    public async Task Opening_another_ends_the_first()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var a = await OrgAsync(fx, emailOn: false);
        var b = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx, OperatorRole.Owner);

        await Ok(await OpenAsync(c, a.Tenant));
        await Ok(await OpenAsync(c, b.Tenant));

        var first = Assert.Single(await VisitsAsync(fx, a.Tenant));
        Assert.Equal(SupportVisitEnds.OpenedAnother, first.EndedHow);
        Assert.NotNull(first.EndedAt);
        Assert.NotNull(await DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().Where(s => s.Id == first.UserSessionId).Select(s => s.RevokedAt).SingleAsync()));
        var ended = Assert.Single(await LogAsync(fx, a.Tenant), e => e.Action == "ClientVisitEnded");
        Assert.Equal("Owner Person", ended.OperatorName);
        Assert.Contains(SupportVisitEnds.OpenedAnother, ended.Changes);
        Assert.Single(await EventsAsync(fx, a.Tenant, "AppUser", await AccountAsync(fx, a.Tenant)), e => e.Action == "SupportVisitEnded");

        var second = Assert.Single(await VisitsAsync(fx, b.Tenant));
        Assert.Null(second.EndedAt);
        var r = await c.GetAsync("/api/auth/me");
        Assert.Equal(b.Tenant, (await Ok(r)).GetProperty("support").GetProperty("clientId").GetGuid());
        Assert.Equal(second.Id.ToString(), Assert.Single(r.Headers.GetValues(VisitHeader)));
    }

    [SkippableFact]
    public async Task Two_operators_at_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var owner = await ConsoleAsync(fx, OperatorRole.Owner);
        var support = await ConsoleAsync(fx, OperatorRole.Support);
        await Ok(await OpenAsync(owner, org.Tenant));
        await Ok(await OpenAsync(support, org.Tenant));

        var byOwner = await AssetAsync(owner, org, "Owner's pump");
        var bySupport = await AssetAsync(support, org, "Support's pump");

        Assert.Equal("CWorks (Owner Person)", Assert.Single(await EventsAsync(fx, org.Tenant, "Asset", byOwner), e => e.Action == "Created").UserName);
        Assert.Equal("CWorks (Support Person)", Assert.Single(await EventsAsync(fx, org.Tenant, "Asset", bySupport), e => e.Action == "Created").UserName);
        Assert.All(await VisitsAsync(fx, org.Tenant), v => Assert.Null(v.EndedAt)); // one support account, two visits
    }

    [SkippableFact]
    public async Task Leave_ends_and_returns()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx, OperatorRole.Owner);
        await Ok(await OpenAsync(c, org.Tenant));

        var left = await Ok(await c.PostAsync("/api/auth/support/leave", null));

        Assert.Equal(org.Tenant, left.GetProperty("clientId").GetGuid());
        var visit = Assert.Single(await VisitsAsync(fx, org.Tenant));
        Assert.Equal(SupportVisitEnds.Left, visit.EndedHow);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        var ended = Assert.Single(await LogAsync(fx, org.Tenant), e => e.Action == "ClientVisitEnded");
        using var changes = JsonDocument.Parse(ended.Changes!);
        Assert.Equal(SupportVisitEnds.Left, changes.RootElement.GetProperty("how").GetString());
        Assert.InRange(changes.RootElement.GetProperty("minutes").GetInt32(), 0, 1); // rounded to whole minutes (R10: a slow run can pass 30 seconds)
        var end = Assert.Single(await EventsAsync(fx, org.Tenant, "AppUser", await AccountAsync(fx, org.Tenant)), e => e.Action == "SupportVisitEnded");
        Assert.Equal("CWorks (Owner Person)", end.UserName);
        // The console is still signed in.
        await Ok(await c.GetAsync($"/api/operator/clients/{org.Tenant}"));
    }

    [SkippableFact]
    public async Task Signing_out_ends_the_visit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx, OperatorRole.Owner);
        await Ok(await OpenAsync(c, org.Tenant));

        await Ok(await c.PostAsync("/api/auth/logout", null));

        Assert.Equal(SupportVisitEnds.Left, Assert.Single(await VisitsAsync(fx, org.Tenant)).EndedHow);
        var events = await EventsAsync(fx, org.Tenant, "AppUser", await AccountAsync(fx, org.Tenant));
        Assert.Single(events, e => e.Action == "SupportVisitEnded");
        Assert.DoesNotContain(events, e => e.Action == "SignedOut"); // the visit's end line says it
        Assert.Single(await LogAsync(fx, org.Tenant), e => e.Action == "ClientVisitEnded");
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
    }

    /// <summary>The gate's support-visit session skips every sign-in step, so it starts one only for the support account and an open visit of its organization.</summary>
    [SkippableFact]
    public async Task Only_the_support_account_starts_a_visit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var a = await OrgAsync(fx, emailOn: false);
        var b = await OrgAsync(fx, emailOn: false);
        var supportA = await DbAsync(fx, db => SupportAccounts.EnsureAsync(db, a.Tenant, default));
        var supportB = await DbAsync(fx, db => SupportAccounts.EnsureAsync(db, b.Tenant, default));
        var person = await DbAsync(fx, db => db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == a.AdminId));
        SupportVisit Visit(DateTimeOffset? endedAt = null, Guid? sessionId = null) => new()
        {
            TenantId = a.Tenant, OperatorId = Guid.NewGuid(), OperatorName = "Mona", OperatorSessionId = Guid.NewGuid(), StartedAt = DateTimeOffset.UtcNow,
            EndedAt = endedAt, EndedHow = endedAt is null ? null : SupportVisitEnds.Left, UserSessionId = sessionId,
        };
        var open = Visit();
        var ended = Visit(endedAt: DateTimeOffset.UtcNow);
        var started = Visit(sessionId: Guid.NewGuid());
        await DbAsync(fx, db => { db.SupportVisits.AddRange(open, ended, started); return db.SaveChangesAsync(); });
        using var scope = fx.Factory!.Services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };

        await Assert.ThrowsAsync<InvalidOperationException>(() => SignInGate.StartSupportVisitAsync(http, person, open, default));
        // What is saved decides, not the object passed in.
        var posing = new AppUser { Id = person.Id, TenantId = a.Tenant, FullName = person.FullName, IsSupportAccount = true };
        await Assert.ThrowsAsync<InvalidOperationException>(() => SignInGate.StartSupportVisitAsync(http, posing, open, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SignInGate.StartSupportVisitAsync(http, supportB, open, default)); // another organization's
        await Assert.ThrowsAsync<InvalidOperationException>(() => SignInGate.StartSupportVisitAsync(http, supportA, ended, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SignInGate.StartSupportVisitAsync(http, supportA, started, default));

        Assert.Equal(0, await DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().CountAsync(s => s.SupportVisitId != null && (s.TenantId == a.Tenant || s.TenantId == b.Tenant))));
        Assert.Equal(0, await DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().CountAsync(s => s.UserId == supportA.Id || s.UserId == supportB.Id)));
    }

    /// <summary>Review Focus 4: a start that fails (or is cancelled when the console tab closes) ends its visit instead of leaving it open with no session.</summary>
    [SkippableTheory]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(OperationCanceledException))]
    public async Task A_failed_start_ends_the_visit(Type failure)
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx, OperatorRole.Owner);
        await Ok(await OpenAsync(c, org.Tenant));
        var visit = Assert.Single(await VisitsAsync(fx, org.Tenant));
        var cache = fx.Factory!.Services.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>();

        using var scope = fx.Factory.Services.CreateScope();
        await Assert.ThrowsAsync(failure, () => SupportVisits.OpenOrEndAsync(scope.ServiceProvider, cache, visit.Id, () => throw (Exception)Activator.CreateInstance(failure)!));

        var ended = Assert.Single(await VisitsAsync(fx, org.Tenant));
        Assert.Equal(SupportVisitEnds.OpenFailed, ended.EndedHow);
        Assert.NotNull(ended.EndedAt);
        Assert.Contains(SupportVisitEnds.OpenFailed, Assert.Single(await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == org.Tenant && a.Action == "SupportVisitEnded").ToListAsync())).Changes);
        Assert.Contains(SupportVisitEnds.OpenFailed, Assert.Single(await DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == org.Tenant && e.Action == "ClientVisitEnded").ToListAsync())).Changes);
        Assert.NotNull(await DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().Where(s => s.Id == ended.UserSessionId).Select(s => s.RevokedAt).SingleAsync()));
        Assert.Equal(0, await DbAsync(fx, db => db.SupportVisits.IgnoreQueryFilters().CountAsync(v => v.TenantId == org.Tenant && v.EndedAt == null)));
    }

    [SkippableFact]
    public async Task Leave_is_not_for_people()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);

        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PostAsync("/api/auth/support/leave", null)).StatusCode);
        await Ok(await org.Admin.GetAsync("/api/auth/me")); // still signed in
    }

    private static async Task<JsonElement> MeUserAsync(HttpClient c) => (await Ok(await c.GetAsync("/api/auth/me"))).GetProperty("user");

    [SkippableFact]
    public async Task Visit_language_stays_on_the_visit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx, OperatorRole.Owner);
        await Ok(await OpenAsync(c, org.Tenant));

        await Ok(await c.PutAsJsonAsync("/api/auth/me/language", new { language = "ar" }));

        Assert.Equal("ar", Assert.Single(await VisitsAsync(fx, org.Tenant)).Language);
        var account = await AccountAsync(fx, org.Tenant);
        Assert.Null(await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == account).Select(u => u.Language).SingleAsync()));
        var user = await MeUserAsync(c);
        Assert.Equal("ar", user.GetProperty("language").GetString());
        Assert.Equal("ar", user.GetProperty("languageChoice").GetString());

        await Ok(await c.PutAsJsonAsync("/api/auth/me/language", new { language = (string?)null }));

        user = await MeUserAsync(c);
        Assert.Equal("en", user.GetProperty("language").GetString());
        Assert.Equal(JsonValueKind.Null, user.GetProperty("languageChoice").ValueKind);
        Assert.Null(Assert.Single(await VisitsAsync(fx, org.Tenant)).Language);
    }

    [SkippableFact]
    public async Task A_new_visit_opens_in_the_default()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx, OperatorRole.Owner);
        await Ok(await OpenAsync(c, org.Tenant));
        await Ok(await c.PutAsJsonAsync("/api/auth/me/language", new { language = "ar" }));
        await Ok(await c.PostAsync("/api/auth/support/leave", null));

        await Ok(await OpenAsync(c, org.Tenant));
        var again = await MeUserAsync(c);
        Assert.Equal("en", again.GetProperty("language").GetString());
        Assert.Equal(JsonValueKind.Null, again.GetProperty("languageChoice").ValueKind);

        var second = await ConsoleAsync(fx, OperatorRole.Support);
        await Ok(await OpenAsync(second, org.Tenant));
        var other = await MeUserAsync(second);
        Assert.Equal("en", other.GetProperty("language").GetString());
        Assert.Equal(JsonValueKind.Null, other.GetProperty("languageChoice").ValueKind);
    }

    [SkippableFact]
    public async Task People_keep_their_own_language()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);

        await Ok(await org.Admin.PutAsJsonAsync("/api/auth/me/language", new { language = "ar" }));

        Assert.Equal("ar", await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).Select(u => u.Language).SingleAsync()));
        Assert.Equal("ar", (await MeUserAsync(org.Admin)).GetProperty("languageChoice").GetString());
    }
}
