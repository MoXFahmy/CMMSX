using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// Session limits (0.30.0, design §6.7): an organization's idle limit and maximum length end browser sessions (the technician view included),
/// never the Android app's; a person can sign out everywhere, and an administrator can force someone out (optionally resetting their two-step
/// and making them choose a new password). The session's state is cached for a minute, so each test signs in on a fresh client and changes the
/// stored session before that client's first request.
/// </summary>
public class SessionLimitTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string AndroidUa = "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Mobile Safari/537.36 4CCMMS-Android/0.30.0";
    private const string Ended = "X-Session-Ended";

    private static Task<HttpResponseMessage> LimitsAsync(HttpClient admin, int? idle, int? max) =>
        admin.PutAsJsonAsync("/api/settings/security/sessions", new { idleMinutes = idle, maxSessionHours = max });

    private async Task<HttpClient> SignInAsync(string email, string? ua = null, bool remember = false, bool technician = false)
    {
        var c = fx.Client();
        if (ua is not null) c.DefaultRequestHeaders.UserAgent.ParseAdd(ua);
        await Ok(await c.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = remember, technician }));
        return c;
    }

    /// <summary>The person's newest session.</summary>
    private Task<UserSession> SessionAsync(Guid userId) =>
        DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().AsNoTracking().Where(s => s.UserId == userId).OrderByDescending(s => s.CreatedAt).FirstAsync());

    /// <summary>Makes the session older: last used, started and (when it has one) due to end that much earlier.</summary>
    private Task MoveBackAsync(Guid sessionId, TimeSpan by) =>
        DbAsync(fx, async db =>
        {
            var s = await db.UserSessions.IgnoreQueryFilters().SingleAsync(x => x.Id == sessionId);
            s.LastSeenAt -= by; s.CreatedAt -= by;
            if (s.NotAfter is { } n) s.NotAfter = n - by;
            return await db.SaveChangesAsync();
        });

    private async Task<(Loop.Org Org, Guid Id, string Email)> PersonAsync(string role = "Technician")
    {
        var org = await OrgAsync(fx, emailOn: false);
        var email = Addr("person");
        var roleId = (await Ok(await org.Admin.GetAsync("/api/roles"))).EnumerateArray().First(r => r.GetProperty("name").GetString() == role).GetProperty("id").GetGuid();
        var user = await Ok(await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "Person", email, isActive = true, roleIds = new[] { roleId }, password = Password }));
        return (org, Id(user), email);
    }

    [SkippableFact]
    public async Task Defaults_are_todays()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        var settings = await Ok(await org.Admin.GetAsync("/api/settings/security/sessions"));
        Assert.Equal(JsonValueKind.Null, settings.GetProperty("idleMinutes").ValueKind);
        Assert.Equal(JsonValueKind.Null, settings.GetProperty("maxSessionHours").ValueKind);
        var c = await SignInAsync(email);
        var s = await SessionAsync(id);
        Assert.Null(s.NotAfter);
        Assert.False(s.AppSession);
        Assert.InRange(s.ExpiresAt!.Value - s.CreatedAt, TimeSpan.FromHours(12), TimeSpan.FromHours(12.5)); // twelve hours and the touch interval
        await MoveBackAsync(s.Id, TimeSpan.FromHours(10)); // used long ago, but within today's twelve hours
        await Ok(await c.GetAsync("/api/auth/me"));
    }

    [SkippableFact]
    public async Task Idle_limit_ends_browser_session()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        await Ok(await LimitsAsync(org.Admin, 15, null));
        var c = await SignInAsync(email);
        var s = await SessionAsync(id);
        Assert.InRange(s.ExpiresAt!.Value - s.CreatedAt, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(17)); // 15 minutes and a tenth of that for the touch
        await MoveBackAsync(s.Id, TimeSpan.FromMinutes(20));
        var refused = await c.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal("idle", refused.Headers.GetValues(Ended).Single());
        Assert.Equal("15", refused.Headers.GetValues("X-Session-Limit").Single()); // the limit reached, in minutes, for the sign-in page's message
        Assert.False(refused.Headers.Contains("X-Session-Revoked"));
    }

    [SkippableFact]
    public async Task Use_within_the_limit_carries_on_and_is_written_often_enough()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        await Ok(await LimitsAsync(org.Admin, 15, null));
        var c = await SignInAsync(email);
        var s = await SessionAsync(id);
        await MoveBackAsync(s.Id, TimeSpan.FromMinutes(5)); // unused for 5 of 15 minutes: carries on, and since 5 > 1.5 the use is written again
        await Ok(await c.GetAsync("/api/auth/me"));
        var after = await SessionAsync(id);
        Assert.True(after.LastSeenAt >= s.LastSeenAt, "a short idle limit writes the last use every tenth of it, not every ten minutes");
        Assert.Equal(TimeSpan.FromSeconds(90), Sessions.TouchFor(TimeSpan.FromMinutes(15)));
        Assert.Equal(TimeSpan.FromMinutes(10), Sessions.TouchFor(TimeSpan.FromHours(12)));
        Assert.Equal(TimeSpan.FromMinutes(10), Sessions.TouchFor(null));
    }

    [SkippableFact]
    public async Task Max_length_ends_browser_session()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        await Ok(await LimitsAsync(org.Admin, null, 8));
        var c = await SignInAsync(email);
        var s = await SessionAsync(id);
        Assert.InRange(s.NotAfter!.Value - s.CreatedAt, TimeSpan.FromHours(8) - TimeSpan.FromSeconds(5), TimeSpan.FromHours(8) + TimeSpan.FromSeconds(5));
        Assert.True(s.ExpiresAt <= s.NotAfter);
        await MoveBackAsync(s.Id, TimeSpan.FromHours(9)); // past its maximum...
        await DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().Where(x => x.Id == s.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.LastSeenAt, DateTimeOffset.UtcNow)));
        var refused = await c.GetAsync("/api/auth/me"); // ...however recently it was used
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal("max", refused.Headers.GetValues(Ended).Single());
        Assert.Equal("480", refused.Headers.GetValues("X-Session-Limit").Single());
    }

    [SkippableFact]
    public async Task Max_length_reaches_sessions_started_before_it_was_set()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        var c = await SignInAsync(email); // started with no maximum
        var s = await SessionAsync(id);
        Assert.Null(s.NotAfter);
        await Ok(await LimitsAsync(org.Admin, null, 8));
        await MoveBackAsync(s.Id, TimeSpan.FromHours(9));
        await DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().Where(x => x.Id == s.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.LastSeenAt, DateTimeOffset.UtcNow)));
        var refused = await c.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal("max", refused.Headers.GetValues(Ended).Single());
        // A younger session of the same person is fine, and removing the maximum lifts it for everyone still signed in.
        await Ok(await (await SignInAsync(email)).GetAsync("/api/auth/me"));
    }

    [SkippableFact]
    public async Task A_session_ended_by_a_limit_is_revoked_and_stays_so()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        await Ok(await LimitsAsync(org.Admin, 15, null));
        var c = await SignInAsync(email);
        var s = await SessionAsync(id);
        await MoveBackAsync(s.Id, TimeSpan.FromMinutes(20));
        Assert.Equal("idle", (await c.GetAsync("/api/auth/me")).Headers.GetValues(Ended).Single());
        Assert.NotNull((await SessionAsync(id)).RevokedAt);
        await Ok(await LimitsAsync(org.Admin, 720, null)); // raising the limit can't bring it back
        var still = await c.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, still.StatusCode);
        Assert.Equal("1", still.Headers.GetValues("X-Session-Revoked").Single());
    }

    [SkippableFact]
    public async Task Technician_view_in_browser_is_limited()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        await Ok(await LimitsAsync(org.Admin, 30, 24));
        var c = await SignInAsync(email, remember: true, technician: true); // "keep me signed in" would be 30 days
        var s = await SessionAsync(id);
        Assert.False(s.AppSession);
        Assert.InRange(s.ExpiresAt!.Value - s.CreatedAt, TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(34));
        Assert.NotNull(s.NotAfter);
        await MoveBackAsync(s.Id, TimeSpan.FromMinutes(45));
        var refused = await c.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal("idle", refused.Headers.GetValues(Ended).Single());
    }

    [SkippableFact]
    public async Task Android_app_keeps_30_days()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        await Ok(await LimitsAsync(org.Admin, 15, 8));
        var c = await SignInAsync(email, AndroidUa, remember: true);
        var s = await SessionAsync(id);
        Assert.True(s.AppSession);
        Assert.Null(s.NotAfter);
        Assert.InRange(s.ExpiresAt!.Value - s.CreatedAt, TimeSpan.FromDays(30), TimeSpan.FromDays(30.1));
        await MoveBackAsync(s.Id, TimeSpan.FromDays(2));
        await Ok(await c.GetAsync("/api/auth/me")); // unused for two days, far past the browser limits: the app is exempt
        // It stays an app session whatever a later request says about itself.
        c.DefaultRequestHeaders.UserAgent.Clear();
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 Chrome/130.0");
        await Ok(await c.GetAsync("/api/auth/me"));
        Assert.True((await SessionAsync(id)).AppSession);
    }

    [SkippableFact]
    public async Task Only_listed_values_accepted()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        foreach (var bad in new[] { 10, 45, 1440 }) Assert.Equal(HttpStatusCode.BadRequest, (await LimitsAsync(org.Admin, bad, null)).StatusCode);
        foreach (var bad in new[] { 6, 48, 1000 }) Assert.Equal(HttpStatusCode.BadRequest, (await LimitsAsync(org.Admin, null, bad)).StatusCode);
        foreach (var good in new[] { 15, 30, 60, 120, 240, 480, 720 }) Assert.Equal(good, (await Ok(await LimitsAsync(org.Admin, good, null))).GetProperty("idleMinutes").GetInt32());
        foreach (var good in new[] { 8, 12, 24, 72, 168, 720 }) Assert.Equal(good, (await Ok(await LimitsAsync(org.Admin, null, good))).GetProperty("maxSessionHours").GetInt32());
        var cleared = await Ok(await LimitsAsync(org.Admin, null, null));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("idleMinutes").ValueKind);
        // Each change is in the activity log, setting by setting.
        var log = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().Where(a => a.TenantId == org.Tenant && a.Action == "SettingsChanged").Select(a => a.Changes).ToListAsync());
        Assert.Contains(log, c => c!.Contains("security.idleMinutes"));
        Assert.Contains(log, c => c!.Contains("security.maxSessionHours"));
        // Someone who can't manage settings is refused.
        var tech = await UserAsync(fx, org.Admin, "Technician");
        Assert.Equal(HttpStatusCode.Forbidden, (await LimitsAsync(tech.Client, 15, null)).StatusCode);
    }

    [SkippableFact]
    public async Task Sign_out_everywhere_ends_this_one_too()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (_, _, email) = await PersonAsync();
        var a = await SignInAsync(email);
        var b = await SignInAsync(email, AndroidUa);
        await Ok(await a.GetAsync("/api/auth/me"));
        await Ok(await a.PostAsync("/api/auth/me/devices/sign-out-everywhere", null));
        foreach (var c in new[] { a, b })
        {
            var refused = await c.GetAsync("/api/auth/me");
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            Assert.Equal("1", refused.Headers.GetValues("X-Session-Revoked").Single());
        }
        await Ok(await (await SignInAsync(email)).GetAsync("/api/auth/me")); // signing in again works
    }

    [SkippableFact]
    public async Task Admin_force_out_with_reset_and_new_password()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        var person = await SignInAsync(email);
        var start = await Ok(await person.PostAsync("/api/auth/me/two-step/authenticator/start", null));
        var secret = start.GetProperty("secret").GetString()!;
        await Ok(await person.PostAsJsonAsync("/api/auth/me/two-step/authenticator/confirm", new { setupToken = start.GetProperty("setupToken").GetString(), code = Authenticator.Code(secret) }));
        Assert.NotNull((await DbAsync(fx, db => db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == id))).TwoStepEnabledAt);
        await Ok(await person.GetAsync("/api/auth/me"));

        await Ok(await org.Admin.PostAsJsonAsync($"/api/users/{id}/sign-out-everywhere", new { resetTwoStep = true, mustChangePassword = true }));

        Assert.Equal(HttpStatusCode.Unauthorized, (await person.GetAsync("/api/auth/me")).StatusCode);
        var user = await DbAsync(fx, db => db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == id));
        Assert.Null(user.TwoStepEnabledAt);
        Assert.Null(user.ProtectedTotpSecret);
        Assert.Empty(user.RecoveryCodeHashes);
        using (var scope = fx.Factory!.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            Assert.False(await SignInGate.HasTwoStepAsync(users, (await users.FindByIdAsync(id.ToString()))!));
        }
        Assert.True(user.MustChangePassword);
        Assert.True(await DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().Where(s => s.UserId == id).AllAsync(s => s.RevokedAt != null)));
        // The next password sign-in is asked for a new password (two-step is gone, so nothing to prove first).
        var next = await fx.Client().PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false });
        Assert.Equal(HttpStatusCode.Forbidden, next.StatusCode);
        Assert.Equal("password-reset-by-admin", (await next.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        var events = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().Where(a => a.EntityType == "AppUser" && a.EntityId == id).Select(a => a.Action).ToListAsync());
        Assert.Contains("SignedOutEverywhere", events);
        Assert.Contains("TwoStepReset", events);
        Assert.Single(await RowsAsync(fx, email), r => r.EventKey == TwoStepUser.EventKey(TwoStepNotice.ResetByAdmin));
    }

    [SkippableFact]
    public async Task Force_out_without_the_extras_only_ends_sessions()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        var person = await SignInAsync(email);
        await Ok(await org.Admin.PostAsJsonAsync($"/api/users/{id}/sign-out-everywhere", new { resetTwoStep = false, mustChangePassword = false }));
        Assert.Equal(HttpStatusCode.Unauthorized, (await person.GetAsync("/api/auth/me")).StatusCode);
        Assert.False(await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == id).Select(u => u.MustChangePassword).SingleAsync()));
        var again = await SignInAsync(email); // an ordinary sign-in works at once
        await Ok(await again.GetAsync("/api/auth/me"));
        Assert.DoesNotContain(await RowsAsync(fx, email), r => r.EventKey == TwoStepUser.EventKey(TwoStepNotice.ResetByAdmin));
    }

    [SkippableFact]
    public async Task Admin_cannot_reset_own_two_step()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var r = await org.Admin.PostAsJsonAsync($"/api/users/{org.AdminId}/sign-out-everywhere", new { resetTwoStep = true, mustChangePassword = false });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Ask another administrator to reset your two-step sign-in.", await r.Content.ReadAsStringAsync());
        await Ok(await org.Admin.GetAsync("/api/auth/me")); // nothing was done
    }

    [SkippableFact]
    public async Task Limited_admin_cannot_force_out_people_outside_access()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var limited = await UserAsync(fx, org.Admin, "Administrator", [org.Site]);
        var everyone = await UserAsync(fx, org.Admin, "Administrator");
        var r = await limited.Client.PostAsJsonAsync($"/api/users/{everyone.Id}/sign-out-everywhere", new { resetTwoStep = false, mustChangePassword = false });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("You can only change people whose access is inside yours.", await r.Content.ReadAsStringAsync());
        await Ok(await everyone.Client.GetAsync("/api/auth/me")); // not signed out
        var tech = await UserAsync(fx, org.Admin, "Technician");
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.PostAsJsonAsync($"/api/users/{everyone.Id}/sign-out-everywhere", new { resetTwoStep = false, mustChangePassword = false })).StatusCode);
    }

    /// <summary>A person with two-step on, and a client holding a pending ticket (the password step passed, the code not yet sent).</summary>
    private async Task<(Loop.Org Org, Guid Id, HttpClient Own, HttpClient Pending, string Secret)> PendingAsync()
    {
        var (org, id, email) = await PersonAsync();
        var own = await SignInAsync(email);
        var start = await Ok(await own.PostAsync("/api/auth/me/two-step/authenticator/start", null));
        var secret = start.GetProperty("secret").GetString()!;
        await Ok(await own.PostAsJsonAsync("/api/auth/me/two-step/authenticator/confirm", new { setupToken = start.GetProperty("setupToken").GetString(), code = Authenticator.Code(secret) }));
        var pending = fx.Client();
        var asked = await pending.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false });
        Assert.Equal(HttpStatusCode.Forbidden, asked.StatusCode);
        Assert.Equal("two-step", (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        return (org, id, own, pending, secret);
    }

    private async Task AssertTicketRefusedAsync(Guid id, HttpClient pending, string secret)
    {
        // The code of the step after the one the confirmation used (the same step can't be used twice).
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.LastTotpStep, (long?)null)));
        var r = await pending.PostAsJsonAsync("/api/auth/two-step", new { code = Authenticator.Code(secret) });
        Assert.NotEqual(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await pending.GetAsync("/api/auth/me")).StatusCode);
    }

    [SkippableFact]
    public async Task Own_sign_out_everywhere_ends_a_sign_in_half_way_through()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (_, id, own, pending, secret) = await PendingAsync();
        await Ok(await own.PostAsync("/api/auth/me/devices/sign-out-everywhere", null));
        await AssertTicketRefusedAsync(id, pending, secret);
    }

    [SkippableFact]
    public async Task Own_sign_out_everywhere_ends_emailed_password_links()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        var c = await SignInAsync(email);
        var link = await DbAsync(fx, async db =>
        {
            var l = new PasswordLink { TenantId = org.Tenant, UserId = id, Purpose = PasswordLinkPurpose.Reset, TokenHash = Guid.NewGuid().ToString("N"),
                CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
            db.PasswordLinks.Add(l);
            await db.SaveChangesAsync();
            return l.Id;
        });

        await Ok(await c.PostAsync("/api/auth/me/devices/sign-out-everywhere", null));

        Assert.NotNull(await DbAsync(fx, db => db.PasswordLinks.IgnoreQueryFilters().Where(l => l.Id == link).Select(l => l.UsedAt).SingleAsync())); // as the administrator's force-out does
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        // The activity entry names no one: who did it is the entry's person (E4).
        var entry = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.EntityId == id && a.Action == "SignedOutEverywhere"));
        Assert.DoesNotContain("self", entry.Changes ?? "");
    }

    [SkippableFact]
    public async Task Without_an_idle_limit_background_requests_still_keep_the_session()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync(); // no idle limit: today's twelve hours (R75)
        var c = await SignInAsync(email);
        var s = await SessionAsync(id);
        // Last used 11 hours ago, so due to end within the hour; since then only a timer has asked.
        await DbAsync(fx, async db =>
        {
            var row = await db.UserSessions.IgnoreQueryFilters().SingleAsync(x => x.Id == s.Id);
            row.LastSeenAt -= TimeSpan.FromHours(11); row.CreatedAt -= TimeSpan.FromHours(11); row.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(50);
            return await db.SaveChangesAsync();
        });
        var bg = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me"); bg.Headers.Add("X-Background", "1");

        await Ok(await c.SendAsync(bg));

        var after = await SessionAsync(id);
        Assert.True(after.LastSeenAt > DateTimeOffset.UtcNow.AddMinutes(-5)); // touched, as before 0.30.0
        Assert.True(after.ExpiresAt > DateTimeOffset.UtcNow.AddHours(11)); // twelve hours from now, as the cookie slides
        // Still on the person's devices, as an administrator sees them (and so for one session per person and Sign them out).
        var devices = await Ok(await org.Admin.GetAsync($"/api/users/{id}/devices"));
        Assert.Contains(devices.EnumerateArray(), d => d.GetProperty("id").GetGuid() == s.Id);
    }

    [SkippableFact]
    public async Task Admin_force_out_ends_a_sign_in_half_way_through()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, _, pending, secret) = await PendingAsync();
        await Ok(await org.Admin.PostAsJsonAsync($"/api/users/{id}/sign-out-everywhere", new { resetTwoStep = false, mustChangePassword = false }));
        await AssertTicketRefusedAsync(id, pending, secret);
    }

    [SkippableFact]
    public async Task Migration_marks_existing_phone_sessions_as_app_sessions()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (phone, browser) = await DbAsync(fx, async db =>
        {
            UserSession Row(string device) => new() { TenantId = org.Tenant, UserId = org.AdminId, DeviceName = device, CreatedAt = DateTimeOffset.UtcNow, LastSeenAt = DateTimeOffset.UtcNow, AppSession = false };
            var a = Row("Android app 1.2.3"); var b = Row("Chrome on Windows");
            db.UserSessions.AddRange(a, b);
            await db.SaveChangesAsync();
            return (a.Id, b.Id);
        });
        await DbAsync(fx, db => db.Database.ExecuteSqlRawAsync(FourC.Cmms.Core.Data.Migrations.ClientSecurity030.MarkAppSessionsSql));
        var rows = await DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().AsNoTracking().Where(s => s.Id == phone || s.Id == browser).ToDictionaryAsync(s => s.Id));
        Assert.True(rows[phone].AppSession);
        Assert.False(rows[browser].AppSession);
        Assert.StartsWith("Android app", Sessions.DeviceName(AndroidUa)); // what the SQL matches on is what the server names a phone
    }

    [SkippableFact]
    public async Task App_session_survives_a_short_idle_limit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        await Ok(await LimitsAsync(org.Admin, 15, null));
        var c = await SignInAsync(email, AndroidUa, remember: true);
        await MoveBackAsync((await SessionAsync(id)).Id, TimeSpan.FromHours(3));
        await Ok(await c.GetAsync("/api/auth/me"));
        Assert.Null((await SessionAsync(id)).RevokedAt);
    }

    [SkippableFact]
    public async Task A_page_load_leaves_the_limit_for_the_app_to_report()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        await Ok(await LimitsAsync(org.Admin, 15, null));
        var c = await SignInAsync(email);
        var s = await SessionAsync(id);
        await MoveBackAsync(s.Id, TimeSpan.FromMinutes(30)); // 30 minutes without use, over the 15

        // R77: the browser's document request (a path outside /api, here a page of the app) carries the cookie: refused, but not ended there.
        var page = await c.GetAsync("/work-orders");
        Assert.False(page.Headers.Contains(Ended));
        Assert.Null((await SessionAsync(id)).RevokedAt);

        // The app's first API call meets the limit, ends the session and says why.
        var first = await c.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
        Assert.Equal("idle", first.Headers.GetValues(Ended).Single());
        Assert.Equal("15", first.Headers.GetValues(Sessions.LimitHeader).Single());
        Assert.NotNull((await SessionAsync(id)).RevokedAt);

        // After that, it is a signed-out device (R46: revoked for good).
        var next = await c.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
        Assert.True(next.Headers.Contains(Sessions.RevokedHeader));
    }

    [SkippableFact]
    public async Task An_anonymous_call_leaves_the_limit_for_a_signed_in_call_to_report()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        await Ok(await LimitsAsync(org.Admin, 15, null));
        var c = await SignInAsync(email);
        await MoveBackAsync((await SessionAsync(id)).Id, TimeSpan.FromMinutes(30));

        // R78: the app's start-up burst sends anonymous calls with the cookie too (the trust link, the sign-in options): answered, not ended there.
        foreach (var path in new[] { "/api/trust/info", "/api/auth/options", "/api/health" })
        {
            var anonymous = await c.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, anonymous.StatusCode);
            Assert.False(anonymous.Headers.Contains(Ended));
        }
        Assert.Null((await SessionAsync(id)).RevokedAt);

        // The first call that needs the sign-in ends it and says why.
        var first = await c.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
        Assert.Equal("idle", first.Headers.GetValues(Ended).Single());
        Assert.Equal("15", first.Headers.GetValues(Sessions.LimitHeader).Single());
        Assert.NotNull((await SessionAsync(id)).RevokedAt);
    }

    [SkippableFact]
    public async Task Background_requests_are_not_use()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        await Ok(await LimitsAsync(org.Admin, 15, null));
        var c = await SignInAsync(email);
        var s = await SessionAsync(id);
        await MoveBackAsync(s.Id, TimeSpan.FromMinutes(5)); // 5 of 15 minutes: carries on
        var stored = (await SessionAsync(id)).LastSeenAt;
        var bg = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me"); bg.Headers.Add("X-Background", "1");
        await Ok(await c.SendAsync(bg));
        Assert.Equal(stored, (await SessionAsync(id)).LastSeenAt); // a timer's request didn't renew it
        await Ok(await c.GetAsync("/api/auth/me")); // the person's own does
        Assert.True((await SessionAsync(id)).LastSeenAt > stored);
    }

    [SkippableFact]
    public async Task A_tab_that_only_polls_goes_idle()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        await Ok(await LimitsAsync(org.Admin, 15, null));
        var c = await SignInAsync(email);
        var s = await SessionAsync(id);
        await MoveBackAsync(s.Id, TimeSpan.FromMinutes(20)); // signed in 20 minutes ago; since then only a timer has asked
        var bg = () => { var r = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me"); r.Headers.Add("X-Background", "1"); return r; };
        var refused = await c.SendAsync(bg());
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal("idle", refused.Headers.GetValues(Ended).Single());
    }
}
