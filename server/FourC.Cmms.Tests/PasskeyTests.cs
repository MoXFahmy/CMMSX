using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// Passkeys on the web (0.30.0, design §6.2–§6.4): people add, rename and remove their own passkeys; signing in with one, after typing the
/// e-mail, is a second step of its own; nothing tells a stranger whether an address has an account; failures count toward the lockout.
/// The browser and the authenticator are played by <see cref="SoftPasskey"/>.
/// </summary>
public class PasskeyTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Mine = "/api/auth/me/passkeys";
    private const string AdminPassword = "Passw0rd!x";
    private const string StateCookie = "cmx.passkey";
    private const string Didnt = "That passkey didn't work.";

    private static async Task<JsonElement> AddAsync(HttpClient c, SoftPasskey key, string name = "MacBook Touch ID")
    {
        var options = await Ok(await c.PostAsync($"{Mine}/options", null));
        return await Ok(await c.PostAsJsonAsync(Mine, new { credentialJson = key.Create(options), name }));
    }

    private static async Task<JsonElement> OptionsAsync(HttpClient c, string email) =>
        await Ok(await c.PostAsJsonAsync("/api/auth/passkey/options", new { email }));

    private static async Task<HttpResponseMessage> PasskeySignInAsync(HttpClient c, string email, SoftPasskey key, bool remember = false, string? origin = null)
    {
        var options = await OptionsAsync(c, email);
        return await c.PostAsJsonAsync("/api/auth/passkey", new { credentialJson = key.Get(options, origin), rememberMe = remember });
    }

    private static async Task<JsonElement> Refused(HttpResponseMessage r, HttpStatusCode status, string? code = null)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode}: {body}");
        var json = JsonDocument.Parse(body).RootElement.Clone();
        if (code is not null) Assert.Equal(code, json.GetProperty("code").GetString());
        return json;
    }

    private static async Task<(string Secret, string[] Codes)> TwoStepOnAsync(HttpClient signedIn)
    {
        var start = await Ok(await signedIn.PostAsync("/api/auth/me/two-step/authenticator/start", null));
        var secret = start.GetProperty("secret").GetString()!;
        var done = await Ok(await signedIn.PostAsJsonAsync("/api/auth/me/two-step/authenticator/confirm",
            new { setupToken = start.GetProperty("setupToken").GetString(), code = Authenticator.Code(secret, -1) }));
        return (secret, [.. done.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!)]);
    }

    private Task<List<FourC.Cmms.Core.Auditing.AuditEntry>> EventsAsync(Guid userId) =>
        DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.EntityType == "AppUser" && a.EntityId == userId).ToListAsync());

    private Task<FourC.Cmms.Core.Identity.AppUser> UserRowAsync(Guid userId) =>
        DbAsync(fx, db => db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == userId));

    private Task<int> PasskeyCountAsync(Guid userId) => DbAsync(fx, db => db.Set<IdentityUserPasskey<Guid>>().CountAsync(p => p.UserId == userId));

    private static bool SetsCookie(HttpResponseMessage r, string name) =>
        r.Headers.TryGetValues("Set-Cookie", out var values) && values.Any(v => v.StartsWith(name + "=", StringComparison.Ordinal) && !v.StartsWith(name + "=;", StringComparison.Ordinal));

    [SkippableFact]
    public async Task Register_then_sign_in()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        using var key = new SoftPasskey();

        var added = await AddAsync(org.Admin, key, "  MacBook Touch ID ");

        Assert.Equal(key.Id, added.GetProperty("id").GetString());
        Assert.Equal("MacBook Touch ID", added.GetProperty("name").GetString());
        Assert.True(added.GetProperty("createdAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-1));
        var state = await Ok(await org.Admin.GetAsync("/api/auth/me/two-step"));
        Assert.True(state.GetProperty("enabled").GetBoolean()); // a passkey is two-step on its own (§6.2)
        var listed = Assert.Single(state.GetProperty("passkeys").EnumerateArray());
        Assert.Equal((key.Id, "MacBook Touch ID"), (listed.GetProperty("id").GetString(), listed.GetProperty("name").GetString()));
        // The person hears about it (a system e-mail, whatever the organization's e-mail setting).
        Assert.Contains(await RowsAsync(fx, org.AdminEmail), e => e.EventKey == TwoStepUser.EventKey(TwoStepNotice.PasskeyAdded));

        var c = fx.Client();
        var signIn = await PasskeySignInAsync(c, org.AdminEmail, key, remember: true);

        await Ok(signIn);
        Assert.True(SetsCookie(signIn, "cmms.auth"));
        Assert.False(SetsCookie(signIn, StateCookie)); // the passkey's challenge is used up
        var me = await Ok(await c.GetAsync("/api/auth/me"));
        Assert.Equal(org.AdminId, me.GetProperty("user").GetProperty("id").GetGuid());
        var events = await EventsAsync(org.AdminId);
        Assert.Contains(events, e => e.Action == "PasskeyAdded");
        Assert.Contains(events, e => e.Action == "SignedInWithPasskey");
        // The activity never carries credential material: no id, no key.
        Assert.DoesNotContain(events, e => (e.Changes ?? "").Contains(key.Id, StringComparison.Ordinal));
        // The sign count is kept, so a cloned key shows itself.
        var stored = await DbAsync(fx, db => db.Set<IdentityUserPasskey<Guid>>().AsNoTracking().SingleAsync(p => p.UserId == org.AdminId));
        Assert.Equal(1u, stored.Data.SignCount);
        Assert.Equal("MacBook Touch ID", stored.Data.Name);
    }

    [SkippableFact]
    public async Task Passkey_sign_in_skips_the_code_step()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TwoStepOnAsync(org.Admin);
        using var key = new SoftPasskey();
        await AddAsync(org.Admin, key);
        // With the password, the person is asked for a second step, the passkey among them.
        var password = await fx.Client().PostAsJsonAsync("/api/auth/login", new { email = org.AdminEmail, password = AdminPassword, rememberMe = false });
        var methods = (await Refused(password, HttpStatusCode.Forbidden, "two-step")).GetProperty("methods").EnumerateArray().Select(m => m.GetString()).ToList();
        Assert.Contains("passkey", methods);

        var c = fx.Client();
        var signIn = await PasskeySignInAsync(c, org.AdminEmail, key);

        await Ok(signIn);
        Assert.False(SetsCookie(signIn, SignInGate.CookieName)); // no ticket: nothing left to pass
        await Ok(await c.GetAsync("/api/auth/me"));
    }

    [SkippableFact]
    public async Task Wrong_origin_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        using var key = new SoftPasskey();
        await AddAsync(org.Admin, key);
        var c = fx.Client();

        var phished = await PasskeySignInAsync(c, org.AdminEmail, key, origin: "https://cmms-test.example");

        Assert.Equal(Didnt, (await Refused(phished, HttpStatusCode.Unauthorized)).GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(1, (await UserRowAsync(org.AdminId)).AccessFailedCount); // a failed passkey counts like a wrong password
        Assert.Contains(await EventsAsync(org.AdminId), e => e.Action == "SignInFailed");
        // Adding one from another page is refused too.
        using var other = new SoftPasskey { Origin = "https://cmms-test.example" };
        var options = await Ok(await org.Admin.PostAsync($"{Mine}/options", null));
        await Bad(await org.Admin.PostAsJsonAsync(Mine, new { credentialJson = other.Create(options), name = "Phished" }));
        Assert.Equal(1, await PasskeyCountAsync(org.AdminId));

        // From its own page it works, and the count starts again.
        await Ok(await PasskeySignInAsync(c, org.AdminEmail, key));
        Assert.Equal(0, (await UserRowAsync(org.AdminId)).AccessFailedCount);
    }

    [SkippableFact]
    public async Task Unknown_email_reveals_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var noPasskey = await UserAsync(fx, org.Admin, "Technician");
        var inactive = await UserAsync(fx, org.Admin, "Technician");
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == inactive.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
        using var key = new SoftPasskey();
        await AddAsync(org.Admin, key);

        var known = await fx.Client().PostAsJsonAsync("/api/auth/passkey/options", new { email = noPasskey.Email });
        var unknown = await fx.Client().PostAsJsonAsync("/api/auth/passkey/options", new { email = Addr("nobody") });
        var gone = await fx.Client().PostAsJsonAsync("/api/auth/passkey/options", new { email = inactive.Email });

        static string Shape(JsonElement e) => string.Join(",", e.EnumerateObject().Select(p => $"{p.Name}:{p.Value.ValueKind}").Order());
        var a = await Ok(known);
        foreach (var r in new[] { unknown, gone })
        {
            var b = await Ok(r);
            Assert.Equal(Shape(a), Shape(b));
            Assert.Empty(b.GetProperty("allowCredentials").EnumerateArray()); // discoverable credentials: no list to give anything away
            Assert.Equal(a.GetProperty("rpId").GetString(), b.GetProperty("rpId").GetString());
            Assert.Equal(a.GetProperty("userVerification").GetString(), b.GetProperty("userVerification").GetString());
            Assert.Equal(a.GetProperty("timeout").GetInt32(), b.GetProperty("timeout").GetInt32());
            Assert.Equal(SetsCookie(known, StateCookie), SetsCookie(r, StateCookie));
        }
        Assert.Empty(a.GetProperty("allowCredentials").EnumerateArray());
        Assert.Equal("cmms.test", a.GetProperty("rpId").GetString());
        Assert.Equal("required", a.GetProperty("userVerification").GetString());

        // No sign-in without the person's own e-mail: someone else's passkey signs nobody in, and counts against nobody.
        var c = fx.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasskeySignInAsync(c, Addr("nobody"), key)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasskeySignInAsync(c, noPasskey.Email, key)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(0, (await UserRowAsync(org.AdminId)).AccessFailedCount);
    }

    [SkippableFact]
    public async Task Expired_password_asks_for_a_new_one_without_the_old()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        using var key = new SoftPasskey();
        await AddAsync(org.Admin, key);
        await Ok(await PasswordRuleTests.SetSecurity(org.Admin, expiry: 30));
        var long_ago = DateTimeOffset.UtcNow.AddDays(-31);
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.PasswordChangedAt, long_ago)));
        var c = fx.Client();

        var asked = await Refused(await PasskeySignInAsync(c, org.AdminEmail, key), HttpStatusCode.Forbidden, "new-password");

        Assert.Equal("Your password has expired. Choose a new one.", asked.GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        // The new password needs no old one: the passkey proved the person. The organization's rules still apply.
        Assert.Contains("You used this password recently.", await Bad(await c.PostAsJsonAsync("/api/auth/two-step/new-password", new { password = AdminPassword })));
        await Ok(await c.PostAsJsonAsync("/api/auth/two-step/new-password", new { password = "Renewed0ne!x" }));

        await Ok(await c.GetAsync("/api/auth/me"));
        Assert.True((await UserRowAsync(org.AdminId)).PasswordChangedAt > DateTimeOffset.UtcNow.AddMinutes(-1));
        // The new password is the one now (the passkey still being the person's second step).
        await Refused(await fx.Client().PostAsJsonAsync("/api/auth/login", new { email = org.AdminEmail, password = "Renewed0ne!x", rememberMe = false }),
            HttpStatusCode.Forbidden, "two-step");
        // An administrator's reset is answered the same way.
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.MustChangePassword, true)));
        var reset = await Refused(await PasskeySignInAsync(fx.Client(), org.AdminEmail, key), HttpStatusCode.Forbidden, "new-password");
        Assert.Equal("An administrator reset your password. Choose a new one.", reset.GetProperty("title").GetString());
    }

    [SkippableFact]
    public async Task Suspended_organization_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        using var key = new SoftPasskey();
        await AddAsync(org.Admin, key);
        await DbAsync(fx, async db => { (await db.Tenants.IgnoreQueryFilters().FirstAsync(t => t.Id == org.Tenant)).State = SubscriptionState.Suspended; await db.SaveChangesAsync(); return 0; });
        var c = fx.Client();

        await Refused(await PasskeySignInAsync(c, org.AdminEmail, key), HttpStatusCode.Forbidden, "subscription-ended");

        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        // A person switched off is refused like an unknown address.
        await DbAsync(fx, async db => { (await db.Tenants.IgnoreQueryFilters().FirstAsync(t => t.Id == org.Tenant)).State = SubscriptionState.Active; await db.SaveChangesAsync(); return 0; });
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasskeySignInAsync(c, org.AdminEmail, key)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
    }

    [SkippableFact]
    public async Task Removing_a_passkey_stops_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        using var key = new SoftPasskey();
        var id = (await AddAsync(org.Admin, key)).GetProperty("id").GetString()!;
        Assert.NotNull((await UserRowAsync(org.AdminId)).TwoStepEnabledAt);

        await Ok(await org.Admin.DeleteAsync($"{Mine}/{id}"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await PasskeySignInAsync(fx.Client(), org.AdminEmail, key)).StatusCode);
        Assert.Equal(0, await PasskeyCountAsync(org.AdminId));
        // R30: it was the person's only second step, so two-step is off again (never "on" with nothing to use).
        Assert.Null((await UserRowAsync(org.AdminId)).TwoStepEnabledAt);
        var state = await Ok(await org.Admin.GetAsync("/api/auth/me/two-step"));
        Assert.False(state.GetProperty("enabled").GetBoolean());
        Assert.Empty(state.GetProperty("passkeys").EnumerateArray());
        var events = await EventsAsync(org.AdminId);
        Assert.Contains(events, e => e.Action == "PasskeyRemoved");
        Assert.Contains(events, e => e.Action == "TwoStepDisabled");
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.DeleteAsync($"{Mine}/{id}")).StatusCode);
        // The password alone signs in again.
        await Ok(await fx.Client().PostAsJsonAsync("/api/auth/login", new { email = org.AdminEmail, password = AdminPassword, rememberMe = false }));
    }

    [SkippableFact]
    public async Task Removing_a_passkey_keeps_two_step_while_another_method_is_left()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TwoStepOnAsync(org.Admin);
        using var first = new SoftPasskey();
        using var second = new SoftPasskey();
        var one = (await AddAsync(org.Admin, first, "Laptop")).GetProperty("id").GetString()!;
        await AddAsync(org.Admin, second, "Phone");

        await Ok(await org.Admin.DeleteAsync($"{Mine}/{one}"));

        Assert.NotNull((await UserRowAsync(org.AdminId)).TwoStepEnabledAt);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasskeySignInAsync(fx.Client(), org.AdminEmail, first)).StatusCode);
        await Ok(await PasskeySignInAsync(fx.Client(), org.AdminEmail, second));
        Assert.DoesNotContain(await EventsAsync(org.AdminId), e => e.Action == "TwoStepDisabled");
    }

    [SkippableFact]
    public async Task Turning_two_step_off_removes_passkeys()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await TwoStepOnAsync(org.Admin);
        using var key = new SoftPasskey();
        await AddAsync(org.Admin, key);

        await Ok(await org.Admin.PostAsJsonAsync("/api/auth/me/two-step/off", new { password = AdminPassword, code = Authenticator.Code(secret) }));

        Assert.Equal(0, await PasskeyCountAsync(org.AdminId));
        Assert.Null((await UserRowAsync(org.AdminId)).TwoStepEnabledAt);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasskeySignInAsync(fx.Client(), org.AdminEmail, key)).StatusCode);
        Assert.Empty((await Ok(await org.Admin.GetAsync("/api/auth/me/two-step"))).GetProperty("passkeys").EnumerateArray());
    }

    [SkippableFact]
    public async Task Names_are_1_to_60_characters_and_only_the_owner_renames()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        using var key = new SoftPasskey();
        var options = await Ok(await org.Admin.PostAsync($"{Mine}/options", null));
        await Bad(await org.Admin.PostAsJsonAsync(Mine, new { credentialJson = key.Create(options), name = "   " }));
        options = await Ok(await org.Admin.PostAsync($"{Mine}/options", null));
        await Bad(await org.Admin.PostAsJsonAsync(Mine, new { credentialJson = key.Create(options), name = new string('k', 61) }));
        Assert.Equal(0, await PasskeyCountAsync(org.AdminId));
        var id = (await AddAsync(org.Admin, key, new string('k', 60))).GetProperty("id").GetString()!;

        await Bad(await org.Admin.PutAsJsonAsync($"{Mine}/{id}", new { name = "" }));
        await Bad(await org.Admin.PutAsJsonAsync($"{Mine}/{id}", new { name = new string('x', 61) }));
        var renamed = await Ok(await org.Admin.PutAsJsonAsync($"{Mine}/{id}", new { name = "Work laptop" }));
        // Someone else's passkey is nobody's business: not found, for renaming or removing.
        var other = await UserAsync(fx, org.Admin, "Administrator");
        var theirs = await other.Client.PutAsJsonAsync($"{Mine}/{id}", new { name = "Mine now" });
        var removed = await other.Client.DeleteAsync($"{Mine}/{id}");

        Assert.Equal("Work laptop", renamed.GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        Assert.Equal("Work laptop", Assert.Single((await Ok(await org.Admin.GetAsync("/api/auth/me/two-step"))).GetProperty("passkeys").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PutAsJsonAsync($"{Mine}/not-a-passkey", new { name = "x" })).StatusCode);
    }

    [SkippableFact]
    public async Task Locked_person_is_refused_and_failures_lock()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        using var key = new SoftPasskey();
        await AddAsync(org.Admin, key);
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.AccessFailedCount, 7)));
        var c = fx.Client();

        // The eighth failure locks the person, as a wrong password or code would.
        var locking = await PasskeySignInAsync(c, org.AdminEmail, key, origin: "https://cmms-test.example");
        Assert.Equal(HttpStatusCode.TooManyRequests, locking.StatusCode);
        Assert.NotNull((await UserRowAsync(org.AdminId)).LockoutEnd);
        Assert.Contains(await EventsAsync(org.AdminId), e => e.Action == "LockedOut");

        // While locked, even the right passkey is refused, like a right code.
        var right = await PasskeySignInAsync(c, org.AdminEmail, key);

        Assert.Equal(HttpStatusCode.TooManyRequests, right.StatusCode);
        Assert.Equal(TwoStepEndpoints.LockedOut, (await Refused(right, HttpStatusCode.TooManyRequests)).GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
    }

    /// <summary>
    /// A captured answer with its cookies can't be sent again: the options are good for one sign-in, even from a passkey whose sign count
    /// stays at 0 (many platform passkeys).
    /// </summary>
    [SkippableFact]
    public async Task A_passkey_answer_works_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        using var key = new SoftPasskey(counts: false);
        await AddAsync(org.Admin, key);
        var raw = fx.Factory!.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var optionsResponse = await raw.PostAsJsonAsync("/api/auth/passkey/options", new { email = org.AdminEmail });
        var options = await Ok(optionsResponse);
        var cookies = string.Join("; ", optionsResponse.Headers.GetValues("Set-Cookie").Select(h => h.Split(';')[0]));
        var answer = JsonContent.Create(new { credentialJson = key.Get(options), rememberMe = false });
        var body = await answer.ReadAsStringAsync();

        async Task<HttpResponseMessage> SendAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/passkey") { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
            request.Headers.Add("Cookie", cookies);
            return await raw.SendAsync(request);
        }

        await Ok(await SendAsync());
        var again = await SendAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        Assert.False(SetsCookie(again, "cmms.auth"));
        Assert.Equal(0, (await UserRowAsync(org.AdminId)).AccessFailedCount); // a repeat isn't a guess
    }

    [SkippableFact]
    public async Task One_session_question_after_a_passkey_needs_no_second_ceremony()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await PasswordRuleTests.SetSecurity(org.Admin, oneSession: true));
        using var key = new SoftPasskey();
        await AddAsync(org.Admin, key); // org.Admin is the other device, still signed in
        var c = fx.Client();

        await Refused(await PasskeySignInAsync(c, org.AdminEmail, key), HttpStatusCode.Conflict, "other-session");
        await Ok(await org.Admin.GetAsync("/api/auth/me")); // asking ended nothing

        await Ok(await c.PostAsJsonAsync("/api/auth/two-step/finish", new { endOtherSessions = true }));

        await Ok(await c.GetAsync("/api/auth/me"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await org.Admin.GetAsync("/api/auth/me")).StatusCode);
    }

    [SkippableFact]
    public async Task Required_person_without_an_authenticator_sets_it_up_after_the_passkey()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        using var key = new SoftPasskey();
        await AddAsync(org.Admin, key);
        await Ok(await org.Admin.PutAsJsonAsync("/api/settings/security/two-step", new { requireFor = new[] { "administrators" } }));
        var c = fx.Client();

        // A required person must have the authenticator app (§6.2): set up on the verified ticket, no code first.
        await Refused(await PasskeySignInAsync(c, org.AdminEmail, key), HttpStatusCode.Forbidden, "two-step-setup");
        var start = await Ok(await c.PostAsync("/api/auth/two-step/setup/start", null));
        var secret = start.GetProperty("secret").GetString()!;
        await Ok(await c.PostAsJsonAsync("/api/auth/two-step/setup/confirm", new { setupToken = start.GetProperty("setupToken").GetString(), code = Authenticator.Code(secret) }));
        await Ok(await c.PostAsJsonAsync("/api/auth/two-step/finish", new { endOtherSessions = false }));

        await Ok(await c.GetAsync("/api/auth/me"));
    }

    /// <summary>R26: a setup token taken before a passkey was added (two-step was off, so no proof was asked) stops working.</summary>
    [SkippableFact]
    public async Task Adding_a_passkey_ends_earlier_setup_tokens()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var early = await Ok(await org.Admin.PostAsync("/api/auth/me/two-step/authenticator/start", null));
        using var key = new SoftPasskey();
        await AddAsync(org.Admin, key);

        var late = await org.Admin.PostAsJsonAsync("/api/auth/me/two-step/authenticator/confirm",
            new { setupToken = early.GetProperty("setupToken").GetString(), code = Authenticator.Code(early.GetProperty("secret").GetString()!) });

        Assert.Contains("expired", await Bad(late));
        Assert.Null((await UserRowAsync(org.AdminId)).ProtectedTotpSecret);
    }

    /// <summary>R26, the other way: a person replacing their authenticator who removes a passkey meanwhile starts the replacement again.</summary>
    [SkippableFact]
    public async Task Removing_a_passkey_ends_earlier_setup_tokens()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await TwoStepOnAsync(org.Admin);
        using var key = new SoftPasskey();
        await AddAsync(org.Admin, key);
        var during = await Ok(await org.Admin.PostAsJsonAsync("/api/auth/me/two-step/authenticator/start", new { code = Authenticator.Code(secret) }));
        await Ok(await org.Admin.DeleteAsync($"{Mine}/{key.Id}"));

        var after = await org.Admin.PostAsJsonAsync("/api/auth/me/two-step/authenticator/confirm",
            new { setupToken = during.GetProperty("setupToken").GetString(), code = Authenticator.Code(during.GetProperty("secret").GetString()!) });

        Assert.Contains("expired", await Bad(after));
    }
}
