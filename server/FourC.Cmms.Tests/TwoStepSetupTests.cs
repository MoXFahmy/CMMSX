using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>What the tests need to play the authenticator app.</summary>
internal static class Authenticator
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static byte[] Decode(string base32)
    {
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in base32)
        {
            buffer = (buffer << 5) | Alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8) { bits -= 8; bytes.Add((byte)((buffer >> bits) & 0xFF)); buffer &= (1 << bits) - 1; }
        }
        return [.. bytes];
    }

    /// <summary>The code the phone shows <paramref name="steps"/> 30-second steps from now (a code is never accepted twice, so a test asks for the next one).</summary>
    /// <summary>How much of the current step must be left before a code from an earlier step is made.</summary>
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(8);

    /// <summary>
    /// The code the authenticator shows <paramref name="steps"/> steps from now. A code is made before the request is sent and checked a moment
    /// later. For this step or a later one a new step beginning in between does no harm (the server still takes it), but a code from an earlier
    /// step would then be two steps old and refused. So for those, when the current step is in its last seconds, this first waits for the next
    /// step, and the server checks the code in the same step it was made in.
    /// </summary>
    public static string Code(string base32, int steps = 0)
    {
        if (steps < 0)
        {
            var period = TimeSpan.FromSeconds(Totp.PeriodSeconds);
            var left = period - TimeSpan.FromMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % (long)period.TotalMilliseconds);
            if (left < Margin) Thread.Sleep(left + TimeSpan.FromMilliseconds(100));
        }
        return Totp.Compute(Decode(base32), DateTimeOffset.UtcNow.ToUnixTimeSeconds() + steps * Totp.PeriodSeconds);
    }
}

