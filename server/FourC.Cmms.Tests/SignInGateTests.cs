using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// The sign-in gate (0.30.0): a person with two-step (or required to have it) gets a 5-minute ticket, not a session; the second step, the
/// setup at sign-in and the one-session question all run on that ticket; wrong codes count toward the person's lockout, atomically.
/// </summary>
public class SignInGateTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    internal const string AdminPassword = "Passw0rd!x";
    private const string Ticket = SignInGate.CookieName;
    private const string AndroidUa = "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Mobile Safari/537.36 4CCMMS-Android/0.30.0";
    private const string WrongCodeText = "That code didn't work.";

    internal static Task<HttpResponseMessage> PasswordAsync(HttpClient c, string email, string password = AdminPassword, bool remember = false, bool technician = false, bool endOthers = false) =>
        c.PostAsJsonAsync("/api/auth/login", new { email, password, rememberMe = remember, technician, endOtherSessions = endOthers });

    internal static Task<HttpResponseMessage> CodeAsync(HttpClient c, string? code = null, string? recoveryCode = null) =>
        c.PostAsJsonAsync("/api/auth/two-step", new { code, recoveryCode });

    /// <summary>Asserts the status (and the problem's code when given) and returns the body.</summary>
    internal static async Task<JsonElement> Refused(HttpResponseMessage r, HttpStatusCode status, string? code = null)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode}: {body}");
        var json = JsonDocument.Parse(body).RootElement.Clone();
        if (code is not null) Assert.Equal(code, json.GetProperty("code").GetString());
        return json;
    }

    private static bool SetsCookie(HttpResponseMessage r, string name) =>
        r.Headers.TryGetValues("Set-Cookie", out var values) && values.Any(v => v.StartsWith(name + "=", StringComparison.Ordinal) && !v.StartsWith(name + "=;", StringComparison.Ordinal));

    private static HttpClient Raw(ApiFixture f, string ticket) => OperatorAuthTests.Raw(f, $"{Ticket}={ticket}");

    /// <summary>Turns two-step on for the signed-in person with this step's code, so sign-in codes use the next step.</summary>
    internal static async Task<(string Secret, string[] Codes)> TwoStepOnAsync(HttpClient signedIn)
    {
        var start = await Ok(await signedIn.PostAsync("/api/auth/me/two-step/authenticator/start", null));
        var secret = start.GetProperty("secret").GetString()!;
        var done = await Ok(await signedIn.PostAsJsonAsync("/api/auth/me/two-step/authenticator/confirm",
            new { setupToken = start.GetProperty("setupToken").GetString(), code = Authenticator.Code(secret) }));
        return (secret, [.. done.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!)]);
    }

    /// <summary>A six-digit code that is no step's within twelve of now: wrong, and without the clock hint.</summary>
    private static string WrongCode(string secret)
    {
        var key = Authenticator.Decode(secret);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var near = Enumerable.Range(-12, 25).Select(k => Totp.Compute(key, now + k * Totp.PeriodSeconds)).ToHashSet();
        return new[] { "000000", "111111", "222222", "333333", "444444", "555555" }.First(c => !near.Contains(c));
    }

    private Task ForgetLastCodeAsync(Guid userId) =>
        DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.LastTotpStep, (long?)null)));

    private Task<(int Failed, DateTimeOffset? LockoutEnd, long? LastStep, int CodesLeft)> StateAsync(Guid userId) => DbAsync(fx, async db =>
    {
        var u = await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == userId);
        return (u.AccessFailedCount, u.LockoutEnd, u.LastTotpStep, u.RecoveryCodeHashes.Count);
    });

    private Task<List<FourC.Cmms.Core.Auditing.AuditEntry>> EventsAsync(Guid userId) =>
        DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.EntityType == "AppUser" && a.EntityId == userId).ToListAsync());

    private Task<int> ActiveSessionsAsync(Guid userId) =>
        DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().CountAsync(s => s.UserId == userId && s.RevokedAt == null));

    [SkippableFact]
    public async Task No_two_step_signs_in_as_before()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        // Sign-up went through the gate too: a device session and a sign-in entry from the start.
        Assert.Contains(await EventsAsync(org.AdminId), e => e.Action == "SignedIn");

        var c = fx.Client();
        var r = await PasswordAsync(c, org.AdminEmail);

        await Ok(r);
        Assert.False(SetsCookie(r, Ticket));
        Assert.True(SetsCookie(r, "cmms.auth"));
        await Ok(await c.GetAsync("/api/auth/me"));
    }

    [SkippableFact]
    public async Task Two_step_person_gets_a_ticket_not_a_session()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await TwoStepOnAsync(org.Admin);
        var c = fx.Client();

        var first = await PasswordAsync(c, org.AdminEmail);

        var body = await Refused(first, HttpStatusCode.Forbidden, "two-step");
        Assert.Equal(["authenticator", "recovery"], body.GetProperty("methods").EnumerateArray().Select(m => m.GetString()!).ToArray());
        Assert.False(SetsCookie(first, "cmms.auth"));
        var header = first.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith(Ticket + "=", StringComparison.Ordinal));
        Assert.Contains("path=/api/auth/two-step", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", header, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        // The ticket opens nothing but the second step, even sent as the app's own cookie.
        var ticket = OperatorAuthTests.CookieValue(first, Ticket);
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperatorAuthTests.Raw(fx, $"cmms.auth={ticket}").GetAsync("/api/auth/me")).StatusCode);

        var done = await CodeAsync(c, Authenticator.Code(secret, 1));

        await Ok(done);
        Assert.True(SetsCookie(done, "cmms.auth"));
        await Ok(await c.GetAsync("/api/auth/me"));
        // The ticket ended with the sign-in.
        Assert.Equal(HttpStatusCode.Unauthorized, (await CodeAsync(c, Authenticator.Code(secret, 1))).StatusCode);
        Assert.Equal(0, (await StateAsync(org.AdminId)).Failed);
    }

    [SkippableFact]
    public async Task A_secret_this_server_cannot_open_is_refused_but_not_counted()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, codes) = await TwoStepOnAsync(org.Admin);
        // R76: the stored secret is under a key this server can't read (a rollback, another master key): here, bytes no key ever protected.
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.ProtectedTotpSecret, Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(80)))));
        var c = fx.Client();
        await Refused(await PasswordAsync(c, org.AdminEmail), HttpStatusCode.Forbidden, "two-step");

        // Fail closed, but not a guess: not counted, no TwoStepFailed entry, and the ticket stays.
        for (var i = 0; i < TwoStepUser.MaxFailedAttempts + 1; i++)
        {
            var body = await Refused(await CodeAsync(c, Authenticator.Code(secret, 1)), HttpStatusCode.BadRequest, TwoStepUser.CodeUnavailableCode);
            Assert.Equal(TwoStepUser.CodeUnavailable, body.GetProperty("title").GetString());
        }
        Assert.Equal(0, (await StateAsync(org.AdminId)).Failed);
        Assert.Null((await StateAsync(org.AdminId)).LockoutEnd);
        Assert.False(await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AnyAsync(a => a.EntityId == org.AdminId && a.Action == "TwoStepFailed")));

        // A recovery code still works on the same ticket (it doesn't depend on the key ring).
        await Ok(await CodeAsync(c, recoveryCode: codes[0]));
        await Ok(await c.GetAsync("/api/auth/me"));

        // My account's proof says the same, uncounted; a recovery code there works too.
        var asked = await c.PostAsJsonAsync("/api/auth/me/two-step/recovery-codes", new { code = Authenticator.Code(secret, 1) });
        Assert.Equal(TwoStepUser.CodeUnavailable, (await Refused(asked, HttpStatusCode.BadRequest, TwoStepUser.CodeUnavailableCode)).GetProperty("title").GetString());
        Assert.Equal(0, (await StateAsync(org.AdminId)).Failed);
    }

    [SkippableFact]
    public async Task Recovery_code_signs_in_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (_, codes) = await TwoStepOnAsync(org.Admin);
        var c = fx.Client();
        await Refused(await PasswordAsync(c, org.AdminEmail), HttpStatusCode.Forbidden, "two-step");

        await Ok(await CodeAsync(c, recoveryCode: codes[0]));
        await Ok(await c.GetAsync("/api/auth/me"));

        var d = fx.Client();
        await Refused(await PasswordAsync(d, org.AdminEmail), HttpStatusCode.Forbidden, "two-step");
        Assert.Contains(WrongCodeText, await Bad(await CodeAsync(d, recoveryCode: codes[0])));
        Assert.Equal(HttpStatusCode.Unauthorized, (await d.GetAsync("/api/auth/me")).StatusCode);
        // Another unused code still works, typed any way.
        await Ok(await CodeAsync(d, recoveryCode: codes[1].ToLowerInvariant().Replace("-", "")));

        Assert.Equal(8, (await StateAsync(org.AdminId)).CodesLeft);
        var events = await EventsAsync(org.AdminId);
        Assert.Equal(2, events.Count(e => e.Action == "RecoveryCodeUsed"));
        Assert.Single(events, e => e.Action == "TwoStepFailed");
        Assert.All(events, e => Assert.DoesNotContain(codes[0], e.Changes ?? ""));
    }

    [SkippableFact]
    public async Task Required_person_must_set_up_first()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await org.Admin.PutAsJsonAsync("/api/settings/security/two-step", new { requireFor = new[] { "administrators" } }));
        var c = fx.Client();

        var first = await PasswordAsync(c, org.AdminEmail);

        await Refused(first, HttpStatusCode.Forbidden, "two-step-setup");
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        // The setup can't be skipped: no finishing, and no code step, before it is done.
        var ticket = OperatorAuthTests.CookieValue(first, Ticket);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Raw(fx, ticket).PostAsJsonAsync("/api/auth/two-step/finish", new { endOtherSessions = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await CodeAsync(Raw(fx, ticket), "123456")).StatusCode);

        var start = await Ok(await c.PostAsync("/api/auth/two-step/setup/start", null));
        var secret = start.GetProperty("secret").GetString()!;
        var token = start.GetProperty("setupToken").GetString()!;
        Assert.Contains("otpauth://", start.GetProperty("uri").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/auth/two-step/setup/confirm", new { setupToken = token, code = WrongCode(secret) })).StatusCode);
        var done = await Ok(await c.PostAsJsonAsync("/api/auth/two-step/setup/confirm", new { setupToken = token, code = Authenticator.Code(secret) }));

        Assert.Equal(10, done.GetProperty("recoveryCodes").GetArrayLength());
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode); // the codes are shown first
        await Ok(await c.PostAsJsonAsync("/api/auth/two-step/finish", new { endOtherSessions = false }));
        var me = await Ok(await c.GetAsync("/api/auth/me"));
        Assert.True(me.GetProperty("twoStep").GetProperty("enabled").GetBoolean());
        Assert.True(me.GetProperty("twoStep").GetProperty("required").GetBoolean());
        Assert.Contains(await EventsAsync(org.AdminId), e => e.Action == "TwoStepEnabled");
        // The ticket is spent.
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsJsonAsync("/api/auth/two-step/finish", new { endOtherSessions = false })).StatusCode);
    }

    [SkippableFact]
    public async Task Ticket_expires_after_5_minutes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await TwoStepOnAsync(org.Admin);
        var c = fx.Client();
        var real = OperatorAuthTests.CookieValue(await PasswordAsync(c, org.AdminEmail), Ticket);
        var format = fx.Factory!.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(SignInGate.PendingScheme).TicketDataFormat;
        var issued = format.Unprotect(real)!;
        Assert.DoesNotContain(issued.Principal.Claims, cl => cl.Type == SignInGate.SetupStartedClaim); // not a setup: 5 minutes
        // The person last signed in an hour ago, so the forged tickets below are refused for their time alone.
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(x => x.SetProperty(u => u.LastLoginAt, DateTimeOffset.UtcNow.AddHours(-1))));
        var sixAgo = DateTimeOffset.UtcNow.AddMinutes(-6);
        string Forge(DateTimeOffset expires)
        {
            var claims = issued.Principal.Claims.Select(cl => cl.Type == SignInGate.PasswordAtClaim
                ? new Claim(cl.Type, sixAgo.UtcTicks.ToString(CultureInfo.InvariantCulture)) : new Claim(cl.Type, cl.Value));
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SignInGate.PendingScheme));
            return format.Protect(new AuthenticationTicket(principal, new AuthenticationProperties { IssuedUtc = sixAgo, ExpiresUtc = expires }, SignInGate.PendingScheme));
        }
        var code = Authenticator.Code(secret, 1);

        // Issued six minutes ago: the cookie has run out...
        Assert.Equal(HttpStatusCode.Unauthorized, (await CodeAsync(Raw(fx, Forge(sixAgo + SignInGate.PendingLife)), code)).StatusCode);
        // ...and the time inside it is checked too, whatever the cookie says.
        Assert.Equal(HttpStatusCode.Unauthorized, (await CodeAsync(Raw(fx, Forge(DateTimeOffset.UtcNow.AddMinutes(4))), code)).StatusCode);

        // Neither spent the code or counted: the real ticket, with the same code, works.
        Assert.Equal(0, (await StateAsync(org.AdminId)).Failed);
        await Ok(await CodeAsync(c, code));
    }

    [SkippableFact]
    public async Task Ticket_from_before_a_password_change_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await TwoStepOnAsync(org.Admin);
        var c = fx.Client();
        await Refused(await PasswordAsync(c, org.AdminEmail), HttpStatusCode.Forbidden, "two-step");
        // Meanwhile the person changes their password where they are signed in.
        await Ok(await org.Admin.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = AdminPassword, newPassword = "Renewed0ne!x" }));
        var other = fx.Client();
        await Refused(await PasswordAsync(other, org.AdminEmail, "Renewed0ne!x"), HttpStatusCode.Forbidden, "two-step");
        var before = await StateAsync(org.AdminId);
        var code = Authenticator.Code(secret, 1);

        var stale = await CodeAsync(c, code);

        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(before, await StateAsync(org.AdminId)); // nothing spent, nothing counted
        // The ticket that came with the new password works with that same code.
        await Ok(await CodeAsync(other, code));
    }

    [SkippableFact]
    public async Task Wrong_codes_lock_the_person()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await TwoStepOnAsync(org.Admin);
        var wrong = WrongCode(secret);
        var c = fx.Client();
        await Refused(await PasswordAsync(c, org.AdminEmail), HttpStatusCode.Forbidden, "two-step");

        for (var i = 1; i <= 7; i++)
        {
            Assert.Contains(WrongCodeText, await Bad(await CodeAsync(c, wrong)));
            if (i is 3 or 6)
            {
                // R24: a fresh, right password between the guesses never wipes them.
                await Refused(await PasswordAsync(c, org.AdminEmail), HttpStatusCode.Forbidden, "two-step");
                Assert.Equal(i, (await StateAsync(org.AdminId)).Failed);
            }
        }
        var eighth = await CodeAsync(c, wrong);

        Assert.Equal(HttpStatusCode.TooManyRequests, eighth.StatusCode);
        Assert.Contains("Too many failed attempts", await eighth.Content.ReadAsStringAsync());
        Assert.True((await StateAsync(org.AdminId)).LockoutEnd > DateTimeOffset.UtcNow);
        // Locked: the right password is turned away too.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PasswordAsync(fx.Client(), org.AdminEmail)).StatusCode);
        var events = await EventsAsync(org.AdminId);
        Assert.Equal(8, events.Count(e => e.Action == "TwoStepFailed"));
        Assert.Single(events, e => e.Action == "LockedOut");
        Assert.All(events, e => Assert.DoesNotContain(wrong, e.Changes ?? ""));
    }

    [SkippableFact]
    public async Task Wrong_codes_sent_at_once_are_all_counted()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await TwoStepOnAsync(org.Admin);
        var wrong = WrongCode(secret);

        // R25: making new codes needs a code; five wrong ones at once all count...
        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => org.Admin.PostAsJsonAsync("/api/auth/me/two-step/recovery-codes", new { code = wrong })));
        Assert.All(answers, a => Assert.Equal(HttpStatusCode.BadRequest, a.StatusCode));
        Assert.Equal(5, (await StateAsync(org.AdminId)).Failed);

        // ...and so do wrong codes at sign-in, sent together on one ticket.
        var ticket = OperatorAuthTests.CookieValue(await PasswordAsync(fx.Client(), org.AdminEmail), Ticket);
        var more = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => CodeAsync(Raw(fx, ticket), wrong)));
        Assert.All(more, a => Assert.Equal(HttpStatusCode.BadRequest, a.StatusCode));
        Assert.Equal(7, (await StateAsync(org.AdminId)).Failed);

        // The counter itself: eight at once lock the person exactly once.
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.AccessFailedCount, 0)));
        var counted = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => DbAsync(fx, db => TwoStepUser.CountFailureAsync(db, org.AdminId, default))));
        Assert.Single(counted, r => r.LockedByThis);
        var state = await StateAsync(org.AdminId);
        Assert.Equal(0, state.Failed);
        Assert.True(state.LockoutEnd > DateTimeOffset.UtcNow.AddMinutes(9));
    }

    [SkippableFact]
    public async Task Clock_far_off_is_refused_with_a_hint()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await TwoStepOnAsync(org.Admin);
        var c = fx.Client();
        await Refused(await PasswordAsync(c, org.AdminEmail), HttpStatusCode.Forbidden, "two-step");

        var late = await Refused(await CodeAsync(c, Authenticator.Code(secret, -2)), HttpStatusCode.BadRequest);

        Assert.Equal(WrongCodeText, late.GetProperty("title").GetString());
        Assert.Equal("check-time", late.GetProperty("hint").GetString());
        Assert.Equal(1, (await StateAsync(org.AdminId)).Failed); // counted once
        Assert.Single(await EventsAsync(org.AdminId), e => e.Action == "TwoStepFailed");
        // A plain wrong code carries no hint; the right code still works.
        var plain = await Refused(await CodeAsync(c, WrongCode(secret)), HttpStatusCode.BadRequest);
        Assert.False(plain.TryGetProperty("hint", out _));
        await Ok(await CodeAsync(c, Authenticator.Code(secret, 1)));
    }

    [SkippableFact]
    public async Task Same_code_twice()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await TwoStepOnAsync(org.Admin);
        var c = fx.Client();
        var ticket = OperatorAuthTests.CookieValue(await PasswordAsync(c, org.AdminEmail), Ticket);
        var code = Authenticator.Code(secret, 1);

        await Ok(await CodeAsync(c, code));
        var second = await CodeAsync(Raw(fx, ticket), code); // a double tap, or a second tab

        Assert.Contains(WrongCodeText, await Bad(second));
        await Ok(await c.GetAsync("/api/auth/me")); // the first sign-in lives on
        Assert.Equal(0, (await StateAsync(org.AdminId)).Failed); // a repeat isn't a guess

        // Both at the very same moment: one sign-in, never two.
        await ForgetLastCodeAsync(org.AdminId);
        var again = OperatorAuthTests.CookieValue(await PasswordAsync(fx.Client(), org.AdminEmail), Ticket);
        var sessions = await ActiveSessionsAsync(org.AdminId);
        var both = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => CodeAsync(Raw(fx, again), Authenticator.Code(secret))));
        var winner = Assert.Single(both, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.BadRequest);
        Assert.Equal(sessions + 1, await ActiveSessionsAsync(org.AdminId));
        await Ok(await OperatorAuthTests.Raw(fx, $"cmms.auth={OperatorAuthTests.CookieValue(winner, "cmms.auth")}").GetAsync("/api/auth/me"));
    }

    [SkippableFact]
    public async Task One_session_question_comes_after_the_code()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await PasswordRuleTests.SetSecurity(org.Admin, oneSession: true));
        var (secret, _) = await TwoStepOnAsync(org.Admin); // org.Admin is the other device, still signed in
        var c = fx.Client();
        var first = await PasswordAsync(c, org.AdminEmail);
        await Refused(first, HttpStatusCode.Forbidden, "two-step"); // the code comes first
        var unverified = OperatorAuthTests.CookieValue(first, Ticket);

        var asked = await Refused(await CodeAsync(c, Authenticator.Code(secret, 1)), HttpStatusCode.Conflict, "other-session");

        Assert.False(string.IsNullOrEmpty(asked.GetProperty("device").GetString()));
        await Ok(await org.Admin.GetAsync("/api/auth/me")); // asking ended nothing
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        // The ticket from before the code can't answer the question.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Raw(fx, unverified).PostAsJsonAsync("/api/auth/two-step/finish", new { endOtherSessions = true })).StatusCode);

        await Ok(await c.PostAsJsonAsync("/api/auth/two-step/finish", new { endOtherSessions = true })); // no code again

        await Ok(await c.GetAsync("/api/auth/me"));
        var ended = await org.Admin.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        Assert.Equal("1", ended.Headers.GetValues("X-Session-Revoked").Single());
        Assert.Contains(await EventsAsync(org.AdminId), e => e.Action == "OtherSessionsEnded");
    }

    private Task<string?> HashAsync(Guid userId) =>
        DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == userId).Select(u => u.PasswordHash).SingleAsync());

    internal static Task<HttpResponseMessage> NewPasswordAsync(HttpClient c, string password) =>
        c.PostAsJsonAsync("/api/auth/two-step/new-password", new { password });

    [SkippableFact]
    public async Task Renewing_an_expired_password_still_asks_two_step()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await TwoStepOnAsync(org.Admin);
        await Ok(await PasswordRuleTests.SetSecurity(org.Admin, expiry: 30));
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.PasswordChangedAt, DateTimeOffset.UtcNow.AddDays(-31))));
        var hash = await HashAsync(org.AdminId);
        var c = fx.Client();

        // R27: the second step comes first; the password is untouched until it has passed.
        var login = await PasswordAsync(c, org.AdminEmail);
        await Refused(login, HttpStatusCode.Forbidden, "two-step");
        var unverified = OperatorAuthTests.CookieValue(login, Ticket);
        Assert.Equal(HttpStatusCode.Unauthorized, (await NewPasswordAsync(Raw(fx, unverified), "Renewed0ne!x")).StatusCode); // not before the code
        Assert.Equal(hash, await HashAsync(org.AdminId));

        var asked = await Refused(await CodeAsync(c, Authenticator.Code(secret, 1)), HttpStatusCode.Forbidden, "new-password");
        Assert.Equal("Your password has expired. Choose a new one.", asked.GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(hash, await HashAsync(org.AdminId));
        // Finishing can't skip the new password.
        await Refused(await c.PostAsJsonAsync("/api/auth/two-step/finish", new { endOtherSessions = false }), HttpStatusCode.Forbidden, "new-password");
        // The organization's rules apply (the current password is the most recent one), and a refusal keeps the ticket.
        Assert.Contains("You used this password recently.", await Bad(await NewPasswordAsync(c, AdminPassword)));

        await Ok(await NewPasswordAsync(c, "Renewed0ne!x"));

        await Ok(await c.GetAsync("/api/auth/me"));
        Assert.NotEqual(hash, await HashAsync(org.AdminId));
        Assert.Equal(1, await ActiveSessionsAsync(org.AdminId)); // every other device signed out, as renewing does
        Assert.Contains(await EventsAsync(org.AdminId), e => e.Action == "PasswordRenewed");
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(fx.Client(), org.AdminEmail)).StatusCode);
        await Refused(await PasswordAsync(fx.Client(), org.AdminEmail, "Renewed0ne!x"), HttpStatusCode.Forbidden, "two-step");
    }

    [SkippableFact]
    public async Task Password_only_cannot_change_a_two_step_persons_password()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await TwoStepOnAsync(org.Admin); // org.Admin: a device still signed in
        // An administrator reset the password (R72: only a password that has to be renewed leads to the new-password step).
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.MustChangePassword, true)));
        var before = await DbAsync(fx, db => db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.Id == org.AdminId)
            .Select(u => new { u.PasswordHash, u.SecurityStamp, u.PasswordChangedAt }).SingleAsync());
        var sessions = await ActiveSessionsAsync(org.AdminId);
        var c = fx.Client();

        var renew = await c.PostAsJsonAsync("/api/auth/renew-password", new { email = org.AdminEmail, password = AdminPassword, newPassword = "Hijacked0ne!x", rememberMe = false });

        await Refused(renew, HttpStatusCode.Forbidden, "two-step");
        var after = await DbAsync(fx, db => db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.Id == org.AdminId)
            .Select(u => new { u.PasswordHash, u.SecurityStamp, u.PasswordChangedAt }).SingleAsync());
        Assert.Equal(before, after); // the new password was dropped
        Assert.Equal(sessions, await ActiveSessionsAsync(org.AdminId));
        await Ok(await org.Admin.GetAsync("/api/auth/me"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(fx.Client(), org.AdminEmail, "Hijacked0ne!x")).StatusCode); // counted: 1
        Assert.DoesNotContain(await EventsAsync(org.AdminId), e => e.Action == "PasswordRenewed");
        // A wrong old password on the renewal form is counted, as at sign-in.
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsJsonAsync("/api/auth/renew-password",
            new { email = org.AdminEmail, password = "Not-the-one-1", newPassword = "Hijacked0ne!x", rememberMe = false })).StatusCode);
        Assert.Equal(2, (await StateAsync(org.AdminId)).Failed);
        // With the code, the person chooses the new password on the ticket's last step.
        await Refused(await CodeAsync(c, Authenticator.Code(secret, 1)), HttpStatusCode.Forbidden, "new-password");
        Assert.Equal(before.PasswordHash, await HashAsync(org.AdminId));
    }

    [SkippableFact]
    public async Task Admin_reset_password_forces_renewal()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await TwoStepOnAsync(org.Admin);
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.MustChangePassword, true)));
        var c = fx.Client();

        await Refused(await PasswordAsync(c, org.AdminEmail), HttpStatusCode.Forbidden, "two-step");
        var asked = await Refused(await CodeAsync(c, Authenticator.Code(secret, 1)), HttpStatusCode.Forbidden, "new-password");
        Assert.Equal("An administrator reset your password. Choose a new one.", asked.GetProperty("title").GetString());
        Assert.True(await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).Select(u => u.MustChangePassword).SingleAsync()));

        await Ok(await NewPasswordAsync(c, "Renewed0ne!x"));

        await Ok(await c.GetAsync("/api/auth/me"));
        Assert.False(await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).Select(u => u.MustChangePassword).SingleAsync()));
        await Refused(await PasswordAsync(fx.Client(), org.AdminEmail, "Renewed0ne!x"), HttpStatusCode.Forbidden, "two-step"); // the code only, now
    }

    [SkippableFact]
    public async Task Admin_reset_without_two_step_renews_as_before()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var person = await UserAsync(fx, org.Admin, "Technician");
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == person.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.MustChangePassword, true)));
        var c = fx.Client();

        var login = await PasswordAsync(c, person.Email, Password);

        var body = await Refused(login, HttpStatusCode.Forbidden, "password-reset-by-admin");
        Assert.Equal("An administrator reset your password. Choose a new one.", body.GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        await Ok(await c.PostAsJsonAsync("/api/auth/renew-password", new { email = person.Email, password = Password, newPassword = "Renewed0ne!x", rememberMe = false }));
        await Ok(await c.GetAsync("/api/auth/me"));
        Assert.False(await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == person.Id).Select(u => u.MustChangePassword).SingleAsync()));
        await Ok(await PasswordAsync(fx.Client(), person.Email, "Renewed0ne!x"));
    }

    /// <summary>A passkey for the person, as Task 8's registration will store it (Identity's own passkeys table); two-step isn't marked on.</summary>
    private async Task AddPasskeyAsync(Guid userId)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<FourC.Cmms.Core.Identity.AppUser>>();
        var user = (await users.FindByIdAsync(userId.ToString()))!;
        var added = await users.AddOrUpdatePasskeyAsync(user, new Microsoft.AspNetCore.Identity.UserPasskeyInfo(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(16), System.Security.Cryptography.RandomNumberGenerator.GetBytes(77),
            DateTimeOffset.UtcNow, 0, ["internal"], true, false, false, [], []));
        Assert.True(added.Succeeded, string.Join("; ", added.Errors.Select(e => e.Code)));
    }

    private HttpClient Phone()
    {
        var phone = fx.Client();
        phone.DefaultRequestHeaders.UserAgent.ParseAdd(AndroidUa);
        return phone;
    }

    [SkippableFact]
    public async Task Passkey_only_person_gets_no_setup_from_the_password()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await AddPasskeyAsync(org.AdminId); // the passkey row alone: no authenticator, no recovery codes, two-step not marked on
        var phone = Phone();

        // R29: in the Android app (no passkeys there) the password alone gets no setup and no ticket.
        var login = await PasswordAsync(phone, org.AdminEmail);

        var body = await Refused(login, HttpStatusCode.Forbidden, "two-step-unavailable");
        Assert.Equal("Sign in on the web with your passkey, or use a recovery code.", body.GetProperty("title").GetString());
        Assert.False(SetsCookie(login, Ticket));
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.PostAsync("/api/auth/two-step/setup/start", null)).StatusCode);
        // Not on the web either: the passkey comes first, and its unverified ticket can't open the setup.
        var web = await PasswordAsync(fx.Client(), org.AdminEmail);
        var asked = await Refused(web, HttpStatusCode.Forbidden, "two-step");
        Assert.Equal(["passkey"], asked.GetProperty("methods").EnumerateArray().Select(m => m.GetString()!).ToArray());
        var ticket = OperatorAuthTests.CookieValue(web, Ticket);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Raw(fx, ticket).PostAsync("/api/auth/two-step/setup/start", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Raw(fx, ticket).PostAsJsonAsync("/api/auth/two-step/finish", new { endOtherSessions = false })).StatusCode);
        Assert.Null(await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).Select(u => u.ProtectedTotpSecret).SingleAsync()));
        // An Arabic phone hears it in Arabic.
        var arabic = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = JsonContent.Create(new { email = org.AdminEmail, password = AdminPassword }) };
        arabic.Headers.Add("Accept-Language", "ar");
        var ar = await Refused(await Phone().SendAsync(arabic), HttpStatusCode.Forbidden, "two-step-unavailable");
        Assert.Equal("سجّل الدخول على الويب بمفتاح المرور، أو استخدم رمز استرداد.", ar.GetProperty("title").GetString());
    }

    [SkippableFact]
    public async Task Required_person_with_a_passkey_passes_it_before_setup()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await org.Admin.PutAsJsonAsync("/api/settings/security/two-step", new { requireFor = new[] { "administrators" } }));
        await AddPasskeyAsync(org.AdminId);
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(x => x.SetProperty(u => u.TwoStepEnabledAt, DateTimeOffset.UtcNow)));

        // Required, no authenticator, but a passkey: that comes first (two-step, not setup) on the web; nothing usable on the phone.
        var web = await PasswordAsync(fx.Client(), org.AdminEmail);
        var asked = await Refused(web, HttpStatusCode.Forbidden, "two-step");
        Assert.Equal(["passkey"], asked.GetProperty("methods").EnumerateArray().Select(m => m.GetString()!).ToArray());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Raw(fx, OperatorAuthTests.CookieValue(web, Ticket)).PostAsync("/api/auth/two-step/setup/start", null)).StatusCode);
        await Refused(await PasswordAsync(Phone(), org.AdminEmail), HttpStatusCode.Forbidden, "two-step-unavailable");

        // With recovery codes too (until Task 8's passkey step exists): one of them is the second step, then the setup on the verified ticket.
        var (codes, hashes) = RecoveryCodes.New(fx.RecoveryKey);
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(x => x.SetProperty(u => u.RecoveryCodeHashes, hashes)));
        var c = fx.Client();
        var both = await Refused(await PasswordAsync(c, org.AdminEmail), HttpStatusCode.Forbidden, "two-step");
        Assert.Equal(["recovery", "passkey"], both.GetProperty("methods").EnumerateArray().Select(m => m.GetString()!).ToArray());
        await Refused(await CodeAsync(c, recoveryCode: codes[0]), HttpStatusCode.Forbidden, "two-step-setup");
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        await Refused(await c.PostAsJsonAsync("/api/auth/two-step/finish", new { endOtherSessions = false }), HttpStatusCode.Forbidden, "two-step-setup"); // no skipping it
        var start = await Ok(await c.PostAsync("/api/auth/two-step/setup/start", null));
        var secret = start.GetProperty("secret").GetString()!;
        await Ok(await c.PostAsJsonAsync("/api/auth/two-step/setup/confirm", new { setupToken = start.GetProperty("setupToken").GetString(), code = Authenticator.Code(secret) }));
        await Ok(await c.PostAsJsonAsync("/api/auth/two-step/finish", new { endOtherSessions = false }));
        await Ok(await c.GetAsync("/api/auth/me"));
    }

    [SkippableFact]
    public async Task Setup_comes_before_the_new_password()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await org.Admin.PutAsJsonAsync("/api/settings/security/two-step", new { requireFor = new[] { "administrators" } }));
        // Required, no authenticator, but a second step (recovery codes; Task 8: a passkey).
        var (codes, hashes) = RecoveryCodes.New(fx.RecoveryKey);
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId)
            .ExecuteUpdateAsync(x => x.SetProperty(u => u.RecoveryCodeHashes, hashes).SetProperty(u => u.TwoStepEnabledAt, DateTimeOffset.UtcNow)));
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.MustChangePassword, true))); // a renewal is due (R72)
        var hash = await HashAsync(org.AdminId);
        var c = fx.Client();
        await Refused(await c.PostAsJsonAsync("/api/auth/renew-password", new { email = org.AdminEmail, password = AdminPassword, newPassword = "Dropped0ne!x", rememberMe = false }),
            HttpStatusCode.Forbidden, "two-step");
        await Refused(await CodeAsync(c, recoveryCode: codes[0]), HttpStatusCode.Forbidden, "two-step-setup"); // verified, setup and new password pending

        // The new password can't skip the setup: nothing saved, no session.
        await Refused(await NewPasswordAsync(c, "Renewed0ne!x"), HttpStatusCode.Forbidden, "two-step-setup");
        Assert.Equal(hash, await HashAsync(org.AdminId));
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);

        // Setup first, then the new password, then the session.
        var start = await Ok(await c.PostAsync("/api/auth/two-step/setup/start", null));
        var secret = start.GetProperty("secret").GetString()!;
        await Ok(await c.PostAsJsonAsync("/api/auth/two-step/setup/confirm", new { setupToken = start.GetProperty("setupToken").GetString(), code = Authenticator.Code(secret) }));
        await Refused(await c.PostAsJsonAsync("/api/auth/two-step/finish", new { endOtherSessions = false }), HttpStatusCode.Forbidden, "new-password");
        await Ok(await NewPasswordAsync(c, "Renewed0ne!x"));
        Assert.NotEqual(hash, await HashAsync(org.AdminId));
        await Ok(await c.GetAsync("/api/auth/me"));
    }

    [SkippableFact]
    public async Task Setup_at_sign_in_has_15_minutes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await org.Admin.PutAsJsonAsync("/api/settings/security/two-step", new { requireFor = new[] { "administrators" } }));
        var c = fx.Client();
        await Refused(await PasswordAsync(c, org.AdminEmail), HttpStatusCode.Forbidden, "two-step-setup");

        var start = await c.PostAsync("/api/auth/two-step/setup/start", null);

        var setup = await Ok(start);
        var secret = setup.GetProperty("secret").GetString()!;
        var token = setup.GetProperty("setupToken").GetString()!;
        // R28: the ticket comes back good for 15 minutes from the start of the setup.
        var format = fx.Factory!.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(SignInGate.PendingScheme).TicketDataFormat;
        var issued = format.Unprotect(OperatorAuthTests.CookieValue(start, Ticket))!;
        Assert.InRange(issued.Properties.ExpiresUtc!.Value, DateTimeOffset.UtcNow.AddMinutes(14), DateTimeOffset.UtcNow.AddMinutes(16));
        // The person last signed in an hour ago, so the tickets below are refused or accepted for their time alone.
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(x => x.SetProperty(u => u.LastLoginAt, DateTimeOffset.UtcNow.AddHours(-1))));
        string StartedAgo(int minutes, int afterPassword = 1)
        {
            var startedAt = DateTimeOffset.UtcNow.AddMinutes(-minutes);
            var passwordAt = startedAt.AddMinutes(-afterPassword);
            var claims = issued.Principal.Claims.Select(cl => new Claim(cl.Type,
                cl.Type == SignInGate.PasswordAtClaim ? passwordAt.UtcTicks.ToString(CultureInfo.InvariantCulture)
                : cl.Type == SignInGate.SetupStartedClaim ? startedAt.UtcTicks.ToString(CultureInfo.InvariantCulture) : cl.Value));
            return format.Protect(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, SignInGate.PendingScheme)),
                new AuthenticationProperties { IssuedUtc = startedAt, ExpiresUtc = startedAt + SignInGate.SetupTicketLife }, SignInGate.PendingScheme));
        }
        Assert.Contains(issued.Principal.Claims, cl => cl.Type == SignInGate.SetupStartedClaim);
        // Starting again (a new secret) doesn't move the deadline: no new ticket, the first one still holds.
        var again = await c.PostAsync("/api/auth/two-step/setup/start", null);
        await Ok(again);
        Assert.False(SetsCookie(again, Ticket));
        // A setup can only start within the password's own 5 minutes: a ticket claiming one started 6 minutes after it is refused.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Raw(fx, StartedAgo(2, afterPassword: 6)).PostAsync("/api/auth/two-step/setup/start", null)).StatusCode);

        // Started 16 minutes ago: refused (and nothing saved).
        Assert.Equal(HttpStatusCode.Unauthorized, (await Raw(fx, StartedAgo(16)).PostAsJsonAsync("/api/auth/two-step/setup/confirm", new { setupToken = token, code = Authenticator.Code(secret) })).StatusCode);
        Assert.Null(await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).Select(u => u.ProtectedTotpSecret).SingleAsync()));
        // Started 12 minutes ago (the password 13): still confirms, and the ticket it gives back finishes the sign-in.
        var confirmed = await Raw(fx, StartedAgo(12)).PostAsJsonAsync("/api/auth/two-step/setup/confirm", new { setupToken = token, code = Authenticator.Code(secret) });
        Assert.Equal(10, (await Ok(confirmed)).GetProperty("recoveryCodes").GetArrayLength());
        await Ok(await Raw(fx, OperatorAuthTests.CookieValue(confirmed, Ticket)).PostAsJsonAsync("/api/auth/two-step/finish", new { endOtherSessions = false }));
    }

    [SkippableFact]
    public async Task Phone_sign_in_same_rule()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await TwoStepOnAsync(org.Admin);
        var phone = fx.Client();
        phone.DefaultRequestHeaders.UserAgent.ParseAdd(AndroidUa);

        var body = await Refused(await PasswordAsync(phone, org.AdminEmail, remember: true, technician: true), HttpStatusCode.Forbidden, "two-step");
        var done = await CodeAsync(phone, Authenticator.Code(secret, 1));

        var methods = body.GetProperty("methods").EnumerateArray().Select(m => m.GetString()!).ToArray();
        Assert.Equal(["authenticator", "recovery"], methods);
        Assert.DoesNotContain("passkey", methods);
        await Ok(done);
        var cookie = done.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith("cmms.auth=", StringComparison.Ordinal));
        var expires = DateTimeOffset.Parse(cookie.Split(';').Select(p => p.Trim()).Single(p => p.StartsWith("expires=", StringComparison.OrdinalIgnoreCase))["expires=".Length..], CultureInfo.InvariantCulture);
        Assert.True(expires >= DateTimeOffset.UtcNow.AddDays(29));
        var session = await DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().AsNoTracking().Where(s => s.UserId == org.AdminId).OrderByDescending(s => s.CreatedAt).FirstAsync());
        Assert.Equal("Android app 0.30.0", session.DeviceName);
        Assert.True(session.ExpiresAt >= DateTimeOffset.UtcNow.AddDays(30));
        await Ok(await phone.GetAsync("/api/auth/me"));
    }

    [SkippableFact]
    public async Task Another_organizations_cookie_in_the_browser_changes_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var other = await OrgAsync(fx, emailOn: false); // this browser is signed in to another organization
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await TwoStepOnAsync(org.Admin);
        var c = other.Admin;

        await Refused(await PasswordAsync(c, org.AdminEmail), HttpStatusCode.Forbidden, "two-step");
        Assert.Contains(WrongCodeText, await Bad(await CodeAsync(c, WrongCode(secret))));
        await Ok(await CodeAsync(c, Authenticator.Code(secret, 1)));

        var me = await Ok(await c.GetAsync("/api/auth/me"));
        Assert.Equal(org.AdminId, me.GetProperty("user").GetProperty("id").GetGuid());
        // Everything about this sign-in is filed under the person's own organization.
        var events = (await EventsAsync(org.AdminId)).Where(e => e.Action is "TwoStepFailed" or "SignedIn").ToList();
        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.Equal(org.Tenant, e.TenantId));
    }

    [SkippableFact]
    public async Task Read_only_organization_signs_in_with_two_step()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, codes) = await TwoStepOnAsync(org.Admin);
        await DbAsync(fx, async db =>
        {
            (await db.Tenants.FirstAsync(t => t.Id == org.Tenant)).EndsOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2);
            return await db.SaveChangesAsync();
        });
        using (var scope = fx.Factory!.Services.CreateScope())
            Assert.Equal(SubscriptionState.ReadOnly, await Subscriptions.ApplyAsync(scope.ServiceProvider, org.Tenant, DateTimeOffset.UtcNow, "CMX", null, CancellationToken.None));
        var c = fx.Client();
        var d = fx.Client();

        await Refused(await PasswordAsync(c, org.AdminEmail), HttpStatusCode.Forbidden, "two-step");
        await Ok(await CodeAsync(c, Authenticator.Code(secret, 1)));
        await Refused(await PasswordAsync(d, org.AdminEmail), HttpStatusCode.Forbidden, "two-step");
        await Ok(await CodeAsync(d, recoveryCode: codes[0]));

        await Ok(await c.GetAsync("/api/auth/me"));
        await Ok(await d.GetAsync("/api/auth/me"));
    }
}
