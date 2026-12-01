using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>Sign-up as it ships since 0.29.4: closed by default (the base fixture opens it for the tests that create organizations).</summary>
public sealed class ClosedSignUpFixture : ApiFixture
{
    protected override bool OpenSignUp => false; // the setting is never given: this is the default a new server has
}

/// <summary>Invitations, forgot password and closed sign-up (0.29.4): e-mailed links that let a person choose their own password.</summary>
public class PasswordLinkTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string BadLink = "This link has expired or was already used.";
    private const string NewPassword = "Brand-new-Passw0rd!";
    private static readonly Regex TokenIn = new(@"/set-password\?token=([A-Za-z0-9_\-]+)");

    private static async Task<Guid> RoleIdAsync(HttpClient admin, string name) =>
        Id((await Ok(await admin.GetAsync("/api/roles"))).EnumerateArray().First(r => r.GetProperty("name").GetString() == name));

    /// <summary>Invites a person (no password); returns their id and address.</summary>
    private static async Task<(Guid Id, string Email)> InviteAsync(HttpClient admin, string role = "Technician", string name = "Invited Person")
    {
        var email = Addr("invited");
        var created = await Ok(await admin.PostAsJsonAsync("/api/users", new { fullName = name, email, isActive = true, roleIds = new[] { await RoleIdAsync(admin, role) }, invite = true }));
        return (Id(created), email);
    }

    /// <summary>The token in the newest password e-mail to <paramref name="email"/>.</summary>
    private async Task<string> TokenAsync(string email)
    {
        var row = (await RowsAsync(fx, email)).OrderBy(r => r.CreatedAt).Last();
        var m = TokenIn.Match(WithToken(fx, row));
        Assert.True(m.Success, row.TextBody);
        return m.Groups[1].Value;
    }

    private static async Task<string> TitleAsync(HttpResponseMessage r) =>
        JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString()!;

    private static Task<HttpResponseMessage> SetAsync(HttpClient c, string token, string password) => c.PostAsJsonAsync("/api/auth/set-password", new { token, password });
    private static Task<HttpResponseMessage> LoginAsync(HttpClient c, string email, string password) => c.PostAsJsonAsync("/api/auth/login", new { email, password, rememberMe = false });

    private Task SetLinkTimesAsync(Guid userId, TimeSpan age) => DbAsync(fx, async db =>
    {
        foreach (var l in await db.PasswordLinks.IgnoreQueryFilters().Where(l => l.UserId == userId && l.UsedAt == null).ToListAsync())
        {
            var life = l.ExpiresAt - l.CreatedAt;
            l.CreatedAt = DateTimeOffset.UtcNow - age;
            l.ExpiresAt = l.CreatedAt + life;
        }
        await db.SaveChangesAsync();
        return 0;
    });

    [SkippableFact]
    public async Task Invited_people_set_a_password_and_sign_in()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var (id, email) = await InviteAsync(org.Admin);

        // An invitation and a password are two ways to start: never both, and one of them.
        var role = await RoleIdAsync(org.Admin, "Technician");
        await Bad(await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "Both", email = Addr("both"), isActive = true, roleIds = new[] { role }, invite = true, password = Password }));
        var neither = await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "Neither", email = Addr("neither"), isActive = true, roleIds = new[] { role } });
        Assert.Contains("Set an initial password or send an invitation.", await Bad(neither));

        var listed = (await Ok(await org.Admin.GetAsync("/api/users"))).EnumerateArray().First(u => Id(u) == id);
        Assert.True(listed.GetProperty("invited").GetBoolean());
        var row = Assert.Single(await RowsAsync(fx, email));
        Assert.Equal("You're invited to CMX", row.Subject);
        Assert.Contains("/set-password?token=", row.HtmlBody);
        Assert.Equal("user.invite", row.EventKey);
        var token = await TokenAsync(email);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(fx.Client(), email, Password)).StatusCode); // no password yet

        var anon = fx.Client();
        var shown = await Ok(await anon.PostAsJsonAsync("/api/auth/password-link", new { token }));
        Assert.Equal("Invite", shown.GetProperty("purpose").GetString());
        Assert.Equal("Invited Person", shown.GetProperty("fullName").GetString());
        Assert.Equal(email, shown.GetProperty("email").GetString());
        Assert.Equal("Loop Co", shown.GetProperty("organization").GetString());
        Assert.True(shown.GetProperty("minLength").GetInt32() >= 8);

        // The organization's rules apply: a short password is refused, and the link survives to try again.
        Assert.Contains("password", await Bad(await SetAsync(anon, token, "short")));
        var set = await Ok(await SetAsync(anon, token, NewPassword));
        Assert.Equal(email, set.GetProperty("email").GetString());
        await Ok(await LoginAsync(anon, email, NewPassword));
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/api/auth/me")).StatusCode);

        // It works once.
        var again = await SetAsync(fx.Client(), token, "Another-Passw0rd!x");
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal(BadLink, await TitleAsync(again));
        Assert.Equal(HttpStatusCode.BadRequest, (await fx.Client().PostAsJsonAsync("/api/auth/password-link", new { token })).StatusCode);
        listed = (await Ok(await org.Admin.GetAsync("/api/users"))).EnumerateArray().First(u => Id(u) == id);
        Assert.False(listed.GetProperty("invited").GetBoolean());
        Assert.True(await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AnyAsync(a => a.EntityId == id && a.Action == "PasswordSet")));
    }

    [SkippableFact]
    public async Task Forcing_someone_out_ends_their_pending_links()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var (id, email) = await InviteAsync(org.Admin);
        var token = await TokenAsync(email); // issued before the force-out
        await Ok(await org.Admin.PostAsJsonAsync($"/api/users/{id}/sign-out-everywhere", new { resetTwoStep = false, mustChangePassword = false }));
        var refused = await SetAsync(fx.Client(), token, NewPassword);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(BadLink, await TitleAsync(refused));
    }

    [SkippableFact]
    public async Task Invites_count_against_limits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.TechnicianLimit, 1)));
        await InviteAsync(org.Admin); // the one technician the plan includes
        var email = Addr("second");
        var refused = await org.Admin.PostAsJsonAsync("/api/users",
            new { fullName = "Second", email, isActive = true, roleIds = new[] { await RoleIdAsync(org.Admin, "Technician") }, invite = true });
        Assert.Equal("Your plan includes 1 technician. Ask CWorks to add more.", JsonDocument.Parse(await Bad(refused)).RootElement.GetProperty("title").GetString());
        Assert.Empty(await RowsAsync(fx, email));
        // A requester is a different type: still room.
        await InviteAsync(org.Admin, "Requester");
    }

    [SkippableFact]
    public async Task Links_expire()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var anon = fx.Client();

        var (id, email) = await InviteAsync(org.Admin);
        var invite = await TokenAsync(email);
        var life = await DbAsync(fx, async db => { var l = await db.PasswordLinks.IgnoreQueryFilters().SingleAsync(l => l.UserId == id); return l.ExpiresAt - l.CreatedAt; });
        Assert.Equal(PasswordLinks.InviteLife, life);
        Assert.Equal(TimeSpan.FromDays(7), life);
        await SetLinkTimesAsync(id, TimeSpan.FromDays(6) + TimeSpan.FromHours(23)); // still inside its 7 days
        Assert.Equal(HttpStatusCode.OK, (await anon.PostAsJsonAsync("/api/auth/password-link", new { token = invite })).StatusCode);
        await SetLinkTimesAsync(id, TimeSpan.FromDays(8));
        var expired = await SetAsync(anon, invite, NewPassword);
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Equal(BadLink, await TitleAsync(expired));
        Assert.Equal(HttpStatusCode.BadRequest, (await anon.PostAsJsonAsync("/api/auth/password-link", new { token = invite })).StatusCode);

        // A reset lasts an hour.
        var person = await UserAsync(fx, org.Admin, "Technician");
        await Ok(await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = person.Email }));
        var reset = await TokenAsync(person.Email);
        Assert.Equal(PasswordLinks.ResetLife, await DbAsync(fx, async db => { var l = await db.PasswordLinks.IgnoreQueryFilters().SingleAsync(l => l.UserId == person.Id); return l.ExpiresAt - l.CreatedAt; }));
        await SetLinkTimesAsync(person.Id, TimeSpan.FromMinutes(59));
        Assert.Equal(HttpStatusCode.OK, (await anon.PostAsJsonAsync("/api/auth/password-link", new { token = reset })).StatusCode);
        await SetLinkTimesAsync(person.Id, TimeSpan.FromMinutes(61));
        Assert.Equal(BadLink, await TitleAsync(await SetAsync(anon, reset, NewPassword)));
        await Ok(await LoginAsync(fx.Client(), person.Email, Password)); // the password is unchanged
    }

    [SkippableFact]
    public async Task Forgot_password_never_says_who_exists()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var anon = fx.Client();
        var known = await UserAsync(fx, org.Admin, "Technician");
        var unknown = Addr("nobody");

        var a = await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = unknown });
        var b = await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = known.Email });
        Assert.Equal(HttpStatusCode.OK, a.StatusCode);
        Assert.Equal(a.StatusCode, b.StatusCode);
        Assert.Equal(await a.Content.ReadAsStringAsync(), await b.Content.ReadAsStringAsync());
        Assert.True(JsonDocument.Parse(await b.Content.ReadAsStringAsync()).RootElement.GetProperty("ok").GetBoolean());
        Assert.Empty(await RowsAsync(fx, unknown));
        var row = Assert.Single(await RowsAsync(fx, known.Email));
        Assert.Equal("Reset your CMX password", row.Subject);
        Assert.Equal("user.reset", row.EventKey);
        Assert.Contains("/set-password?token=", row.TextBody);
        // The request is on the person's own activity; an address nobody has leaves nothing behind.
        Assert.True(await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AnyAsync(e => e.EntityId == known.Id && e.Action == "PasswordResetRequested")));
        Assert.False(await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AnyAsync(e => e.Action == "PasswordResetRequested" && e.EntityId != known.Id && e.TenantId == org.Tenant)));
        Assert.Equal(HttpStatusCode.OK, (await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = "" })).StatusCode);

        // Someone who never chose a password is sent their invitation again.
        var (invitedId, invitedEmail) = await InviteAsync(org.Admin);
        await SetLinkTimesAsync(invitedId, TimeSpan.FromMinutes(6)); // a person is sent one link per 5 minutes (0.30.0)
        await Ok(await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = invitedEmail }));
        Assert.Equal(["You're invited to CMX", "You're invited to CMX"], (await RowsAsync(fx, invitedEmail)).Select(r => r.Subject).ToArray());

        // Those who can't use a link get the same answer and nothing else: a service account, a deactivated person, a suspended organization.
        var service = await UserAsync(fx, org.Admin, "Technician", name: "Service");
        await DbAsync(fx, db => db.Users.Where(u => u.Id == service.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsServiceAccount, true)));
        var inactive = await UserAsync(fx, org.Admin, "Technician", name: "Gone");
        await DbAsync(fx, db => db.Users.Where(u => u.Id == inactive.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
        var other = await OrgAsync(fx);
        var suspended = await UserAsync(fx, other.Admin, "Technician");
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == other.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.State, SubscriptionState.Suspended)));
        foreach (var address in new[] { service.Email, inactive.Email, suspended.Email })
        {
            var r = await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = address });
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal(await a.Content.ReadAsStringAsync(), await r.Content.ReadAsStringAsync());
            Assert.Empty(await RowsAsync(fx, address));
        }
        Assert.False(await DbAsync(fx, db => db.PasswordLinks.IgnoreQueryFilters().AnyAsync(l => l.UserId == service.Id || l.UserId == inactive.Id || l.UserId == suspended.Id)));
    }

    [SkippableFact]
    public async Task Setting_a_password_signs_out_other_devices()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var person = await UserAsync(fx, org.Admin, "Technician"); // signed in on this device
        var second = fx.Client();
        await Ok(await LoginAsync(second, person.Email, Password)); // and on another
        Assert.Equal(HttpStatusCode.OK, (await person.Client.GetAsync("/api/auth/me")).StatusCode);
        // Locked out after too many wrong passwords.
        await DbAsync(fx, db => db.Users.Where(u => u.Id == person.Id).ExecuteUpdateAsync(s => s
            .SetProperty(u => u.LockoutEnd, DateTimeOffset.UtcNow.AddMinutes(30)).SetProperty(u => u.AccessFailedCount, 4)));

        var anon = fx.Client();
        await Ok(await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = person.Email }));
        var first = await TokenAsync(person.Email);
        await SetLinkTimesAsync(person.Id, TimeSpan.FromMinutes(6)); // the 5-minute cooldown (0.30.0) has passed
        await Ok(await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = person.Email }));
        var latest = await TokenAsync(person.Email);
        Assert.NotEqual(first, latest);
        Assert.Equal(BadLink, await TitleAsync(await SetAsync(anon, first, NewPassword))); // a newer e-mail ends the older link

        await Ok(await SetAsync(anon, latest, NewPassword));
        Assert.Equal(HttpStatusCode.Unauthorized, (await person.Client.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(fx.Client(), person.Email, Password)).StatusCode);
        var fresh = fx.Client();
        await Ok(await LoginAsync(fresh, person.Email, NewPassword)); // also no longer locked out
        Assert.Equal(HttpStatusCode.OK, (await fresh.GetAsync("/api/auth/me")).StatusCode);
        Assert.False(await DbAsync(fx, db => db.PasswordLinks.IgnoreQueryFilters().AnyAsync(l => l.UserId == person.Id && l.UsedAt == null)));
        Assert.True(await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AnyAsync(a => a.EntityId == person.Id && a.Action == "PasswordReset")));
        // The new password counts as used: it can't be chosen again right away.
        await DbAsync(fx, db => db.PasswordLinks.IgnoreQueryFilters().Where(l => l.UserId == person.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.CreatedAt, DateTimeOffset.UtcNow.AddMinutes(-6))));
        await Ok(await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = person.Email }));
        Assert.Contains("password", await Bad(await SetAsync(anon, await TokenAsync(person.Email), NewPassword)));
    }

    [SkippableFact]
    public async Task Resend_to_someone_with_a_password_is_a_reset()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var person = await UserAsync(fx, org.Admin, "Technician");
        var reset = await Ok(await org.Admin.PostAsync($"/api/users/{person.Id}/invite", null));
        Assert.Equal("Reset", reset.GetProperty("purpose").GetString());
        var row = Assert.Single(await RowsAsync(fx, person.Email));
        Assert.Equal("Reset your CMX password", row.Subject);
        Assert.Equal("Reset", (await Ok(await fx.Client().PostAsJsonAsync("/api/auth/password-link", new { token = await TokenAsync(person.Email) }))).GetProperty("purpose").GetString());

        // Someone who never chose a password is invited again, with a new link that ends the old one.
        var (id, email) = await InviteAsync(org.Admin);
        var firstToken = await TokenAsync(email);
        Assert.Equal("Invite", (await Ok(await org.Admin.PostAsync($"/api/users/{id}/invite", null))).GetProperty("purpose").GetString());
        Assert.Equal(2, (await RowsAsync(fx, email)).Count);
        Assert.Equal(BadLink, await TitleAsync(await SetAsync(fx.Client(), firstToken, NewPassword)));
        await Ok(await SetAsync(fx.Client(), await TokenAsync(email), NewPassword));

        // Not for people who can't have one, nor without the right to manage users.
        var inactive = await UserAsync(fx, org.Admin, "Technician", name: "Gone");
        await DbAsync(fx, db => db.Users.Where(u => u.Id == inactive.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
        await Bad(await org.Admin.PostAsync($"/api/users/{inactive.Id}/invite", null));
        Assert.Equal(HttpStatusCode.Forbidden, (await person.Client.PostAsync($"/api/users/{person.Id}/invite", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PostAsync($"/api/users/{Guid.NewGuid()}/invite", null)).StatusCode);
    }

    [SkippableFact]
    public async Task Renewing_a_password_ends_links_already_e_mailed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var person = await UserAsync(fx, org.Admin, "Technician");
        var anon = fx.Client();
        await Ok(await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = person.Email }));
        var token = await TokenAsync(person.Email);
        Assert.True(await DbAsync(fx, db => db.PasswordLinks.IgnoreQueryFilters().AnyAsync(l => l.UserId == person.Id && l.UsedAt == null)));

        // The renewal page is for a password that has to be renewed: here, an administrator's reset.
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == person.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.MustChangePassword, true)));
        await Ok(await anon.PostAsJsonAsync("/api/auth/renew-password", new { email = person.Email, password = Password, newPassword = "Renewed0ne!x", rememberMe = false }));

        Assert.False(await DbAsync(fx, db => db.PasswordLinks.IgnoreQueryFilters().AnyAsync(l => l.UserId == person.Id && l.UsedAt == null)));
        Assert.Equal(BadLink, await TitleAsync(await SetAsync(fx.Client(), token, NewPassword)));
    }

    [SkippableFact]
    public async Task Sending_a_link_to_an_address_that_cannot_receive_mail_says_so()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var person = await UserAsync(fx, org.Admin, "Technician");
        await DbAsync(fx, db => db.Users.Where(u => u.Id == person.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.Email, "not an address@x")));

        var refused = await org.Admin.PostAsync($"/api/users/{person.Id}/invite", null);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var body = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Enter a valid email address.", body.GetProperty("errors").GetProperty("email")[0].GetString());
        Assert.False(await DbAsync(fx, db => db.PasswordLinks.IgnoreQueryFilters().AnyAsync(l => l.UserId == person.Id)));
    }

    [SkippableFact]
    public async Task Password_emails_have_Arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["defaultLanguage"] = "ar");
        var (id, invited) = await InviteAsync(org.Admin);
        var invite = Assert.Single(await RowsAsync(fx, invited));
        Assert.Equal("تمت دعوتك إلى CMX", invite.Subject);
        Assert.Contains("dir=\"rtl\"", invite.HtmlBody);
        foreach (var arabic in new[] { "عيّن كلمة المرور لتبدأ استخدام CMX", "اضغط على الزر لاختيار كلمة المرور. الرابط صالح لمدة 7 أيام ويُستخدم مرة واحدة فقط.", "عيّن كلمة المرور" })
        {
            Assert.Contains(arabic, invite.TextBody);
            Assert.Contains(arabic, invite.HtmlBody);
        }

        var person = await UserAsync(fx, org.Admin, "Technician");
        await DbAsync(fx, db => db.Users.Where(u => u.Id == person.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.Language, (string?)null))); // signing in kept English for them; back to the organization's
        await Ok(await fx.Client().PostAsJsonAsync("/api/auth/forgot-password", new { email = person.Email }));
        var reset = Assert.Single(await RowsAsync(fx, person.Email));
        Assert.Equal("إعادة تعيين كلمة مرور CMX", reset.Subject);
        foreach (var arabic in new[] { "اختر كلمة مرور جديدة", "الرابط صالح لمدة ساعة واحدة ويُستخدم مرة واحدة فقط. إذا لم تطلب ذلك، يمكنك تجاهل هذه الرسالة؛ وتبقى كلمة المرور كما هي." })
            Assert.Contains(arabic, reset.TextBody);

        // The person's own language wins over the organization's.
        await DbAsync(fx, db => db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.Language, "en")));
        await Ok(await org.Admin.PostAsync($"/api/users/{id}/invite", null));
        Assert.Equal("You're invited to CMX", (await RowsAsync(fx, invited)).OrderBy(r => r.CreatedAt).Last().Subject);
    }

    [SkippableFact]
    public async Task Changing_or_deactivating_a_person_ends_their_open_links()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var anon = fx.Client();
        var role = await RoleIdAsync(org.Admin, "Technician");

        // An invitation sent to a mistyped address, then corrected: the old mailbox's link is dead.
        var (id, email) = await InviteAsync(org.Admin);
        var old = await TokenAsync(email);
        await Ok(await org.Admin.PutAsJsonAsync($"/api/users/{id}", new { fullName = "Invited Person", email = Addr("fixed"), isActive = true, roleIds = new[] { role } }));
        Assert.Equal(HttpStatusCode.BadRequest, (await anon.PostAsJsonAsync("/api/auth/password-link", new { token = old })).StatusCode);
        Assert.Equal(BadLink, await TitleAsync(await SetAsync(anon, old, NewPassword)));

        // A reset link issued before a deactivation stays dead after reactivation.
        var person = await UserAsync(fx, org.Admin, "Technician");
        await Ok(await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = person.Email }));
        var reset = await TokenAsync(person.Email);
        object Edit(bool active) => new { fullName = "Technician", email = person.Email, isActive = active, roleIds = new[] { role } };
        await Ok(await org.Admin.PutAsJsonAsync($"/api/users/{person.Id}", Edit(false)));
        Assert.Equal(HttpStatusCode.BadRequest, (await anon.PostAsJsonAsync("/api/auth/password-link", new { token = reset })).StatusCode);
        await Ok(await org.Admin.PutAsJsonAsync($"/api/users/{person.Id}", Edit(true)));
        Assert.Equal(HttpStatusCode.BadRequest, (await anon.PostAsJsonAsync("/api/auth/password-link", new { token = reset })).StatusCode);
        Assert.Equal(BadLink, await TitleAsync(await SetAsync(anon, reset, NewPassword)));
    }

    [SkippableFact]
    public async Task A_suspended_organizations_links_stop_working()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var person = await UserAsync(fx, org.Admin, "Technician");
        var anon = fx.Client();
        await Ok(await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = person.Email }));
        var token = await TokenAsync(person.Email);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.State, SubscriptionState.Suspended)));
        Assert.Equal(BadLink, await TitleAsync(await SetAsync(anon, token, NewPassword)));
    }

    [SkippableFact]
    public async Task Changing_a_password_ends_open_reset_links()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var anon = fx.Client();
        var person = await UserAsync(fx, org.Admin, "Technician");
        await Ok(await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = person.Email }));
        var viaChange = await TokenAsync(person.Email);
        await Ok(await person.Client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = Password, newPassword = "Changed-Passw0rd!x" }));
        Assert.Equal(BadLink, await TitleAsync(await SetAsync(anon, viaChange, NewPassword)));

        var other = await UserAsync(fx, org.Admin, "Technician");
        await Ok(await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = other.Email }));
        var viaAdmin = await TokenAsync(other.Email);
        await Ok(await org.Admin.PostAsJsonAsync($"/api/users/{other.Id}/password", new { password = "Admin-Set-Passw0rd!x" }));
        Assert.Equal(BadLink, await TitleAsync(await SetAsync(anon, viaAdmin, NewPassword)));
    }

    [SkippableFact]
    public async Task Inviting_an_unmailable_address_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var role = await RoleIdAsync(org.Admin, "Technician");
        var body = await Bad(await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "Nowhere", email = "a@b", isActive = true, roleIds = new[] { role }, invite = true }));
        Assert.Contains("email", body);
        Assert.DoesNotContain(await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Select(u => u.Email).ToListAsync()), e => e == "a@b");
    }

    [SkippableFact]
    public async Task Links_are_rate_limited_per_address()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        await using var limited = fx.Factory!.WithWebHostBuilder(b =>
        {
            b.UseSetting("Abuse:Enabled", "true");
            b.UseSetting("Abuse:ResetsPerHour", "3");
        });
        var c = limited.CreateClient();
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/auth/forgot-password", new { email = Addr("x") })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await c.PostAsJsonAsync("/api/auth/forgot-password", new { email = Addr("x") })).StatusCode);
    }
}

public class ClosedSignUpTests(ClosedSignUpFixture fx) : IClassFixture<ClosedSignUpFixture>
{
    [SkippableFact]
    public async Task Sign_up_is_closed_by_default()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var c = fx.Client();
        Assert.False((await Ok(await c.GetAsync("/api/auth/options"))).GetProperty("allowRegistration").GetBoolean());
        var r = await c.PostAsJsonAsync("/api/auth/register", new { organizationName = "Closed Co", fullName = "Admin", email = Addr("closed"), password = "Passw0rd!x" });
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
    }
}
