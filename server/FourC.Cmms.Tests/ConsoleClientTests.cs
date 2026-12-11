using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;

namespace FourC.Cmms.Tests;

/// <summary>
/// The console's clients (0.29.4): creating an organization and inviting its first administrator, the plan and its log on both sides,
/// suspending and reactivating, administrators' links and sign-out, and usage. The console shows counts, dates and settings, never records.
/// </summary>
public class ConsoleClientTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly Regex TokenIn = new(@"/set-password\?token=([A-Za-z0-9_\-]+)");
    private static DateOnly Utc => DateOnly.FromDateTime(DateTime.UtcNow);

    private Task<HttpClient> OwnerAsync() => OperatorClientAsync(OperatorRole.Owner);

    private async Task<HttpClient> OperatorClientAsync(OperatorRole role) => await SignedInAsync(fx, await OperatorAsync(fx, role));

    private Task<Tenant> TenantAsync(Guid tenant) => DbAsync(fx, db => db.Tenants.AsNoTracking().FirstAsync(t => t.Id == tenant));

    private Task SetAsync(Guid tenant, Action<Tenant> change) => DbAsync(fx, async db =>
    {
        var t = await db.Tenants.FirstAsync(x => x.Id == tenant);
        change(t);
        await db.SaveChangesAsync();
        return 0;
    });

    private async Task<SubscriptionState> ApplyAsync(Guid tenant)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        return await Subscriptions.ApplyAsync(scope.ServiceProvider, tenant, DateTimeOffset.UtcNow, "CMX", null, CancellationToken.None);
    }

    private Task<List<OperatorLogEntry>> LogAsync(Guid client) =>
        DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == client).OrderBy(e => e.At).ToListAsync());

    private static object Plan(string kind = "Paid", int? office = null, int? technicians = null, DateOnly? startsOn = null, DateOnly? endsOn = null, string? notes = null) =>
        new { kind, officeUserLimit = office, technicianLimit = technicians, startsOn, endsOn, notes };

    private static string[] Names(JsonElement e) => e.EnumerateObject().Select(p => p.Name).ToArray();

    /// <summary>An Owner signed in on a second host whose database commands pass through <paramref name="interceptor"/>.</summary>
    private async Task<HttpClient> OwnerOnHostAsync(Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor interceptor)
    {
        var op = await OperatorAsync(fx, OperatorRole.Owner);
        await DbAsync(fx, db => db.Operators.Where(o => o.Id == op.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.LastTotpStep, (long?)null)));
        var host = fx.Factory!.WithWebHostBuilder(b => b.ConfigureServices(s => s.ConfigureDbContext<FourC.Cmms.Core.Data.CmmsDbContext>(o => o.AddInterceptors(interceptor))));
        var c = host.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = true });
        await Ok(await PasswordAsync(c, op.Email, OpPassword));
        await Ok(await c.PostAsJsonAsync("/api/operator/auth/code", new { code = Totp.Compute(op.Secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) }));
        return c;
    }

    [SkippableFact]
    public async Task A_client_deleted_while_its_plan_is_saved_answers_not_found()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        string? target = null;
        var touch = new TouchOnce(async () =>
        {
            var id = Guid.Parse(target!);
            await DbAsync(fx, db => OrganizationEraser.EraseAsync(db, id, _ => Task.FromResult(true), CancellationToken.None));
        });
        var racing = await OwnerOnHostAsync(touch);
        // The save (the client's row and the operator log) takes the client's row lock first (0.29.7); the client goes just before that.
        const string Save = "FROM [Tenants] WITH (UPDLOCK, ROWLOCK)";

        async Task<Guid> OrgToDeleteAsync(Action<Tenant>? prepare = null)
        {
            var org = await OrgAsync(fx, emailOn: false);
            if (prepare is not null) await SetAsync(org.Tenant, prepare);
            target = org.Tenant.ToString();
            return org.Tenant;
        }
        async Task AssertGoneAsync(HttpResponseMessage r, Guid tenant)
        {
            Assert.True(touch.Fired, "the save was never seen");
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            Assert.Equal(ConsoleClientEndpoints.ClientNotFound, JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
            Assert.False(await DbAsync(fx, db => db.Tenants.AnyAsync(t => t.Id == tenant)));
        }

        var plan = await OrgToDeleteAsync();
        touch.Arm(Save);
        await AssertGoneAsync(await racing.PutAsJsonAsync($"/api/operator/clients/{plan}/plan", Plan(endsOn: Utc.AddDays(90))), plan);

        var suspend = await OrgToDeleteAsync();
        touch.Arm(Save);
        await AssertGoneAsync(await racing.PostAsJsonAsync($"/api/operator/clients/{suspend}/suspend", new { reason = "Unpaid invoice" }), suspend);

        var reactivate = await OrgToDeleteAsync(t => t.SuspendedManually = true);
        touch.Arm(Save);
        await AssertGoneAsync(await racing.PostAsJsonAsync($"/api/operator/clients/{reactivate}/reactivate", new { reason = "Paid", noEnd = true }), reactivate);
    }

    [SkippableFact]
    public async Task A_new_client_starts_with_maps_off()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var id = Id(await Ok(await owner.PostAsJsonAsync("/api/operator/clients", new
        {
            name = "No Maps Co", defaultLanguage = "en", kind = "Paid", officeUserLimit = 3, technicianLimit = 10,
            startsOn = Utc, adminName = "First Admin", adminEmail = Addr("first-admin"),
        })));
        var t = await TenantAsync(id);
        Assert.False(t.Settings.Maps.On);
        Assert.False(t.Settings.Maps.CheckIn);
    }

    [SkippableFact]
    public async Task Owner_creates_a_trial_and_the_admin_is_invited()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var email = Addr("first-admin");
        var id = Id(await Ok(await owner.PostAsJsonAsync("/api/operator/clients", new
        {
            name = "Nile Trial Co", defaultLanguage = "ar", kind = "Trial", officeUserLimit = 3, technicianLimit = 10,
            startsOn = Utc, endsOn = Utc.AddDays(60), notes = "Contract 42", adminName = "First Admin", adminEmail = email,
        })));

        var t = await TenantAsync(id);
        Assert.Equal("Nile Trial Co", t.Name);
        Assert.StartsWith("nile-trial-co", t.Slug);
        Assert.Equal(PlanKind.Trial, t.Kind);
        Assert.Equal(3, t.OfficeUserLimit);
        Assert.Equal(10, t.TechnicianLimit);
        Assert.Equal(Utc, t.StartsOn);
        Assert.Equal(Utc.AddDays(60), t.EndsOn);
        Assert.Equal("Contract 42", t.PlanNotes);
        Assert.Equal("ar", t.Settings.DefaultLanguage);
        Assert.Equal(SubscriptionState.Active, t.State);
        Assert.True(t.IsActive);

        // The administrator has no password and no password history: they choose one from the e-mailed invitation.
        var admin = await DbAsync(fx, db => db.Users.AsNoTracking().SingleAsync(u => u.TenantId == id));
        Assert.Equal(email, admin.Email);
        Assert.Equal("First Admin", admin.FullName);
        Assert.Null(admin.PasswordHash);
        Assert.NotNull(admin.InvitedAt);
        Assert.Empty(await DbAsync(fx, db => db.PasswordHistories.IgnoreQueryFilters().Where(h => h.UserId == admin.Id).ToListAsync()));
        var link = await DbAsync(fx, db => db.PasswordLinks.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.UserId == admin.Id));
        Assert.Equal(PasswordLinkPurpose.Invite, link.Purpose);
        Assert.Equal(id, link.TenantId);
        var row = Assert.Single(await RowsAsync(fx, email));
        Assert.Equal(id, row.TenantId);
        var token = TokenIn.Match(WithToken(fx, row)).Groups[1].Value;
        Assert.NotEmpty(token);

        // The link works: the administrator sets a password, signs in, and is in the new organization with every permission.
        var c = fx.Client();
        await Ok(await c.PostAsJsonAsync("/api/auth/set-password", new { token, password = "Brand-new-Passw0rd!" }));
        await Ok(await c.PostAsJsonAsync("/api/auth/login", new { email, password = "Brand-new-Passw0rd!", rememberMe = false }));
        var me = await Ok(await c.GetAsync("/api/auth/me"));
        Assert.Equal(id, me.GetProperty("tenant").GetProperty("id").GetGuid());
        await Ok(await c.GetAsync("/api/roles")); // users.manage: the Administrator role

        var created = Assert.Single(await LogAsync(id));
        Assert.Equal("ClientCreated", created.Action);
        Assert.Equal("Owner Person", created.OperatorName);
        Assert.Equal("Nile Trial Co", created.ClientName);
        Assert.Contains("Trial", created.Changes);
        Assert.DoesNotContain(email, created.Changes!); // names, never addresses

        var list = await Ok(await owner.GetAsync("/api/operator/clients"));
        var mine = list.EnumerateArray().Single(r => Id(r) == id);
        Assert.Equal("Trial", mine.GetProperty("kind").GetString());
        Assert.Equal("Active", mine.GetProperty("state").GetString());
        Assert.Equal(1, mine.GetProperty("office").GetInt32());
        Assert.Equal(3, mine.GetProperty("officeLimit").GetInt32());
        Assert.Equal(0, mine.GetProperty("technicians").GetInt32());
        Assert.Equal(10, mine.GetProperty("technicianLimit").GetInt32());
        Assert.False(mine.GetProperty("overLimit").GetBoolean());
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("usageDay").ValueKind); // no day recorded yet
    }

    [SkippableFact]
    public async Task Validation_refuses_bad_plans()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var existing = await OrgAsync(fx, emailOn: false);
        var existingSlug = (await TenantAsync(existing.Tenant)).Slug;
        object Client(string name = "Refused Co", string? slug = null, string language = "en", string kind = "Paid", int? office = null, int? technicians = null,
            DateOnly? startsOn = null, DateOnly? endsOn = null, string? email = null) =>
            new { name, slug, defaultLanguage = language, kind, officeUserLimit = office, technicianLimit = technicians, startsOn, endsOn, adminName = "Admin", adminEmail = email ?? Addr("admin") };

        Assert.Contains("office users limit", await Bad(await owner.PostAsJsonAsync("/api/operator/clients", Client(office: 0))));
        Assert.Contains("trial needs an end date", await Bad(await owner.PostAsJsonAsync("/api/operator/clients", Client(kind: "Trial"))));
        Assert.Contains("already used", await Bad(await owner.PostAsJsonAsync("/api/operator/clients", Client(email: existing.AdminEmail.ToUpperInvariant()))));
        Assert.Contains("short name", await Bad(await owner.PostAsJsonAsync("/api/operator/clients", Client(slug: existingSlug))));
        await Bad(await owner.PostAsJsonAsync("/api/operator/clients", Client(technicians: -1)));
        await Bad(await owner.PostAsJsonAsync("/api/operator/clients", Client(startsOn: Utc, endsOn: Utc.AddDays(-1))));
        await Bad(await owner.PostAsJsonAsync("/api/operator/clients", Client(language: "fr")));
        await Bad(await owner.PostAsJsonAsync("/api/operator/clients", Client(name: new string('x', 201))));
        await Bad(await owner.PostAsJsonAsync("/api/operator/clients", Client(slug: "Not A Slug")));
        await Bad(await owner.PostAsJsonAsync("/api/operator/clients", Client(email: "not-an-address")));
        Assert.Empty(await DbAsync(fx, db => db.Tenants.AsNoTracking().Where(t => t.Name == "Refused Co").ToListAsync()));

        // A plan change is checked the same way, and nothing changes.
        Assert.Contains("office users limit", await Bad(await owner.PutAsJsonAsync($"/api/operator/clients/{existing.Tenant}/plan", Plan(office: 0))));
        Assert.Contains("trial needs an end date", await Bad(await owner.PutAsJsonAsync($"/api/operator/clients/{existing.Tenant}/plan", Plan(kind: "Trial"))));
        await Bad(await owner.PutAsJsonAsync($"/api/operator/clients/{existing.Tenant}/plan", Plan(startsOn: Utc, endsOn: Utc.AddDays(-1))));
        var t = await TenantAsync(existing.Tenant);
        Assert.Equal(PlanKind.Paid, t.Kind);
        Assert.Null(t.OfficeUserLimit);
        Assert.Empty(await LogAsync(existing.Tenant));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsJsonAsync($"/api/operator/clients/{Guid.NewGuid()}/plan", Plan())).StatusCode);
    }

    [SkippableFact]
    public async Task Client_page_shows_counts_not_records()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        const string assetName = "Zircon Chiller 7731";
        const string title = "Replace the Quokka valve 4412";
        var asset = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new { name = assetName, siteId = org.Site, locationId = org.Location, status = "Active", criticality = "High", warrantyType = "None" })));
        await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title, siteId = org.Site, assetId = asset, type = "Corrective", priority = "Low" }));
        await UserAsync(fx, org.Admin, "Technician");
        await UserAsync(fx, org.Admin, "Requester");

        var r = await owner.GetAsync($"/api/operator/clients/{org.Tenant}");
        var body = await r.Content.ReadAsStringAsync();
        var page = await Ok(r);

        Assert.Equal(["id", "name", "slug", "kind", "state", "startsOn", "endsOn", "notes", "defaultLanguage", "suspendedManually", "stateChangedAt", "setupSince", "wentLiveAt", "practice", "readOnlyUntil",
            "deletionDueOn", "officeLimit", "technicianLimit", "usage", "admins", "history", "exports", "log", "visits"], Names(page));
        Assert.DoesNotContain(assetName, body);
        Assert.DoesNotContain(title, body);

        var usage = page.GetProperty("usage");
        Assert.Equal(["office", "technicians", "requesters", "activePeople30", "lastSignInAt", "storageBytes", "workOrders30", "aiActionsMonth", "aiCostMonth", "devices"], Names(usage));
        Assert.Equal(1, usage.GetProperty("office").GetInt32());
        Assert.Equal(1, usage.GetProperty("technicians").GetInt32());
        Assert.Equal(1, usage.GetProperty("requesters").GetInt32());
        Assert.Equal(1, usage.GetProperty("workOrders30").GetInt32());
        Assert.Equal(3, usage.GetProperty("activePeople30").GetInt32()); // the three who signed in
        Assert.Equal(3, usage.GetProperty("devices").GetInt32()); // the administrator's, the technician's and the requester's

        var admin = Assert.Single(page.GetProperty("admins").EnumerateArray()); // only the people allowed to manage settings
        Assert.Equal(["id", "fullName", "email", "invited", "lastSignInAt"], Names(admin));
        Assert.Equal(org.AdminId, Id(admin));
        Assert.Equal(org.AdminEmail, admin.GetProperty("email").GetString());
        Assert.False(admin.GetProperty("invited").GetBoolean());

        var history = page.GetProperty("history").EnumerateArray().ToList();
        Assert.Equal(12, history.Count);
        Assert.All(history, h => Assert.Equal(["month", "users", "workOrders"], Names(h)));
        Assert.Equal(DateTime.UtcNow.ToString("yyyy-MM"), history[^1].GetProperty("month").GetString());
        Assert.Equal(DateTime.UtcNow.AddMonths(-11).ToString("yyyy-MM"), history[0].GetProperty("month").GetString());
        Assert.Equal(1, history[^1].GetProperty("workOrders").GetInt32());
        Assert.Equal(JsonValueKind.Null, history[^1].GetProperty("users").ValueKind); // no usage day yet

        // Once a day is recorded, the month shows its users (office and technicians).
        using (var scope = fx.Factory!.Services.CreateScope()) await ClientUsage.RecordDayAsync(scope.ServiceProvider, DateTimeOffset.UtcNow, CancellationToken.None);
        var again = await Ok(await owner.GetAsync($"/api/operator/clients/{org.Tenant}"));
        Assert.Equal(2, again.GetProperty("history").EnumerateArray().Last().GetProperty("users").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/operator/clients/{Guid.NewGuid()}")).StatusCode);
    }

    /// <summary>
    /// The page's twelve months (0.46.3 hotfix: read in one query instead of twelve): a work order counts in the UTC month it was made, from
    /// the first instant of the month to the last; deleted ones, another organization's and ones older than the twelve months don't.
    /// </summary>
    [SkippableFact]
    public async Task History_counts_each_months_work_orders_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var other = await OrgAsync(fx, emailOn: false);
        async Task<Guid> MadeAsync(Loop.Org o, DateTimeOffset? at, bool deleted = false)
        {
            var id = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/work-orders", new { title = "History", siteId = o.Site, type = "Corrective", priority = "Low" })));
            if (at is { } when)
                await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == id)
                    .ExecuteUpdateAsync(u => u.SetProperty(w => w.CreatedAt, when).SetProperty(w => w.IsDeleted, deleted)));
            return id;
        }
        var utc = DateTime.UtcNow;
        var thisMonth = new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var first = thisMonth.AddMonths(-11);

        await MadeAsync(org, null);                                        // this month
        await MadeAsync(org, thisMonth.AddTicks(-1));                      // the last instant of last month
        await MadeAsync(org, thisMonth.AddMonths(-3));                     // the first instant of three months ago
        await MadeAsync(org, thisMonth.AddMonths(-3).AddDays(9));          // and later that month
        await MadeAsync(org, thisMonth.AddMonths(-2).AddDays(3), deleted: true);
        await MadeAsync(other, thisMonth.AddMonths(-2).AddDays(3));        // another organization's
        await MadeAsync(org, first);                                       // the first instant of the twelve months
        await MadeAsync(org, first.AddTicks(-1));                          // just before them

        var history = (await Ok(await owner.GetAsync($"/api/operator/clients/{org.Tenant}"))).GetProperty("history").EnumerateArray().ToList();
        Assert.Equal(12, history.Count);
        int[] expected = [1, 0, 0, 0, 0, 0, 0, 0, 2, 0, 1, 1];
        Assert.Equal(expected, history.Select(h => h.GetProperty("workOrders").GetInt32()).ToArray());
        Assert.Equal(first.ToString("yyyy-MM"), history[0].GetProperty("month").GetString());
    }

    [SkippableFact]
    public async Task Plan_changes_are_logged_on_both_sides()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        await SetAsync(org.Tenant, t => { t.EndsOn = Utc.AddDays(20); t.ReminderSent = 30; });
        Assert.Equal(SubscriptionState.EndingSoon, await ApplyAsync(org.Tenant));
        const string notes = "Secret contract 77";

        await Ok(await owner.PutAsJsonAsync($"/api/operator/clients/{org.Tenant}/plan", Plan(office: 5, technicians: 20, startsOn: Utc, endsOn: Utc.AddDays(200), notes: notes)));

        var t = await TenantAsync(org.Tenant);
        Assert.Equal(5, t.OfficeUserLimit);
        Assert.Equal(20, t.TechnicianLimit);
        Assert.Equal(Utc.AddDays(200), t.EndsOn);
        Assert.Equal(notes, t.PlanNotes);
        Assert.Null(t.ReminderSent); // a new end date: its reminders start afresh

        var entry = Assert.Single(await LogAsync(org.Tenant), e => e.Action == "PlanChanged");
        Assert.Equal("Owner Person", entry.OperatorName);
        Assert.Contains(notes, entry.Changes);
        var changes = JsonDocument.Parse(entry.Changes!).RootElement;
        Assert.Equal(JsonValueKind.Null, changes.GetProperty("officeUserLimit").GetProperty("from").ValueKind);
        Assert.Equal(5, changes.GetProperty("officeUserLimit").GetProperty("to").GetInt32());

        // The client's own activity log says what changed, as CWorks, without CWorks' notes.
        var theirs = Assert.Single(await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.TenantId == org.Tenant && a.Action == "PlanChanged").ToListAsync()));
        Assert.Equal("Tenant", theirs.EntityType);
        Assert.Equal(org.Tenant, theirs.EntityId);
        Assert.Equal("CWorks", theirs.UserName);
        Assert.Contains("officeUserLimit", theirs.Changes);
        Assert.Contains("endsOn", theirs.Changes);
        Assert.DoesNotContain(notes, theirs.Changes!);
        Assert.DoesNotContain("notes", theirs.Changes!, StringComparison.OrdinalIgnoreCase);

        // The ending-soon state the old date gave is gone: the new date is months away.
        Assert.Equal(SubscriptionState.Active, t.State);
        Assert.Equal("Owner Person", (await LogAsync(org.Tenant)).Last(e => e.Action == "SubscriptionStateChanged").OperatorName);

        // The same plan again changes nothing and logs nothing.
        await Ok(await owner.PutAsJsonAsync($"/api/operator/clients/{org.Tenant}/plan", Plan(office: 5, technicians: 20, startsOn: Utc, endsOn: Utc.AddDays(200), notes: notes)));
        Assert.Single(await LogAsync(org.Tenant), e => e.Action == "PlanChanged");

        // Only the notes: CWorks' log only.
        await Ok(await owner.PutAsJsonAsync($"/api/operator/clients/{org.Tenant}/plan", Plan(office: 5, technicians: 20, startsOn: Utc, endsOn: Utc.AddDays(200), notes: "Renewed by phone")));
        Assert.Equal(2, (await LogAsync(org.Tenant)).Count(e => e.Action == "PlanChanged"));
        Assert.Single(await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == org.Tenant && a.Action == "PlanChanged").ToListAsync()));
    }

    [SkippableFact]
    public async Task Extending_the_end_date_brings_a_paused_client_back()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        await SetAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-20));
        Assert.Equal(SubscriptionState.Suspended, await ApplyAsync(org.Tenant));
        Assert.False((await TenantAsync(org.Tenant)).IsActive);

        var answer = await Ok(await owner.PutAsJsonAsync($"/api/operator/clients/{org.Tenant}/plan", Plan(endsOn: Utc.AddDays(365))));

        Assert.Equal("Active", answer.GetProperty("state").GetString());
        var t = await TenantAsync(org.Tenant);
        Assert.Equal(SubscriptionState.Active, t.State);
        Assert.True(t.IsActive);
        Assert.Null(t.SuspendedOn);
        var back = await Ok(await owner.GetAsync($"/api/operator/clients/{org.Tenant}"));
        Assert.Equal("Active", back.GetProperty("state").GetString());
        await Ok(await fx.Client().PostAsJsonAsync("/api/auth/login", new { email = org.AdminEmail, password = "Passw0rd!x", rememberMe = false }));
        var moves = (await LogAsync(org.Tenant)).Where(e => e.Action == "SubscriptionStateChanged").ToList();
        Assert.Equal("Owner Person", moves[^1].OperatorName); // the move back is the operator's

        // A manual suspension holds, however far the date moves.
        await Ok(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/suspend", new { reason = "Unpaid invoice" }));
        await Ok(await owner.PutAsJsonAsync($"/api/operator/clients/{org.Tenant}/plan", Plan(endsOn: Utc.AddDays(700))));
        var held = await TenantAsync(org.Tenant);
        Assert.Equal(SubscriptionState.Suspended, held.State);
        Assert.True(held.SuspendedManually);
        Assert.False(held.IsActive);
    }

    [SkippableFact]
    public async Task Reactivate_needs_a_future_end_date()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        await SetAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-3));
        Assert.Equal(SubscriptionState.ReadOnly, await ApplyAsync(org.Tenant));

        await Bad(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/suspend", new { reason = " " }));
        await Ok(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/suspend", new { reason = "Not paid" }));
        var suspended = await TenantAsync(org.Tenant);
        Assert.Equal(SubscriptionState.Suspended, suspended.State);
        Assert.True(suspended.SuspendedManually);
        Assert.Equal(Utc, suspended.SuspendedOn); // the organization's own today (UTC here)
        Assert.False(suspended.IsActive);
        Assert.Equal(HttpStatusCode.Unauthorized, (await org.Admin.GetAsync("/api/auth/me")).StatusCode);
        var page = await Ok(await owner.GetAsync($"/api/operator/clients/{org.Tenant}"));
        Assert.True(page.GetProperty("suspendedManually").GetBoolean());
        Assert.Equal(Iso(Utc.AddDays(90)), page.GetProperty("deletionDueOn").GetString());
        Assert.Equal(Iso(Utc.AddDays(11)), page.GetProperty("readOnlyUntil").GetString());

        // Ends on has passed: a new, future date (or no end) is needed.
        const string needed = "Choose a new end date, or no end.";
        Assert.Contains(needed, await Bad(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/reactivate", new { reason = "Paid" })));
        Assert.Contains(needed, await Bad(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/reactivate", new { reason = "Paid", endsOn = Utc })));
        await Bad(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/reactivate", new { endsOn = Utc.AddDays(90) })); // no reason
        Assert.True((await TenantAsync(org.Tenant)).SuspendedManually);

        var answer = await Ok(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/reactivate", new { reason = "Paid", endsOn = Utc.AddDays(90) }));
        Assert.Equal("Active", answer.GetProperty("state").GetString());
        var back = await TenantAsync(org.Tenant);
        Assert.Equal(SubscriptionState.Active, back.State);
        Assert.False(back.SuspendedManually);
        Assert.True(back.IsActive);
        Assert.Equal(Utc.AddDays(90), back.EndsOn);
        Assert.Null(back.SuspendedOn);

        // Suspended by hand while Ends on is still ahead: Reactivate needs no new date. "No end" works too.
        await Ok(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/suspend", new { reason = "Dispute" }));
        Assert.Contains("already suspended", await Bad(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/suspend", new { reason = "Again" })));
        await Ok(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/reactivate", new { reason = "Settled" }));
        Assert.Equal(Utc.AddDays(90), (await TenantAsync(org.Tenant)).EndsOn);
        await Ok(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/suspend", new { reason = "Audit" }));
        await Ok(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/reactivate", new { reason = "Done", noEnd = true }));
        var open = await TenantAsync(org.Tenant);
        Assert.Null(open.EndsOn);
        Assert.Equal(SubscriptionState.Active, open.State);
        Assert.Contains("isn't suspended", await Bad(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/reactivate", new { reason = "Nothing to do" })));

        var log = await LogAsync(org.Tenant);
        Assert.Equal(["ClientSuspended", "ClientReactivated", "ClientSuspended", "ClientReactivated", "ClientSuspended", "ClientReactivated"],
            log.Where(e => e.Action is "ClientSuspended" or "ClientReactivated").Select(e => e.Action).ToArray());
        Assert.Equal("Not paid", log.First(e => e.Action == "ClientSuspended").Reason);
        Assert.Equal("Paid", log.First(e => e.Action == "ClientReactivated").Reason);
        // The client's activity log hears of the new end date, as CWorks.
        Assert.NotEmpty(await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.TenantId == org.Tenant && a.Action == "PlanChanged" && a.UserName == "CWorks").ToListAsync()));

        // The new end, like any plan's, can't be before Starts on.
        var later = await OrgAsync(fx, emailOn: false);
        await SetAsync(later.Tenant, t => t.StartsOn = Utc.AddDays(100));
        await Ok(await owner.PostAsJsonAsync($"/api/operator/clients/{later.Tenant}/suspend", new { reason = "Early" }));
        Assert.Contains("Ends on can't be before Starts on.",
            await Bad(await owner.PostAsJsonAsync($"/api/operator/clients/{later.Tenant}/reactivate", new { reason = "Paid", endsOn = Utc.AddDays(30) })));
        Assert.True((await TenantAsync(later.Tenant)).SuspendedManually);
        await Ok(await owner.PostAsJsonAsync($"/api/operator/clients/{later.Tenant}/reactivate", new { reason = "Paid", endsOn = Utc.AddDays(130) }));
    }

    [SkippableFact]
    public async Task Suspending_keeps_the_day_deletion_falls_due()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var url = $"/api/operator/clients/{org.Tenant}";
        await SetAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-110));
        Assert.Equal(SubscriptionState.DueForDeletion, await ApplyAsync(org.Tenant));
        var due = (await Ok(await owner.GetAsync(url))).GetProperty("deletionDueOn").GetString();
        Assert.Equal(Iso(Utc.AddDays(-110 + 14 + 90)), due);

        // Suspending by hand keeps the day its dates suspended it, so it is still due for deletion, on the same day.
        var answer = await Ok(await owner.PostAsJsonAsync($"{url}/suspend", new { reason = "Hold for the export" }));

        Assert.Equal("DueForDeletion", answer.GetProperty("state").GetString());
        var t = await TenantAsync(org.Tenant);
        Assert.True(t.SuspendedManually);
        Assert.Equal(SubscriptionState.DueForDeletion, t.State);
        Assert.Equal(Utc.AddDays(-110 + 14), t.SuspendedOn);
        Assert.Equal(due, (await Ok(await owner.GetAsync(url))).GetProperty("deletionDueOn").GetString());
    }

    [SkippableFact]
    public async Task A_client_is_created_even_when_its_state_cant_be_brought_up_to_date()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        const string name = "Apply Fails Co";
        Guid id;
        // The state change after the client is saved (Active to Ending soon) is refused by the database.
        await using (await FailureInjection.RefuseAsync(fx, "Tenants", $"[State] <> {(int)SubscriptionState.EndingSoon} OR [Name] <> N'{name}'"))
        {
            id = Id(await Ok(await owner.PostAsJsonAsync("/api/operator/clients", new
                { name, defaultLanguage = "en", kind = "Trial", endsOn = Utc.AddDays(10), adminName = "Admin", adminEmail = Addr("admin") })));
            var t = await TenantAsync(id);
            Assert.Equal(PlanKind.Trial, t.Kind);
            Assert.Equal(SubscriptionState.Active, t.State); // left for the hourly cycle
        }
        Assert.Equal(SubscriptionState.EndingSoon, await ApplyAsync(id));
    }

    [SkippableFact]
    public async Task Creating_clients_with_one_name_at_once_never_fails_with_an_error()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var name = $"Race {Guid.NewGuid():N}"[..17];
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => owner.PostAsJsonAsync("/api/operator/clients", new
            { name, defaultLanguage = "en", kind = "Paid", adminName = "Admin", adminEmail = Addr("racer") })));
        // Each one is created, or (when another took the same short name at the same moment) refused like a short name already in use.
        foreach (var a in answers)
            if (a.StatusCode != HttpStatusCode.OK) Assert.Contains("short name", await Bad(a));
        Assert.Contains(answers, a => a.StatusCode == HttpStatusCode.OK);
    }

    [SkippableFact]
    public async Task Support_sees_but_cant_change()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var support = await OperatorAsync(fx, OperatorRole.Support);
        var c = await SignedInAsync(fx, support);
        var org = await OrgAsync(fx, emailOn: false);
        var tech = await UserAsync(fx, org.Admin, "Technician");
        var url = $"/api/operator/clients/{org.Tenant}";

        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/operator/clients", new
            { name = "Support Co", defaultLanguage = "en", kind = "Paid", adminName = "Admin", adminEmail = Addr("admin") })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PutAsJsonAsync($"{url}/plan", Plan(office: 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync($"{url}/suspend", new { reason = "Because" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync($"{url}/reactivate", new { reason = "Because", noEnd = true })).StatusCode);
        var t = await TenantAsync(org.Tenant);
        Assert.Null(t.OfficeUserLimit);
        Assert.False(t.SuspendedManually);

        await Ok(await c.GetAsync("/api/operator/clients"));
        await Ok(await c.GetAsync(url));
        await Ok(await c.GetAsync("/api/operator/log"));

        // An administrator who has a password gets a reset link.
        var sent = await Ok(await c.PostAsync($"{url}/admins/{org.AdminId}/resend-invite", null));
        Assert.Equal("Reset", sent.GetProperty("purpose").GetString());
        Assert.Single(await RowsAsync(fx, org.AdminEmail));
        var reset = await DbAsync(fx, db => db.PasswordLinks.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.UserId == org.AdminId));
        Assert.Equal(PasswordLinkPurpose.Reset, reset.Purpose);
        Assert.Null(reset.UsedAt);

        // Signed out everywhere: sessions end, the stamp changes, and the link just sent stops working.
        var stamp = (await DbAsync(fx, db => db.Users.AsNoTracking().FirstAsync(u => u.Id == org.AdminId))).SecurityStamp;
        await Ok(await org.Admin.GetAsync("/api/auth/me"));
        await Ok(await c.PostAsync($"{url}/admins/{org.AdminId}/sign-out", null));
        Assert.Equal(HttpStatusCode.Unauthorized, (await org.Admin.GetAsync("/api/auth/me")).StatusCode);
        var user = await DbAsync(fx, db => db.Users.AsNoTracking().FirstAsync(u => u.Id == org.AdminId));
        Assert.NotEqual(stamp, user.SecurityStamp);
        Assert.NotNull(user.SignedOutBefore);
        Assert.NotNull((await DbAsync(fx, db => db.PasswordLinks.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.UserId == org.AdminId))).UsedAt);

        // Only the organization's administrators.
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync($"{url}/admins/{tech.Id}/resend-invite", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync($"{url}/admins/{tech.Id}/sign-out", null)).StatusCode);

        var log = await LogAsync(org.Tenant);
        Assert.Equal(["AdminLinkSent", "AdminSignedOut"], log.Select(e => e.Action).ToArray());
        Assert.All(log, e => Assert.Equal(support.Id, e.OperatorId));
        Assert.DoesNotContain(org.AdminEmail, string.Join(" ", log.Select(e => e.Changes)));

        // The operator log, newest first, for one client, as many as asked for (500 at most).
        var newest = Assert.Single((await Ok(await c.GetAsync($"/api/operator/log?clientId={org.Tenant}&take=1"))).EnumerateArray());
        Assert.Equal("AdminSignedOut", newest.GetProperty("action").GetString());
        Assert.Equal(org.Tenant, newest.GetProperty("clientId").GetGuid());
        Assert.Equal(2, (await Ok(await c.GetAsync($"/api/operator/log?clientId={org.Tenant}&take=5000"))).GetArrayLength());
    }

    // ---------------- Recovery (0.30.0, Task 13) ----------------

    private const string AdminPassword = "Passw0rd!x";

    /// <summary>Turns two-step on for the signed-in person (authenticator and recovery codes) and gives them a passkey.</summary>
    private async Task<string> SecureAsync(HttpClient signedIn, Guid userId)
    {
        var start = await Ok(await signedIn.PostAsync("/api/auth/me/two-step/authenticator/start", null));
        var secret = start.GetProperty("secret").GetString()!;
        await Ok(await signedIn.PostAsJsonAsync("/api/auth/me/two-step/authenticator/confirm",
            new { setupToken = start.GetProperty("setupToken").GetString(), code = Authenticator.Code(secret) }));
        using var scope = fx.Factory!.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<AppUser>>();
        var user = (await users.FindByIdAsync(userId.ToString()))!;
        var added = await users.AddOrUpdatePasskeyAsync(user, new Microsoft.AspNetCore.Identity.UserPasskeyInfo(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(16), System.Security.Cryptography.RandomNumberGenerator.GetBytes(77),
            DateTimeOffset.UtcNow, 0, ["internal"], true, false, false, [], []));
        Assert.True(added.Succeeded);
        return secret;
    }

    private Task<List<FourC.Cmms.Core.Auditing.AuditEntry>> EventsAsync(Guid tenant, string entityType, Guid entityId) =>
        DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == tenant && a.EntityType == entityType && a.EntityId == entityId).ToListAsync());

    [SkippableFact]
    public async Task Owner_resets_a_client_admins_two_step()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx);
        await SecureAsync(org.Admin, org.AdminId);
        var before = await DbAsync(fx, db => db.Users.AsNoTracking().FirstAsync(u => u.Id == org.AdminId));
        Assert.NotNull(before.TwoStepEnabledAt);
        await Ok(await org.Admin.GetAsync("/api/auth/me"));
        var notices = (await RowsAsync(fx, org.AdminEmail)).Count;

        await Ok(await owner.PostAsync($"/api/operator/clients/{org.Tenant}/admins/{org.AdminId}/reset-two-step", null));

        // Two-step and passkeys are gone, every session has ended and a half-way sign-in can't finish; the password stays and nothing is forced.
        var user = await DbAsync(fx, db => db.Users.AsNoTracking().FirstAsync(u => u.Id == org.AdminId));
        Assert.Null(user.TwoStepEnabledAt);
        Assert.Null(user.ProtectedTotpSecret);
        Assert.Empty(user.RecoveryCodeHashes);
        Assert.NotEqual(before.SecurityStamp, user.SecurityStamp);
        Assert.NotNull(user.SignedOutBefore);
        Assert.False(user.MustChangePassword);
        Assert.Equal(before.PasswordHash, user.PasswordHash);
        Assert.Equal(0, await DbAsync(fx, db => db.Set<Microsoft.AspNetCore.Identity.IdentityUserPasskey<Guid>>().CountAsync(p => p.UserId == org.AdminId)));
        Assert.Equal(0, await DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().CountAsync(s => s.UserId == org.AdminId && s.RevokedAt == null)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await org.Admin.GetAsync("/api/auth/me")).StatusCode);

        // The password alone signs in again, straight to the app (the organization doesn't require two-step).
        var again = fx.Client();
        await Ok(await again.PostAsJsonAsync("/api/auth/login", new { email = org.AdminEmail, password = AdminPassword, rememberMe = false }));
        await Ok(await again.GetAsync("/api/auth/me"));

        // The client's activity says what happened, as CWorks, and the person is e-mailed (the notice names CWorks support).
        var activity = await EventsAsync(org.Tenant, "AppUser", org.AdminId);
        Assert.Single(activity, e => e.Action == "SignedOutEverywhere"); // as the organization's own force-out writes it
        var entry = Assert.Single(activity, e => e.Action == "TwoStepReset");
        Assert.Equal("CWorks", entry.UserName);
        Assert.Null(entry.UserId);
        var mail = await RowsAsync(fx, org.AdminEmail);
        Assert.True(mail.Count > notices);
        Assert.Contains("CWorks support", string.Join(" ", mail.Select(m => m.TextBody)));

        var log = Assert.Single(await LogAsync(org.Tenant), e => e.Action == "ResetClientAdminTwoStep");
        Assert.Equal("Owner Person", log.OperatorName);
        Assert.DoesNotContain(org.AdminEmail, log.Changes ?? "");
    }

    [SkippableFact]
    public async Task A_reset_admin_lands_on_two_step_setup_when_the_organization_requires_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        await SecureAsync(org.Admin, org.AdminId);
        await Ok(await org.Admin.PutAsJsonAsync("/api/settings/security/two-step", new { requireFor = new[] { "administrators" } }));
        var login = new { email = org.AdminEmail, password = AdminPassword, rememberMe = false };

        // Set up already: sign-in asks for a code, not for setup.
        var before = await fx.Client().PostAsJsonAsync("/api/auth/login", login);
        var beforeBody = await before.Content.ReadAsStringAsync();
        Assert.DoesNotContain("two-step-setup", beforeBody);
        Assert.Contains("two-step", beforeBody);

        await Ok(await owner.PostAsync($"/api/operator/clients/{org.Tenant}/admins/{org.AdminId}/reset-two-step", null));

        var next = await fx.Client().PostAsJsonAsync("/api/auth/login", login);
        Assert.Equal(HttpStatusCode.Forbidden, next.StatusCode);
        Assert.Contains("two-step-setup", await next.Content.ReadAsStringAsync());
    }

    [SkippableFact]
    public async Task A_person_who_manages_users_but_not_settings_is_an_administrator_too()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var roleId = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name = "People only", description = "", permissions = new[] { "users.manage" } })));
        var viewerRole = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name = "Assets only", description = "", permissions = new[] { "assets.view" } })));
        var people = await Ok(await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "People Manager", email = Addr("people"), isActive = true, roleIds = new[] { roleId }, password = Password }));
        var plain = await Ok(await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "Plain Viewer", email = Addr("plain"), isActive = true, roleIds = new[] { viewerRole }, password = Password }));
        var peopleId = Id(people);
        var url = $"/api/operator/clients/{org.Tenant}";

        var page = await Ok(await owner.GetAsync(url));
        var listed = page.GetProperty("admins").EnumerateArray().Select(a => a.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(peopleId, listed);
        Assert.DoesNotContain(Id(plain), listed);

        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == peopleId).ExecuteUpdateAsync(s => s.SetProperty(u => u.TwoStepEnabledAt, DateTimeOffset.UtcNow)));
        await Ok(await owner.PostAsync($"{url}/admins/{peopleId}/reset-two-step", null));
        Assert.Null((await DbAsync(fx, db => db.Users.IgnoreQueryFilters().AsNoTracking().FirstAsync(u => u.Id == peopleId))).TwoStepEnabledAt);

        // Neither permission: still not found.
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsync($"{url}/admins/{Id(plain)}/reset-two-step", null)).StatusCode);
    }

    [SkippableFact]
    public async Task Support_cannot_reset_or_clear()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var support = await OperatorClientAsync(OperatorRole.Support);
        var org = await OrgAsync(fx, emailOn: false);
        await SecureAsync(org.Admin, org.AdminId);
        await SetAsync(org.Tenant, t => { var s = t.Settings; s.Security.AllowedNetworks = ["203.0.113.0/24"]; t.Settings = s; });

        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync($"/api/operator/clients/{org.Tenant}/admins/{org.AdminId}/reset-two-step", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync($"/api/operator/clients/{org.Tenant}/clear-networks", null)).StatusCode);

        Assert.NotNull((await DbAsync(fx, db => db.Users.AsNoTracking().FirstAsync(u => u.Id == org.AdminId))).TwoStepEnabledAt);
        Assert.Single((await TenantAsync(org.Tenant)).Settings.Security.AllowedNetworks);
        Assert.Empty(await LogAsync(org.Tenant));
    }

    [SkippableFact]
    public async Task Reset_refused_for_non_admin_person()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var tech = await UserAsync(fx, org.Admin, "Technician");
        var elsewhere = await OrgAsync(fx, emailOn: false);

        var r = await owner.PostAsync($"/api/operator/clients/{org.Tenant}/admins/{tech.Id}/reset-two-step", null);
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        // Another client's administrator, or no such client, is not found either.
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsync($"/api/operator/clients/{org.Tenant}/admins/{elsewhere.AdminId}/reset-two-step", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsync($"/api/operator/clients/{Guid.NewGuid()}/admins/{org.AdminId}/reset-two-step", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsync($"/api/operator/clients/{Guid.NewGuid()}/clear-networks", null)).StatusCode);
        Assert.Empty(await LogAsync(org.Tenant));
    }

    [SkippableFact]
    public async Task Owner_clears_networks()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        // A list the administrator can't get through (no viewer address at all counts as outside) and keys covered.
        await SetAsync(org.Tenant, t => { var s = t.Settings; s.Security.AllowedNetworks = ["203.0.113.0/24"]; s.Security.NetworksCoverApiKeys = true; t.Settings = s; });
        OrgNetworks.Invalidate(fx.Factory!.Services.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>(), org.Tenant);
        var refused = await org.Admin.GetAsync("/api/assets");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.True(refused.Headers.Contains("X-Network-Refused"));

        await Ok(await owner.PostAsync($"/api/operator/clients/{org.Tenant}/clear-networks", null));

        // At once, with no wait for the cached rule to run out.
        await Ok(await org.Admin.GetAsync("/api/assets"));
        var security = (await TenantAsync(org.Tenant)).Settings.Security;
        Assert.Empty(security.AllowedNetworks);
        Assert.False(security.NetworksCoverApiKeys);

        var activity = Assert.Single(await EventsAsync(org.Tenant, "Tenant", org.Tenant), e => e.Action == "SettingsChanged" && (e.Changes ?? "").Contains("security.allowedNetworks"));
        Assert.Equal("CWorks", activity.UserName);
        Assert.Contains("203.0.113.0/24", activity.Changes); // from the list as it was, as the organization's own save writes it
        var log = Assert.Single(await LogAsync(org.Tenant), e => e.Action == "ClearClientNetworks");
        Assert.Equal("Owner Person", log.OperatorName);

        // Clearing an empty list changes nothing and logs nothing more.
        await Ok(await owner.PostAsync($"/api/operator/clients/{org.Tenant}/clear-networks", null));
        Assert.Single(await LogAsync(org.Tenant));
    }

    [SkippableFact]
    public async Task A_password_alone_cant_reach_the_clients()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var op = await OperatorAsync(fx);
        var c = fx.Client();
        var password = await PasswordAsync(c, op.Email, OpPassword);
        await Ok(password);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/operator/clients")).StatusCode);
        var ticket = CookieValue(password, "cmx.op.pending");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Raw(fx, $"cmx.op.pending={ticket}").GetAsync("/api/operator/clients")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Raw(fx, $"cmx.op={ticket}").GetAsync("/api/operator/clients")).StatusCode);
        // Nor does a client's own sign-in.
        var org = await OrgAsync(fx, emailOn: false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await org.Admin.GetAsync("/api/operator/clients")).StatusCode);
    }

    [SkippableFact]
    public async Task Usage_is_recorded_daily()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Fix", siteId = org.Site, type = "Corrective", priority = "Low" }));
        await Ok(await fx.Client().PostAsJsonAsync("/api/auth/login", new { email = org.AdminEmail, password = "Passw0rd!x", rememberMe = false })); // a sign-in
        var now = DateTimeOffset.UtcNow;
        var monthStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        await DbAsync(fx, async db =>
        {
            db.Attachments.Add(new Attachment { TenantId = org.Tenant, EntityType = "Asset", EntityId = Guid.NewGuid(), FileName = "a.pdf", ContentType = "application/pdf", Size = 1500, StorageKey = $"{org.Tenant}/a" });
            db.AiCalls.Add(new AiCall { TenantId = org.Tenant, CreatedAt = monthStart, Result = AiResult.Answered, Feature = AiFeature.Report, UserName = "Seed", Model = "m", EstimatedCost = 0.25m });
            db.AiCalls.Add(new AiCall { TenantId = org.Tenant, CreatedAt = monthStart.AddMinutes(1), Result = AiResult.Failed, Feature = AiFeature.Report, UserName = "Seed", Model = "m", EstimatedCost = 0.01m });
            db.AiCalls.Add(new AiCall { TenantId = org.Tenant, CreatedAt = monthStart.AddDays(-1), Result = AiResult.Answered, Feature = AiFeature.Report, UserName = "Seed", Model = "m", EstimatedCost = 5m });
            return await db.SaveChangesAsync();
        });

        await DbAsync(fx, async db =>
        {
            db.Attachments.Add(new Attachment { TenantId = org.Tenant, EntityType = "Asset", EntityId = Guid.NewGuid(), FileName = "b.pdf", ContentType = "application/pdf", Size = 500, StorageKey = $"{org.Tenant}/b" });
            return await db.SaveChangesAsync();
        });
        await fx.Factory!.Services.GetRequiredService<PlatformJobs>().RunDailyAsync(now, CancellationToken.None); // the daily job does it too

        var day = Assert.Single(await DbAsync(fx, db => db.UsageDays.IgnoreQueryFilters().AsNoTracking().Where(u => u.TenantId == org.Tenant).ToListAsync()));
        Assert.Equal(Utc, day.Day);
        Assert.Equal(1, day.OfficeUsers);
        Assert.Equal(0, day.Technicians);
        Assert.Equal(1, day.ActivePeople30);
        Assert.Equal(2000, day.StorageBytes); // brought up to date by the second run
        Assert.Equal(1, day.WorkOrders30);
        Assert.Equal(1, day.AiActionsMonth); // answered or refused this UTC month
        Assert.Equal(0.26m, day.AiCostMonth);
        Assert.Equal(2, day.Devices); // the administrator's first browser and the sign-in

        var row = (await Ok(await owner.GetAsync("/api/operator/clients"))).EnumerateArray().Single(r => Id(r) == org.Tenant);
        Assert.Equal(Iso(Utc), row.GetProperty("usageDay").GetString());
        Assert.Equal(2000, row.GetProperty("storageBytes").GetInt64());
        Assert.Equal(1, row.GetProperty("workOrders30").GetInt32());
        Assert.Equal(1, row.GetProperty("aiActionsMonth").GetInt32());
        Assert.Equal(0.26m, row.GetProperty("aiCostMonth").GetDecimal());
        Assert.Equal(1, row.GetProperty("activePeople30").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, row.GetProperty("lastSignInAt").ValueKind);

        // One organization whose row can't be saved doesn't stop the others: the first the job takes is made to fail, and every other
        // confirmed organization still gets today's row.
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        await DbAsync(fx, db => db.UsageDays.IgnoreQueryFilters().Where(u => u.Day == today).ExecuteDeleteAsync());
        var ids = await DbAsync(fx, db => db.Tenants.AsNoTracking().Where(t => t.SignUpPendingSince == null).OrderBy(t => t.Id).Select(t => t.Id).ToListAsync());
        Assert.True(ids.Count >= 2);
        var broken = ids[0];
        await using (await FailureInjection.RefuseAsync(fx, "UsageDays", $"[TenantId] <> '{broken}'"))
        using (var scope = fx.Factory!.Services.CreateScope())
            await ClientUsage.RecordDayAsync(scope.ServiceProvider, now, CancellationToken.None);
        var recorded = await DbAsync(fx, db => db.UsageDays.IgnoreQueryFilters().AsNoTracking().Where(u => u.Day == today).Select(u => u.TenantId).ToListAsync());
        Assert.Equal(ids.Skip(1).Order(), recorded.Order());
    }
}