/// <summary>Setting up two-step sign-in for yourself, making new recovery codes and turning it off (0.30.0).</summary>
public class TwoStepSetupTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Base = "/api/auth/me/two-step";

    private static async Task<(string Token, string Secret, string Uri)> StartAsync(HttpClient c, string? code = null)
    {
        var r = await Ok(code is null ? await c.PostAsync($"{Base}/authenticator/start", null) : await c.PostAsJsonAsync($"{Base}/authenticator/start", new { code }));
        return (r.GetProperty("setupToken").GetString()!, r.GetProperty("secret").GetString()!, r.GetProperty("uri").GetString()!);
    }

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient c, string token, string code) =>
        c.PostAsJsonAsync($"{Base}/authenticator/confirm", new { setupToken = token, code });

    /// <summary>Sets two-step up with the code from a step ago, leaving the next two steps free for later calls.</summary>
    private static async Task<(string Secret, string[]? Codes)> SetUpAsync(HttpClient c)
    {
        var (token, secret, _) = await StartAsync(c);
        var done = await Ok(await ConfirmAsync(c, token, Authenticator.Code(secret, -1)));
        var codes = done.GetProperty("recoveryCodes");
        return (secret, codes.ValueKind == System.Text.Json.JsonValueKind.Null ? null : codes.EnumerateArray().Select(x => x.GetString()!).ToArray());
    }

    private static Task SetRequiredAsync(HttpClient admin, params string[] groups) =>
        admin.PutAsJsonAsync("/api/settings/security/two-step", new { requireFor = groups });

    [SkippableFact]
    public async Task Setup_needs_a_working_code()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (token, secret, _) = await StartAsync(org.Admin);

        var wrong = await ConfirmAsync(org.Admin, token, Authenticator.Code(secret, 20));

        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("That code didn't work", await Bad(wrong));
        var state = await Ok(await org.Admin.GetAsync(Base));
        Assert.False(state.GetProperty("enabled").GetBoolean());
        Assert.False(state.GetProperty("authenticator").GetBoolean());
        Assert.Null(await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).Select(u => u.ProtectedTotpSecret).SingleAsync()));
    }

    [SkippableFact]
    public async Task Setup_gives_ten_codes_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);

        var (secret, first) = await SetUpAsync(org.Admin);

        Assert.NotNull(first);
        Assert.Equal(10, first!.Length);
        Assert.All(first, c => Assert.Matches(new Regex("^[A-Z0-9]{4}-[A-Z0-9]{4}$"), c));
        Assert.Equal(10, first.Distinct().Count());
        var state = await Ok(await org.Admin.GetAsync(Base));
        Assert.True(state.GetProperty("enabled").GetBoolean());
        Assert.True(state.GetProperty("authenticator").GetBoolean());
        Assert.Equal(10, state.GetProperty("recoveryCodesLeft").GetInt32());
        Assert.Empty(state.GetProperty("passkeys").EnumerateArray());

        // Setting the authenticator up again (a new phone) keeps the codes: they aren't shown a second time.
        var (token, again, _) = await StartAsync(org.Admin, Authenticator.Code(secret));
        var second = await Ok(await ConfirmAsync(org.Admin, token, Authenticator.Code(again, -1)));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, second.GetProperty("recoveryCodes").ValueKind);
        Assert.Equal(10, (await Ok(await org.Admin.GetAsync(Base))).GetProperty("recoveryCodesLeft").GetInt32());
        _ = secret;
    }

    [SkippableFact]
    public async Task Secret_is_stored_protected()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, codes) = await SetUpAsync(org.Admin);

        var user = await DbAsync(fx, db => db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == org.AdminId));

        Assert.NotNull(user.ProtectedTotpSecret);
        Assert.NotEqual(secret, user.ProtectedTotpSecret);
        Assert.DoesNotContain(secret, user.ProtectedTotpSecret);
        // It opens with the people's purpose, as the key-ring step re-protects it, and is the secret that was shown.
        var provider = fx.Factory!.Services.GetRequiredService<IDataProtectionProvider>();
        Assert.Equal(Authenticator.Decode(secret), provider.CreateProtector(KeyRingProtection.UserTotpPurpose).Unprotect(Convert.FromBase64String(user.ProtectedTotpSecret!)));
        // Recovery codes are kept only as keyed hashes.
        Assert.Equal(10, user.RecoveryCodeHashes.Count);
        Assert.All(user.RecoveryCodeHashes, h => Assert.StartsWith("v2:", h));
        Assert.All(codes!, c => Assert.DoesNotContain(user.RecoveryCodeHashes, h => h.Contains(c)));
        Assert.NotNull(user.TwoStepEnabledAt);
    }

    [SkippableFact]
    public async Task Expired_setup_token_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (_, secret, _) = await StartAsync(org.Admin);
        var provider = fx.Factory!.Services.GetRequiredService<IDataProtectionProvider>();
        var expired = provider.CreateProtector(TwoStepEndpoints.SetupPurpose).ToTimeLimitedDataProtector()
            .Protect($"{org.AdminId:N}:{Convert.ToBase64String(Authenticator.Decode(secret))}", DateTimeOffset.UtcNow.AddMinutes(-1));

        var late = await ConfirmAsync(org.Admin, expired, Authenticator.Code(secret));
        var junk = await ConfirmAsync(org.Admin, "not-a-token", Authenticator.Code(secret));
        // A token made for somebody else doesn't work for this person either.
        var other = await UserAsync(fx, org.Admin, "Administrator");
        var (theirs, theirSecret, _) = await StartAsync(other.Client);
        var swapped = await ConfirmAsync(org.Admin, theirs, Authenticator.Code(theirSecret));

        Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);
        Assert.Contains("expired", await Bad(late));
        Assert.Equal(HttpStatusCode.BadRequest, junk.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, swapped.StatusCode);
        Assert.False((await Ok(await org.Admin.GetAsync(Base))).GetProperty("enabled").GetBoolean());
    }

    [SkippableFact]
    public async Task Replacing_the_authenticator_needs_the_current_code()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (old, _) = await SetUpAsync(org.Admin);
        var before = await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).Select(u => new { u.ProtectedTotpSecret, u.AccessFailedCount }).SingleAsync());

        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.PostAsync($"{Base}/authenticator/start", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.PostAsJsonAsync($"{Base}/authenticator/start", new { code = "000000" })).StatusCode);
        var after = await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).Select(u => new { u.ProtectedTotpSecret, u.AccessFailedCount }).SingleAsync());
        Assert.Equal(before.ProtectedTotpSecret, after.ProtectedTotpSecret);
        Assert.True(after.AccessFailedCount > before.AccessFailedCount); // the wrong code counted

        var started = await Ok(await org.Admin.PostAsJsonAsync($"{Base}/authenticator/start", new { code = Authenticator.Code(old) }));
        var fresh = started.GetProperty("secret").GetString()!;
        Assert.NotEqual(old, fresh);
        Assert.Equal(before.ProtectedTotpSecret, (await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).Select(u => u.ProtectedTotpSecret).SingleAsync())));
        var done = await Ok(await ConfirmAsync(org.Admin, started.GetProperty("setupToken").GetString()!, Authenticator.Code(fresh, -1)));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, done.GetProperty("recoveryCodes").ValueKind);

        // The old phone's codes stop working; the new one's work.
        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.PostAsJsonAsync($"{Base}/recovery-codes", new { code = Authenticator.Code(old, 1) })).StatusCode);
        await Ok(await org.Admin.PostAsJsonAsync($"{Base}/recovery-codes", new { code = Authenticator.Code(fresh, 1) }));

        // The person is told the authenticator changed, not that two-step was turned on again (D8).
        var notices = (await RowsAsync(fx, org.AdminEmail)).Where(r => r.EventKey.StartsWith("twostep.")).ToList();
        Assert.Single(notices, r => r.EventKey == "twostep.on"); // the first setup
        var changed = Assert.Single(notices, r => r.EventKey == "twostep.authenticator");
        Assert.Contains("authenticator app was changed", changed.Subject);
    }

    [SkippableFact]
    public async Task Replacing_with_a_recovery_code_uses_it_up()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (_, codes) = await SetUpAsync(org.Admin);

        await Ok(await org.Admin.PostAsJsonAsync($"{Base}/authenticator/start", new { recoveryCode = codes![0] }));

        Assert.Equal(9, (await Ok(await org.Admin.GetAsync(Base))).GetProperty("recoveryCodesLeft").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.PostAsJsonAsync($"{Base}/authenticator/start", new { recoveryCode = codes[0] })).StatusCode);
    }

    [SkippableFact]
    public async Task Right_password_and_wrong_codes_still_lock_the_person_out()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetUpAsync(org.Admin);

        for (var i = 0; i < 8; i++)
            Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.PostAsJsonAsync($"{Base}/off", new { password = "Passw0rd!x", code = "000000" })).StatusCode);

        var locked = await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).Select(u => u.LockoutEnd).SingleAsync());
        Assert.True(locked > DateTimeOffset.UtcNow);
        var ninth = await org.Admin.PostAsJsonAsync($"{Base}/off", new { password = "Passw0rd!x", code = "000000" });
        Assert.Equal((HttpStatusCode)429, ninth.StatusCode);
        Assert.Contains("Too many failed attempts", await ninth.Content.ReadAsStringAsync());
        // Guesses made on one endpoint aren't wiped by another call that is right.
        Assert.Equal((HttpStatusCode)429, (await org.Admin.PostAsJsonAsync($"{Base}/recovery-codes", new { code = "000000" })).StatusCode);
    }

    [SkippableFact]
    public async Task Confirming_twice_with_the_same_code_is_already_done()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (token, secret, _) = await StartAsync(org.Admin);
        var code = Authenticator.Code(secret);

        var first = await Ok(await ConfirmAsync(org.Admin, token, code));
        var second = await Ok(await ConfirmAsync(org.Admin, token, code));

        Assert.Equal(10, first.GetProperty("recoveryCodes").GetArrayLength());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, second.GetProperty("recoveryCodes").ValueKind);
        Assert.Single(await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().Where(a => a.EntityId == org.AdminId && a.Action == "TwoStepEnabled").ToListAsync()));
        Assert.Single((await RowsAsync(fx, org.AdminEmail)).Where(r => r.EventKey == "twostep.on"));
    }

    [SkippableFact]
    public async Task Two_confirms_at_once_leave_working_recovery_codes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (token, secret, _) = await StartAsync(org.Admin);
        var code = Authenticator.Code(secret);

        var answers = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => ConfirmAsync(org.Admin, token, code)));
        var bodies = new List<System.Text.Json.JsonElement>();
        foreach (var a in answers) bodies.Add(await Ok(a));

        var withCodes = bodies.Where(b => b.GetProperty("recoveryCodes").ValueKind == System.Text.Json.JsonValueKind.Array).ToList();
        var returned = Assert.Single(withCodes).GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToList();
        var keys = fx.Factory!.Services.GetRequiredService<SecurityKeys>();
        var stored = (await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).Select(u => u.RecoveryCodeHashes).SingleAsync()));
        Assert.Equal(10, stored.Count);
        Assert.All(returned, c => Assert.Contains(RecoveryCodes.Hash(c, keys.RecoveryCodeKey), stored));
        Assert.Single(await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().Where(a => a.EntityId == org.AdminId && a.Action == "TwoStepEnabled").ToListAsync()));
    }

    [SkippableFact]
    public async Task Refusals_are_in_the_persons_language()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await SetUpAsync(org.Admin);
        // The app says which language it shows with Accept-Language; the refusal comes back in it.
        var request = new HttpRequestMessage(HttpMethod.Post, $"{Base}/recovery-codes") { Content = JsonContent.Create(new { code = "000000" }) };
        request.Headers.Add("Accept-Language", "ar");

        var wrong = await org.Admin.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal("لم ينجح هذا الرمز.", System.Text.Json.JsonDocument.Parse(await wrong.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
    }

    [SkippableFact]
    public async Task A_setup_token_from_before_two_step_was_turned_on_stops_working()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (early, earlySecret, _) = await StartAsync(org.Admin); // two-step is off, so no proof was needed
        var (other, otherSecret, _) = await StartAsync(org.Admin);
        await Ok(await ConfirmAsync(org.Admin, other, Authenticator.Code(otherSecret, -1)));

        var late = await ConfirmAsync(org.Admin, early, Authenticator.Code(earlySecret));

        Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);
        Assert.Contains("expired", await Bad(late));
        // Still the second authenticator.
        await Ok(await org.Admin.PostAsJsonAsync($"{Base}/recovery-codes", new { code = Authenticator.Code(otherSecret) }));
    }

    [SkippableFact]
    public async Task Turning_off_refused_while_required()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, codes) = await SetUpAsync(org.Admin);
        await SetRequiredAsync(org.Admin, "administrators");

        var refused = await org.Admin.PostAsJsonAsync($"{Base}/off", new { password = "Passw0rd!x", code = codes![0] });

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("Your organization requires two-step sign-in.", await Bad(refused));
        var state = await Ok(await org.Admin.GetAsync(Base));
        Assert.True(state.GetProperty("enabled").GetBoolean());
        Assert.True(state.GetProperty("required").GetBoolean());
        Assert.Equal(10, state.GetProperty("recoveryCodesLeft").GetInt32()); // the code wasn't spent
        _ = secret;
    }

    [SkippableFact]
    public async Task Turning_off_clears_everything()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await SetUpAsync(org.Admin);

        var wrongPassword = await org.Admin.PostAsJsonAsync($"{Base}/off", new { password = "nope-nope", code = Authenticator.Code(secret) });
        var wrongCode = await org.Admin.PostAsJsonAsync($"{Base}/off", new { password = "Passw0rd!x", code = "000000" });
        Assert.Equal(HttpStatusCode.BadRequest, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, wrongCode.StatusCode);
        Assert.True((await Ok(await org.Admin.GetAsync(Base))).GetProperty("enabled").GetBoolean());

        await Ok(await org.Admin.PostAsJsonAsync($"{Base}/off", new { password = "Passw0rd!x", code = Authenticator.Code(secret) }));

        var state = await Ok(await org.Admin.GetAsync(Base));
        Assert.False(state.GetProperty("enabled").GetBoolean());
        Assert.False(state.GetProperty("authenticator").GetBoolean());
        Assert.Equal(0, state.GetProperty("recoveryCodesLeft").GetInt32());
        var user = await DbAsync(fx, db => db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == org.AdminId));
        Assert.Null(user.ProtectedTotpSecret);
        Assert.Null(user.TwoStepEnabledAt);
        Assert.Null(user.LastTotpStep);
        Assert.Empty(user.RecoveryCodeHashes);
        // Off again is refused: there is nothing to turn off.
        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.PostAsJsonAsync($"{Base}/off", new { password = "Passw0rd!x", code = "123456" })).StatusCode);
    }

    [SkippableFact]
    public async Task New_codes_replace_the_old_ones()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, first) = await SetUpAsync(org.Admin);

        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.PostAsJsonAsync($"{Base}/recovery-codes", new { code = "000000" })).StatusCode);
        var fresh = await Ok(await org.Admin.PostAsJsonAsync($"{Base}/recovery-codes", new { code = Authenticator.Code(secret) }));
        var codes = fresh.GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToArray();

        Assert.Equal(10, codes.Length);
        Assert.Empty(codes.Intersect(first!));
        // An old code no longer proves anything; a new one does (and is spent).
        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.PostAsJsonAsync($"{Base}/recovery-codes", new { code = first![0] })).StatusCode);
        var again = await Ok(await org.Admin.PostAsJsonAsync($"{Base}/recovery-codes", new { code = codes[0] }));
        Assert.Equal(10, again.GetProperty("recoveryCodes").GetArrayLength());
        Assert.Equal(10, (await Ok(await org.Admin.GetAsync(Base))).GetProperty("recoveryCodesLeft").GetInt32());
    }

    [SkippableFact]
    public async Task Notices_go_to_the_person()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false); // the organization's own e-mail switch is off: these are system notices
        var (secret, _) = await SetUpAsync(org.Admin);
        await Ok(await org.Admin.PostAsJsonAsync($"{Base}/recovery-codes", new { code = Authenticator.Code(secret) }));

        var rows = (await RowsAsync(fx, org.AdminEmail)).Where(r => r.EventKey.StartsWith("twostep.")).OrderBy(r => r.CreatedAt).ToList();

        Assert.Equal(["twostep.on", "twostep.codes"], rows.Select(r => r.EventKey));
        Assert.All(rows, r =>
        {
            Assert.Null(r.ProtectedToken);
            Assert.DoesNotContain(LinkMail.TokenSlot, r.TextBody);
            Assert.DoesNotContain(secret, r.TextBody);
        });
        // The activity log says so too.
        var events = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().Where(a => a.EntityId == org.AdminId).Select(a => a.Action).ToListAsync());
        Assert.Contains("TwoStepEnabled", events);
        Assert.Contains("RecoveryCodesReplaced", events);

        await Ok(await org.Admin.PostAsJsonAsync($"{Base}/off", new { password = "Passw0rd!x", code = Authenticator.Code(secret, 1) }));
        Assert.Contains("twostep.off", (await RowsAsync(fx, org.AdminEmail)).Select(r => r.EventKey));
        Assert.Contains("TwoStepDisabled", await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().Where(a => a.EntityId == org.AdminId).Select(a => a.Action).ToListAsync()));
    }

    [SkippableFact]
    public async Task Notices_follow_the_persons_language()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await org.Admin.PutAsJsonAsync("/api/auth/me/language", new { language = "ar" }));
        await SetUpAsync(org.Admin);

        var row = Assert.Single((await RowsAsync(fx, org.AdminEmail)).Where(r => r.EventKey == "twostep.on"));

        Assert.Contains("تسجيل الدخول بخطوتين", row.Subject);
    }

    [SkippableFact]
    public async Task Person_without_email_sets_up_fine()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var roles = await Ok(await org.Admin.GetAsync("/api/roles"));
        var role = roles.EnumerateArray().First(r => r.GetProperty("name").GetString() == "Technician").GetProperty("id").GetGuid();
        var email = $"workshop-{Guid.NewGuid():N}@shared.invalid";
        await Ok(await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "Workshop Bench 3", email, isActive = true, roleIds = new[] { role }, password = Password }));
        var c = fx.Client();
        await Ok(await c.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false }));

        var (token, secret, uri) = await StartAsync(c);
        var done = await Ok(await ConfirmAsync(c, token, Authenticator.Code(secret, -1)));
        var fresh = await Ok(await c.PostAsJsonAsync($"{Base}/recovery-codes", new { code = Authenticator.Code(secret) }));
        await Ok(await c.PostAsJsonAsync($"{Base}/off", new { password = Password, code = Authenticator.Code(secret, 1) }));

        // The authenticator shows the person's name when there is no address to show.
        Assert.Contains("Workshop%20Bench%203", uri);
        Assert.DoesNotContain("invalid", uri);
        Assert.Equal(10, done.GetProperty("recoveryCodes").GetArrayLength());
        Assert.Equal(10, fresh.GetProperty("recoveryCodes").GetArrayLength());
        Assert.Empty(await RowsAsync(fx, email));
    }

    [SkippableFact]
    public async Task Read_only_organization_can_set_up()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, async db =>
        {
            (await db.Tenants.FirstAsync(t => t.Id == org.Tenant)).EndsOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2);
            await db.SaveChangesAsync();
            return 0;
        });
        using (var scope = fx.Factory!.Services.CreateScope())
            Assert.Equal(SubscriptionState.ReadOnly, await Subscriptions.ApplyAsync(scope.ServiceProvider, org.Tenant, DateTimeOffset.UtcNow, "CMX", null, CancellationToken.None));
        // The gate is on: an organization rule can't be changed...
        var rule = await org.Admin.PutAsJsonAsync("/api/settings/security/two-step", new { requireFor = new[] { "administrators" } });
        Assert.Equal((HttpStatusCode)423, rule.StatusCode);

        // ...but a person can still set up, make new codes and turn off two-step for themselves.
        var (secret, codes) = await SetUpAsync(org.Admin);
        Assert.Equal(10, codes!.Length);
        await Ok(await org.Admin.PostAsJsonAsync($"{Base}/recovery-codes", new { code = Authenticator.Code(secret) }));
        await Ok(await org.Admin.PostAsJsonAsync($"{Base}/off", new { password = "Passw0rd!x", code = Authenticator.Code(secret, 1) }));
        Assert.False((await Ok(await org.Admin.GetAsync(Base))).GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public void A_phone_with_the_wrong_clock_is_noticed_and_a_code_works_once()
    {
        var provider = DataProtectionProvider.Create("two-step-unit-test");
        var secret = Totp.NewSecret();
        var user = new AppUser { FullName = "T", ProtectedTotpSecret = TwoStepUser.ProtectSecret(provider, secret) };
        var now = DateTimeOffset.UtcNow;
        var log = new ListLogger();

        Assert.Equal(TwoStepUser.CodeCheck.Wrong, TwoStepUser.Verify(user, Totp.Compute(secret, now.ToUnixTimeSeconds() + 5 * Totp.PeriodSeconds), provider, now, log, out var late));
        Assert.True(late);
        Assert.Equal(TwoStepUser.CodeCheck.Wrong, TwoStepUser.Verify(user, "000000", provider, now, log, out var junk));
        Assert.False(junk);

        var code = Totp.Compute(secret, now.ToUnixTimeSeconds());
        Assert.Equal(TwoStepUser.CodeCheck.Right, TwoStepUser.Verify(user, code, provider, now, log, out _));
        Assert.NotNull(user.LastTotpStep);
        Assert.Equal(TwoStepUser.CodeCheck.Wrong, TwoStepUser.Verify(user, code, provider, now, log, out _)); // the same code, twice
        Assert.Empty(log.Lines);
    }

    [Fact]
    public void A_secret_under_a_key_this_server_lacks_is_unavailable_not_wrong()
    {
        // R76: protected by another ring (a newer release's key after a rollback, another master key): this server can't open it.
        var secret = Totp.NewSecret();
        var user = new AppUser { Id = Guid.NewGuid(), FullName = "T", ProtectedTotpSecret = TwoStepUser.ProtectSecret(DataProtectionProvider.Create("another-ring"), secret) };
        var here = DataProtectionProvider.Create("two-step-unit-test");
        var now = DateTimeOffset.UtcNow;
        var log = new ListLogger();

        Assert.Equal(TwoStepUser.CodeCheck.Unavailable, TwoStepUser.Verify(user, Totp.Compute(secret, now.ToUnixTimeSeconds()), here, now, log, out var hint));
        Assert.False(hint);
        var line = Assert.Single(log.Lines);
        Assert.StartsWith($"Warning The authenticator secret of person {user.Id} can't be opened", line); // the person's id only
        // Something that isn't a six-digit code (a recovery code typed here) is simply wrong, and counted as before.
        Assert.Equal(TwoStepUser.CodeCheck.Wrong, TwoStepUser.Verify(user, "ABCD-2345", here, now, log, out _));
        Assert.Single(log.Lines);
    }

    [Fact]
    public void Recovery_codes_are_keyed_only_and_work_once()
    {
        var keys = SecurityKeys.FromConfig(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { [SecurityKeys.Setting] = new string('k', 40) }).Build());
        var (codes, hashes) = RecoveryCodes.New(keys.RecoveryCodeKey);
        var user = new AppUser { FullName = "T", RecoveryCodeHashes = hashes };
        user.RecoveryCodeHashes.Add(RecoveryCodes.LegacyHash("ABCD-2345")); // a pre-0.30.0 hash is never honoured for a person

        Assert.False(TwoStepUser.UseRecoveryCode(user, "ABCD-2345", keys));
        Assert.True(TwoStepUser.UseRecoveryCode(user, codes[0].ToLowerInvariant().Replace("-", ""), keys));
        Assert.False(TwoStepUser.UseRecoveryCode(user, codes[0], keys));
        Assert.Equal(10, user.RecoveryCodeHashes.Count); // nine left of ten, plus the stray legacy hash
        TwoStepUser.Clear(user);
        Assert.Empty(user.RecoveryCodeHashes);
        Assert.Null(user.ProtectedTotpSecret);
    }
}
