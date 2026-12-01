using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Notifications;
using FourC.Cmms.Core.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>A console reachable only from 203.0.113.0/24 and 2001:db8:7::/48; the visitor's address comes from the proxy header.</summary>
public sealed class OperatorNetworkFixture : ApiFixture
{
    public const string Header = "CloudFront-Viewer-Address";
    protected override void Configure(IWebHostBuilder b)
    {
        b.UseSetting("Operator:AllowedNetworks", "203.0.113.0/24, 2001:db8:7::/48");
        b.UseSetting("Abuse:ViewerAddressHeader", Header);
    }
}

/// <summary>A deployment that names the first operator's address (<c>Operator:BootstrapEmail</c>).</summary>
public sealed class OperatorBootstrapFixture : ApiFixture
{
    public const string Address = "first-owner@cworks.test";
    protected override void Configure(IWebHostBuilder b) => b.UseSetting("Operator:BootstrapEmail", Address);
}

/// <summary>
/// Operator accounts and sign-in for the client console (0.29.4): a setup link, password plus authenticator code (or a recovery code),
/// lockout, sessions that end after 8 hours or 30 idle minutes, Owner and Support roles, and a console no client cookie reaches.
/// </summary>
public class OperatorAuthTests(ApiFixture fx, OperatorNetworkFixture net, OperatorBootstrapFixture boot)
    : IClassFixture<ApiFixture>, IClassFixture<OperatorNetworkFixture>, IClassFixture<OperatorBootstrapFixture>
{
    internal const string OpPassword = "Console-Passw0rd!";
    private const string Invalid = "Invalid email or password.";
    private static readonly Regex TokenIn = new(@"/operator/setup\?token=([A-Za-z0-9_\-]+)");

    internal sealed record Op(Guid Id, string Email, byte[] Secret, string[] RecoveryCodes);

    /// <summary>An operator who has finished setting up: password, authenticator and ten recovery codes (written straight to the database).</summary>
    internal static async Task<Op> OperatorAsync(ApiFixture f, OperatorRole role = OperatorRole.Owner, bool legacyCodes = false)
    {
        var secret = Totp.NewSecret();
        var (codes, hashes) = RecoveryCodes.New(f.RecoveryKey);
        if (legacyCodes) hashes = codes.Select(RecoveryCodes.LegacyHash).ToList(); // as stored before 0.30.0
        var email = Addr("op");
        var protection = f.Factory!.Services.GetRequiredService<IDataProtectionProvider>();
        var id = await DbAsync(f, async db =>
        {
            var op = new Operator
            {
                Email = email, NormalizedEmail = email.ToUpperInvariant(), FullName = $"{role} Person", Role = role,
                ProtectedTotpSecret = OperatorAuth.ProtectSecret(protection, secret), TotpConfirmedAt = DateTimeOffset.UtcNow, RecoveryCodeHashes = hashes,
            };
            op.PasswordHash = OperatorAuth.HashPassword(op, OpPassword);
            db.Operators.Add(op);
            await db.SaveChangesAsync();
            return op.Id;
        });
        return new Op(id, email, secret, codes);
    }

    internal static Task<HttpResponseMessage> PasswordAsync(HttpClient c, string email, string password) =>
        c.PostAsJsonAsync("/api/operator/auth/sign-in", new { email, password });

    private static Task<HttpResponseMessage> CodeAsync(HttpClient c, string code) =>
        c.PostAsJsonAsync("/api/operator/auth/code", new { code });

    private static string CodeNow(byte[] secret, int offsetSeconds = 0) => Totp.Compute(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + offsetSeconds);

    /// <summary>A six-digit code that is none of the codes the server would accept right now.</summary>
    private static string WrongCode(byte[] secret)
    {
        var valid = new[] { -30, 0, 30, 60 }.Select(s => CodeNow(secret, s)).ToHashSet();
        return new[] { "000000", "111111", "222222", "333333", "444444" }.First(c => !valid.Contains(c));
    }

    /// <summary>Signs <paramref name="op"/> in with password and code; returns the client and the console cookie's value.</summary>
    private static async Task<(HttpClient Client, string Cookie)> SignInAsync(ApiFixture f, Op op)
    {
        // A fresh code is never a replay of an earlier test's: the last step used is forgotten first.
        await DbAsync(f, db => db.Operators.Where(o => o.Id == op.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.LastTotpStep, (long?)null)));
        var c = f.Client();
        var first = await Ok(await PasswordAsync(c, op.Email, OpPassword));
        Assert.Equal("code", first.GetProperty("next").GetString());
        var done = await CodeAsync(c, CodeNow(op.Secret));
        await Ok(done);
        return (c, CookieValue(done, "cmx.op"));
    }

    internal static async Task<HttpClient> SignedInAsync(ApiFixture f, Op op) => (await SignInAsync(f, op)).Client;

    /// <summary>The value a response sets for <paramref name="name"/>.</summary>
    internal static string CookieValue(HttpResponseMessage r, string name)
    {
        var header = r.Headers.TryGetValues("Set-Cookie", out var values) ? values.FirstOrDefault(v => v.StartsWith(name + "=", StringComparison.Ordinal)) : null;
        Assert.True(header is not null, $"no {name} cookie set");
        return header![(name.Length + 1)..].Split(';')[0];
    }

    /// <summary>A client that sends exactly <paramref name="cookie"/> and keeps nothing.</summary>
    internal static HttpClient Raw(ApiFixture f, string cookie)
    {
        var c = f.Factory!.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        c.DefaultRequestHeaders.Add("Cookie", cookie);
        return c;
    }

    private static async Task<string> Title(HttpResponseMessage r) =>
        JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString()!;

    private static Task<Operator> ReadAsync(ApiFixture f, Guid id) => DbAsync(f, db => db.Operators.AsNoTracking().FirstAsync(o => o.Id == id));

    private static Task<OperatorSession> LatestSessionAsync(ApiFixture f, Guid operatorId) =>
        DbAsync(f, db => db.OperatorSessions.AsNoTracking().Where(s => s.OperatorId == operatorId).OrderByDescending(s => s.CreatedAt).FirstAsync());

    private static Task SetSessionAsync(ApiFixture f, Guid sessionId, DateTimeOffset? lastSeen = null, DateTimeOffset? expires = null) => DbAsync(f, async db =>
    {
        var s = await db.OperatorSessions.FirstAsync(x => x.Id == sessionId);
        if (lastSeen is { } seen) s.LastSeenAt = seen;
        if (expires is { } until) s.ExpiresAt = until;
        await db.SaveChangesAsync();
        return 0;
    });

    /// <summary>RFC 4648 base32, read back (the test's own decoder).</summary>
    private static byte[] FromBase32(string s)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var ch in s.TrimEnd('='))
        {
            buffer = (buffer << 5) | alphabet.IndexOf(ch);
            bits += 5;
            if (bits < 8) continue;
            bits -= 8;
            bytes.Add((byte)(buffer >> bits));
            buffer &= (1 << bits) - 1;
        }
        return [.. bytes];
    }

    [SkippableFact]
    public async Task Bootstrap_e_mails_a_setup_link_once()
    {
        Skip.IfNot(boot.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var c = boot.Client(); // the server starts, and its start-up created the first operator
        var op = await DbAsync(boot, db => db.Operators.AsNoTracking().SingleAsync());
        Assert.Equal(OperatorBootstrapFixture.Address, op.Email);
        Assert.Equal(OperatorRole.Owner, op.Role);
        Assert.Null(op.PasswordHash);
        Assert.Null(op.TotpConfirmedAt);
        Assert.InRange(op.SetupTokenExpires!.Value, DateTimeOffset.UtcNow.AddHours(23), DateTimeOffset.UtcNow.AddHours(24));
        var first = Assert.Single(await RowsAsync(boot, OperatorBootstrapFixture.Address));
        Assert.Equal(Guid.Empty, first.TenantId); // a platform e-mail: no organization's
        Assert.Equal("Set up your CMX console sign-in", first.Subject);
        var token = TokenIn.Match(WithToken(boot, first)).Groups[1].Value;
        Assert.Equal(OperatorBootstrapFixture.Address, (await Ok(await c.PostAsJsonAsync("/api/operator/auth/setup/check", new { token }))).GetProperty("email").GetString());

        // Started again (or a second server): nothing more while the link still works.
        await OperatorBootstrap.RunAsync(boot.Factory!.Services, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Single(await RowsAsync(boot, OperatorBootstrapFixture.Address));
        Assert.Single(await DbAsync(boot, db => db.Operators.AsNoTracking().ToListAsync()));

        // The link ran out unused: a fresh one, so a missed first e-mail isn't a dead end; the old link stops working.
        await OperatorBootstrap.RunAsync(boot.Factory!.Services, DateTimeOffset.UtcNow.AddHours(25), CancellationToken.None);
        var rows = await RowsAsync(boot, OperatorBootstrapFixture.Address);
        Assert.Equal(2, rows.Count);
        var fresh = rows.Select(r => TokenIn.Match(WithToken(boot, r)).Groups[1].Value).Single(t => t != token);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/operator/auth/setup/check", new { token })).StatusCode);

        // Set up: from then on the setting does nothing, however long after.
        var setup = await Ok(await c.PostAsJsonAsync("/api/operator/auth/setup", new { token = fresh, password = OpPassword }));
        var secret = FromBase32(setup.GetProperty("secret").GetString()!);
        await Ok(await c.PostAsJsonAsync("/api/operator/auth/setup/confirm", new { token = fresh, code = CodeNow(secret) }));
        await OperatorBootstrap.RunAsync(boot.Factory!.Services, DateTimeOffset.UtcNow.AddDays(30), CancellationToken.None);
        Assert.Equal(2, (await RowsAsync(boot, OperatorBootstrapFixture.Address)).Count);
        Assert.Single(await DbAsync(boot, db => db.Operators.AsNoTracking().ToListAsync()));
    }

    [SkippableFact]
    public async Task Setup_then_sign_in_needs_the_code()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await SignedInAsync(fx, await OperatorAsync(fx));
        var email = Addr("new-op");
        var created = await Ok(await owner.PostAsJsonAsync("/api/operator/operators", new { email, fullName = "New Operator", role = "Owner" }));
        var row = Assert.Single(await RowsAsync(fx, email));
        Assert.Equal(Guid.Empty, row.TenantId);
        Assert.Equal("Set up your CMX console sign-in", row.Subject);
        var token = TokenIn.Match(WithToken(fx, row)).Groups[1].Value;
        var expires = (await ReadAsync(fx, Id(created))).SetupTokenExpires!.Value;
        Assert.InRange(expires, DateTimeOffset.UtcNow.AddHours(23), DateTimeOffset.UtcNow.AddHours(24));

        var c = fx.Client();
        var check = await Ok(await c.PostAsJsonAsync("/api/operator/auth/setup/check", new { token }));
        Assert.Equal(email, check.GetProperty("email").GetString());
        Assert.Equal("New Operator", check.GetProperty("fullName").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/operator/auth/setup/check", new { token = "nonsense" })).StatusCode);
        await Bad(await c.PostAsJsonAsync("/api/operator/auth/setup", new { token, password = "short" }));
        var setup = await Ok(await c.PostAsJsonAsync("/api/operator/auth/setup", new { token, password = OpPassword }));
        var secret = FromBase32(setup.GetProperty("secret").GetString()!);
        Assert.Equal(20, secret.Length);
        Assert.Equal(Totp.Uri("CMX Console", email, secret), setup.GetProperty("uri").GetString());

        // Until the first code is confirmed, the password alone signs nobody in.
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(fx.Client(), email, OpPassword)).StatusCode);
        await Bad(await c.PostAsJsonAsync("/api/operator/auth/setup/confirm", new { token, code = WrongCode(secret) }));
        var setupCode = CodeNow(secret);
        var confirmed = await Ok(await c.PostAsJsonAsync("/api/operator/auth/setup/confirm", new { token, code = setupCode }));
        var codes = confirmed.GetProperty("recoveryCodes").EnumerateArray().Select(x => x.GetString()!).ToList();
        Assert.Equal(10, codes.Count);
        var stored = await ReadAsync(fx, Id(created));
        Assert.NotNull(stored.TotpConfirmedAt);
        Assert.Null(stored.SetupTokenHash);
        Assert.DoesNotContain(Convert.ToBase64String(secret), stored.ProtectedTotpSecret!); // kept protected, never plain
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/operator/auth/setup/check", new { token })).StatusCode); // the link is spent

        // The password alone opens nothing: only the pending step.
        var s = fx.Client();
        Assert.Equal("code", (await Ok(await PasswordAsync(s, email, OpPassword))).GetProperty("next").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await s.GetAsync("/api/operator/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await s.GetAsync("/api/operator/operators")).StatusCode);
        // The code used for setup can't be used again; the next one signs in.
        Assert.Equal(HttpStatusCode.Unauthorized, (await CodeAsync(s, setupCode)).StatusCode);
        var signedIn = await Ok(await CodeAsync(s, CodeNow(secret, 30)));
        Assert.True(signedIn.GetProperty("ok").GetBoolean());
        Assert.Equal(10, signedIn.GetProperty("recoveryCodesLeft").GetInt32());
        var me = await Ok(await s.GetAsync("/api/operator/auth/me"));
        Assert.Equal(Id(created), Id(me));
        Assert.Equal(email, me.GetProperty("email").GetString());
        Assert.Equal("New Operator", me.GetProperty("fullName").GetString());
        Assert.Equal("Owner", me.GetProperty("role").GetString());
        await Ok(await s.GetAsync("/api/operator/operators"));
        Assert.NotNull((await ReadAsync(fx, Id(created))).LastSignInAt);
    }

    [SkippableFact]
    public async Task Recovery_codes_work_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var op = await OperatorAsync(fx);
        var c = fx.Client();
        await Ok(await PasswordAsync(c, op.Email, OpPassword));
        var used = await Ok(await c.PostAsJsonAsync("/api/operator/auth/code", new { recoveryCode = op.RecoveryCodes[0] }));
        Assert.Equal(9, used.GetProperty("recoveryCodesLeft").GetInt32());
        await Ok(await c.GetAsync("/api/operator/auth/me"));
        // The sign-in also deleted this browser's pending cookie, so a second code here has nothing to go with (a pending ticket
        // replayed from elsewhere is refused by the server too: A_pending_ticket_is_good_for_one_sign_in_only).
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsJsonAsync("/api/operator/auth/code", new { recoveryCode = op.RecoveryCodes[1] })).StatusCode);
        await Ok(await c.PostAsync("/api/operator/auth/sign-out", null));
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/operator/auth/me")).StatusCode);

        var again = fx.Client();
        await Ok(await PasswordAsync(again, op.Email, OpPassword));
        Assert.Equal(HttpStatusCode.Unauthorized, (await again.PostAsJsonAsync("/api/operator/auth/code", new { recoveryCode = op.RecoveryCodes[0] })).StatusCode);
        // Typed in lower case without the dash, another one works.
        var left = await Ok(await again.PostAsJsonAsync("/api/operator/auth/code", new { recoveryCode = op.RecoveryCodes[1].ToLowerInvariant().Replace("-", "") }));
        Assert.Equal(8, left.GetProperty("recoveryCodesLeft").GetInt32());
        Assert.Equal(8, (await ReadAsync(fx, op.Id)).RecoveryCodeHashes.Count);
    }

    [SkippableFact]
    public async Task Old_codes_flag_the_operator()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var op = await OperatorAsync(fx, legacyCodes: true);
        // An old-format code still signs in (once).
        var first = fx.Client();
        await Ok(await PasswordAsync(first, op.Email, OpPassword));
        Assert.Equal(9, (await Ok(await first.PostAsJsonAsync("/api/operator/auth/code", new { recoveryCode = op.RecoveryCodes[0] }))).GetProperty("recoveryCodesLeft").GetInt32());
        Assert.True((await Ok(await first.GetAsync("/api/operator/auth/me"))).GetProperty("recoveryCodesOutdated").GetBoolean());

        var c = await SignedInAsync(fx, op);
        Assert.True((await Ok(await c.GetAsync("/api/operator/auth/me"))).GetProperty("recoveryCodesOutdated").GetBoolean());
        var fresh = await Ok(await c.PostAsJsonAsync("/api/operator/auth/me/recovery-codes", new { code = CodeNow(op.Secret, 30) }));
        var codes = fresh.GetProperty("codes").EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Equal(10, codes.Length);
        Assert.False((await Ok(await c.GetAsync("/api/operator/auth/me"))).GetProperty("recoveryCodesOutdated").GetBoolean());
        Assert.All((await ReadAsync(fx, op.Id)).RecoveryCodeHashes, h => Assert.StartsWith("v2:", h));
        var log = await DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.OperatorId == op.Id && e.Action == "OperatorRecoveryCodesRenewed").ToListAsync());
        Assert.Single(log);

        // The old codes no longer work; a new one does.
        var d = fx.Client();
        await Ok(await PasswordAsync(d, op.Email, OpPassword));
        Assert.Equal(HttpStatusCode.Unauthorized, (await d.PostAsJsonAsync("/api/operator/auth/code", new { recoveryCode = op.RecoveryCodes[1] })).StatusCode);
        var e2 = fx.Client();
        await Ok(await PasswordAsync(e2, op.Email, OpPassword));
        Assert.Equal(9, (await Ok(await e2.PostAsJsonAsync("/api/operator/auth/code", new { recoveryCode = codes[0] }))).GetProperty("recoveryCodesLeft").GetInt32());
    }

    [SkippableFact]
    public async Task New_codes_need_the_authenticator_code()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var op = await OperatorAsync(fx, legacyCodes: true);
        var c = await SignedInAsync(fx, op);
        var before = (await ReadAsync(fx, op.Id)).RecoveryCodeHashes.ToList();
        foreach (var body in new object[] { new { code = WrongCode(op.Secret) }, new { code = "" }, new { } })
            Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/operator/auth/me/recovery-codes", body)).StatusCode);
        Assert.Equal(before, (await ReadAsync(fx, op.Id)).RecoveryCodeHashes);
        Assert.True((await Ok(await c.GetAsync("/api/operator/auth/me"))).GetProperty("recoveryCodesOutdated").GetBoolean());
        // Nobody signed in can't ask.
        Assert.Equal(HttpStatusCode.Unauthorized, (await fx.Client().PostAsJsonAsync("/api/operator/auth/me/recovery-codes", new { code = CodeNow(op.Secret) })).StatusCode);
    }

    [SkippableFact]
    public async Task Failed_renewals_are_logged_and_a_lock_is_said()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var op = await OperatorAsync(fx, legacyCodes: true);
        var c = await SignedInAsync(fx, op);
        await DbAsync(fx, db => db.Operators.Where(o => o.Id == op.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.FailedAttempts, 0)));
        var log = new ListLogger();
        fx.Factory!.Services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>().AddProvider(new ListLoggerProvider(log));
        const string Renew = "/api/operator/auth/me/recovery-codes";

        for (var i = 1; i < OperatorAuth.MaxFailures; i++)
            Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(Renew, new { code = WrongCode(op.Secret) })).StatusCode);
        var locking = await c.PostAsJsonAsync(Renew, new { code = WrongCode(op.Secret) });
        var still = await c.PostAsJsonAsync(Renew, new { code = CodeNow(op.Secret) }); // even the right code, while locked

        Assert.Equal(HttpStatusCode.TooManyRequests, locking.StatusCode);
        Assert.Equal(ConsoleOperatorEndpoints.CodesLocked, await Title(locking));
        Assert.Equal(HttpStatusCode.TooManyRequests, still.StatusCode);
        Assert.Equal(OperatorAuth.MaxFailures + 1, log.Lines.Count(l => l == $"Warning OperatorRecoveryCodesRenewalFailed {op.Id} "));
        Assert.Single(log.Lines, l => l == $"Warning OperatorLockedOut {op.Id} ");
        Assert.DoesNotContain(op.Email, log.Text); // ids only
        Assert.NotNull((await ReadAsync(fx, op.Id)).LockedUntil);
    }

    [SkippableFact]
    public async Task Five_failures_lock_the_operator()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var op = await OperatorAsync(fx);
        var c = fx.Client();
        // Unknown addresses get exactly the same answer.
        var unknown = await PasswordAsync(c, Addr("nobody"), OpPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(Invalid, await Title(unknown));

        for (var i = 0; i < 5; i++)
        {
            var wrong = await PasswordAsync(c, op.Email, "Wrong-password-1");
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
            Assert.Equal(Invalid, await Title(wrong));
        }
        var locked = await PasswordAsync(c, op.Email, OpPassword); // even the right password
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        Assert.Equal(Invalid, await Title(locked));
        var until = (await ReadAsync(fx, op.Id)).LockedUntil!.Value;
        Assert.InRange(until, DateTimeOffset.UtcNow.AddMinutes(14), DateTimeOffset.UtcNow.AddMinutes(15));

        // Once the 15 minutes have passed, the right password works again.
        await DbAsync(fx, db => db.Operators.Where(o => o.Id == op.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.LockedUntil, DateTimeOffset.UtcNow.AddSeconds(-1))));
        await Ok(await PasswordAsync(c, op.Email, OpPassword));

        // Wrong codes count toward the same five, and the right password in between doesn't forgive them.
        var d = fx.Client();
        for (var i = 0; i < 2; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(d, op.Email, "Wrong-password-2")).StatusCode);
        await Ok(await PasswordAsync(d, op.Email, OpPassword));
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await CodeAsync(d, WrongCode(op.Secret))).StatusCode);
        Assert.True((await ReadAsync(fx, op.Id)).LockedUntil > DateTimeOffset.UtcNow.AddMinutes(14));
        Assert.Equal(HttpStatusCode.Unauthorized, (await CodeAsync(d, CodeNow(op.Secret))).StatusCode); // locked: even the right code
        Assert.Equal(HttpStatusCode.Unauthorized, (await d.GetAsync("/api/operator/auth/me")).StatusCode);
    }

    [SkippableFact]
    public async Task Sessions_end_after_30_idle_minutes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var op = await OperatorAsync(fx);
        var c = await SignedInAsync(fx, op);
        await Ok(await c.GetAsync("/api/operator/auth/me"));
        var session = await LatestSessionAsync(fx, op.Id);
        Assert.Equal(TimeSpan.FromHours(8), session.ExpiresAt - session.CreatedAt);

        // Used within a minute of the last time: left as it is; used later: moved to now.
        var recent = DateTimeOffset.UtcNow.AddSeconds(-20);
        await SetSessionAsync(fx, session.Id, lastSeen: recent);
        await Ok(await c.GetAsync("/api/operator/auth/me"));
        Assert.InRange((await LatestSessionAsync(fx, op.Id)).LastSeenAt, recent.AddMilliseconds(-1), recent.AddMilliseconds(1));
        await SetSessionAsync(fx, session.Id, lastSeen: DateTimeOffset.UtcNow.AddMinutes(-2));
        await Ok(await c.GetAsync("/api/operator/auth/me"));
        Assert.True((await LatestSessionAsync(fx, op.Id)).LastSeenAt > DateTimeOffset.UtcNow.AddSeconds(-30));

        // 31 minutes idle: the session is over.
        await SetSessionAsync(fx, session.Id, lastSeen: DateTimeOffset.UtcNow.AddMinutes(-31));
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/operator/auth/me")).StatusCode);

        // Eight hours end it however busy it is.
        var d = await SignedInAsync(fx, op);
        await SetSessionAsync(fx, (await LatestSessionAsync(fx, op.Id)).Id, expires: DateTimeOffset.UtcNow.AddSeconds(-1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await d.GetAsync("/api/operator/auth/me")).StatusCode);

        // Signing out ends the session on the server, not only in the browser: the same cookie sent again is refused.
        var (e, cookie) = await SignInAsync(fx, op);
        await Ok(await Raw(fx, $"cmx.op={cookie}").GetAsync("/api/operator/auth/me"));
        await Ok(await e.PostAsync("/api/operator/auth/sign-out", null));
        Assert.NotNull((await LatestSessionAsync(fx, op.Id)).RevokedAt);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Raw(fx, $"cmx.op={cookie}").GetAsync("/api/operator/auth/me")).StatusCode);
    }

    [SkippableFact]
    public async Task Client_cookies_cant_reach_the_console_and_back()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await org.Admin.GetAsync("/api/operator/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await org.Admin.GetAsync("/api/operator/operators")).StatusCode);

        var (operatorClient, opCookie) = await SignInAsync(fx, await OperatorAsync(fx));
        Assert.Equal(HttpStatusCode.Unauthorized, (await operatorClient.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await operatorClient.GetAsync("/api/assets")).StatusCode);

        // Not only the cookies' paths keep them apart: sent under each other's names, neither opens anything.
        var clientCookie = CookieValue(await fx.Client().PostAsJsonAsync("/api/auth/login", new { email = org.AdminEmail, password = "Passw0rd!x" }), "cmms.auth");
        Assert.Equal(HttpStatusCode.OK, (await Raw(fx, $"cmms.auth={clientCookie}").GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Raw(fx, $"cmx.op={opCookie}").GetAsync("/api/operator/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Raw(fx, $"cmms.auth={opCookie}").GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Raw(fx, $"cmx.op={clientCookie}").GetAsync("/api/operator/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Raw(fx, $"cmx.op.pending={clientCookie}").PostAsJsonAsync("/api/operator/auth/code", new { code = "123456" })).StatusCode);
    }

    [SkippableFact]
    public async Task A_read_only_organization_signed_in_in_the_same_browser_doesnt_block_the_console()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        // CWorks staff look at a client's read-only state in the same browser: its cookie goes to /api/operator too, and must not gate the console.
        var org = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.EndsOn, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2))));
        using (var scope = fx.Factory!.Services.CreateScope())
            Assert.Equal(FourC.Cmms.Core.Tenancy.SubscriptionState.ReadOnly,
                await Subscriptions.ApplyAsync(scope.ServiceProvider, org.Tenant, DateTimeOffset.UtcNow, "CMX", null, CancellationToken.None));
        Assert.Equal((HttpStatusCode)423, (await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second", isActive = true })).StatusCode);

        var op = await OperatorAsync(fx);
        await Ok(await PasswordAsync(org.Admin, op.Email, OpPassword));
        await Ok(await CodeAsync(org.Admin, CodeNow(op.Secret)));
        await Ok(await org.Admin.PostAsJsonAsync("/api/operator/operators", new { email = Addr("op"), fullName = "Added While Read-only", role = "Support" }));
        await Ok(await org.Admin.PostAsync("/api/operator/auth/sign-out", null));
    }

    [SkippableFact]
    public async Task Network_allow_list_hides_the_console()
    {
        Skip.IfNot(net.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        HttpClient From(string address)
        {
            var c = net.Client();
            c.DefaultRequestHeaders.Add(OperatorNetworkFixture.Header, address);
            return c;
        }

        var outside = From("198.51.100.9:443");
        Assert.Equal(HttpStatusCode.NotFound, (await outside.GetAsync("/api/operator/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outside.PostAsJsonAsync("/api/operator/auth/sign-in", new { email = Addr("op"), password = OpPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outside.GetAsync("/api/operator/operators")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await outside.GetAsync("/api/health")).StatusCode); // the rest of CMX isn't hidden
        Assert.Equal(HttpStatusCode.NotFound, (await net.Client().GetAsync("/api/operator/auth/me")).StatusCode); // no address known: hidden too
        Assert.Equal(HttpStatusCode.NotFound, (await From("[2001:db8:8::5]:443").GetAsync("/api/operator/auth/me")).StatusCode);

        // From an allowed network the console answers (here: not signed in).
        Assert.Equal(HttpStatusCode.Unauthorized, (await From("203.0.113.44:443").GetAsync("/api/operator/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await From("[2001:db8:7:1::5]:443").GetAsync("/api/operator/auth/me")).StatusCode);
    }

    [Fact]
    public void Bad_network_settings_are_named()
    {
        Assert.Empty(NetworkAllowList.Parse(null));
        Assert.Empty(NetworkAllowList.Parse("  "));
        Assert.Equal(3, NetworkAllowList.Parse("203.0.113.0/24, 2001:db8::/32 ,198.51.100.7").Count);
        var e = Assert.Throws<InvalidOperationException>(() => NetworkAllowList.Parse("203.0.113.0/24, 10.0.0.0/33"));
        Assert.Contains("Operator:AllowedNetworks", e.Message);
        Assert.Contains("10.0.0.0/33", e.Message);
        Assert.Throws<InvalidOperationException>(() => NetworkAllowList.Parse("office"));
    }

    [SkippableFact]
    public void A_bad_network_setting_stops_the_start()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("Operator:AllowedNetworks", "10.0.0.0/33"));
        var e = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("Operator:AllowedNetworks", e.ToString());
    }

    [SkippableFact]
    public async Task A_pending_ticket_is_good_for_one_sign_in_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var op = await OperatorAsync(fx);
        var c = fx.Client();
        var password = await PasswordAsync(c, op.Email, OpPassword);
        await Ok(password);
        var ticket = CookieValue(password, "cmx.op.pending");
        // Sent under the console cookie's name, the pending ticket opens nothing.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Raw(fx, $"cmx.op={ticket}").GetAsync("/api/operator/auth/me")).StatusCode);
        await Ok(await CodeAsync(c, CodeNow(op.Secret)));

        // Replayed after the sign-in it led to (here with a good recovery code): refused, and the code isn't used up.
        var replay = await Raw(fx, $"cmx.op.pending={ticket}").PostAsJsonAsync("/api/operator/auth/code", new { recoveryCode = op.RecoveryCodes[0] });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal(10, (await ReadAsync(fx, op.Id)).RecoveryCodeHashes.Count);

        // Deactivated between the password and the code: the code opens nothing.
        var other = await OperatorAsync(fx);
        var d = fx.Client();
        await Ok(await PasswordAsync(d, other.Email, OpPassword));
        await DbAsync(fx, db => db.Operators.Where(o => o.Id == other.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.IsActive, false)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await CodeAsync(d, CodeNow(other.Secret))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await d.GetAsync("/api/operator/auth/me")).StatusCode);
    }

    [SkippableFact]
    public async Task Changes_from_another_site_are_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await SignedInAsync(fx, await OperatorAsync(fx));
        var email = Addr("invited");
        // No Sec-Fetch-Site and no Origin (a test client, an older browser): allowed.
        var invited = Id(await Ok(await owner.PostAsJsonAsync("/api/operator/operators", new { email, fullName = "Invited Person", role = "Support" })));

        Task<HttpResponseMessage> Resend(string header, string value)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"/api/operator/operators/{invited}/resend-setup");
            request.Headers.TryAddWithoutValidation(header, value);
            return owner.SendAsync(request);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await Resend("Sec-Fetch-Site", "same-site")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Resend("Sec-Fetch-Site", "cross-site")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Resend("Origin", "https://cmx.example.test")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Resend("Origin", "null")).StatusCode);
        Assert.Single(await RowsAsync(fx, email)); // nothing refused was done

        // From the console's own page: allowed (the request's own origin, or the configured public address).
        await Ok(await Resend("Sec-Fetch-Site", "same-origin"));
        await Ok(await Resend("Origin", "http://localhost"));
        await Ok(await Resend("Origin", "https://cmms.test"));
        Assert.Equal(4, (await RowsAsync(fx, email)).Count);

        // The steps anyone can reach are covered too; reading never is refused.
        var signIn = new HttpRequestMessage(HttpMethod.Post, "/api/operator/auth/sign-in") { Content = JsonContent.Create(new { email, password = OpPassword }) };
        signIn.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await fx.Client().SendAsync(signIn)).StatusCode);
        var read = new HttpRequestMessage(HttpMethod.Get, "/api/operator/operators");
        read.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(read)).StatusCode);
    }

    [SkippableFact]
    public async Task Owners_reset_another_operators_sign_in()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OperatorAsync(fx);
        var c = await SignedInAsync(fx, owner);
        var support = await OperatorAsync(fx, OperatorRole.Support);
        var s = await SignedInAsync(fx, support);

        await Bad(await c.PostAsync($"/api/operator/operators/{owner.Id}/reset-sign-in", null)); // never yourself
        Assert.Equal(HttpStatusCode.Forbidden, (await s.PostAsync($"/api/operator/operators/{owner.Id}/reset-sign-in", null)).StatusCode); // Support can't
        await Ok(await c.PostAsync($"/api/operator/operators/{support.Id}/reset-sign-in", null));

        // Signed out everywhere, nothing of the old sign-in kept, and a fresh setup link at their own address.
        Assert.Equal(HttpStatusCode.Unauthorized, (await s.GetAsync("/api/operator/auth/me")).StatusCode);
        Assert.All(await DbAsync(fx, db => db.OperatorSessions.AsNoTracking().Where(x => x.OperatorId == support.Id).ToListAsync()), x => Assert.NotNull(x.RevokedAt));
        var stored = await ReadAsync(fx, support.Id);
        Assert.Null(stored.PasswordHash);
        Assert.Null(stored.ProtectedTotpSecret);
        Assert.Null(stored.TotpConfirmedAt);
        Assert.Null(stored.LastTotpStep);
        Assert.Empty(stored.RecoveryCodeHashes);
        Assert.Equal(0, stored.FailedAttempts);
        Assert.Null(stored.LockedUntil);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(fx.Client(), support.Email, OpPassword)).StatusCode);
        var row = Assert.Single(await RowsAsync(fx, support.Email));
        Assert.Equal("Set up your CMX console sign-in", row.Subject);
        var log = await DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.OperatorId == owner.Id).ToListAsync());
        Assert.Equal("OperatorSignInReset", Assert.Single(log).Action);

        // The link sets the sign-in up again.
        var token = TokenIn.Match(WithToken(fx, row)).Groups[1].Value;
        var again = fx.Client();
        var setup = await Ok(await again.PostAsJsonAsync("/api/operator/auth/setup", new { token, password = "A-new-Passw0rd!" }));
        var secret = FromBase32(setup.GetProperty("secret").GetString()!);
        Assert.Equal(10, (await Ok(await again.PostAsJsonAsync("/api/operator/auth/setup/confirm", new { token, code = CodeNow(secret) }))).GetProperty("recoveryCodes").GetArrayLength());
        await Ok(await PasswordAsync(again, support.Email, "A-new-Passw0rd!"));
        await Ok(await CodeAsync(again, CodeNow(secret, 30)));
        Assert.Equal("Support", (await Ok(await again.GetAsync("/api/operator/auth/me"))).GetProperty("role").GetString());

        // Only active operators.
        await Ok(await c.PutAsJsonAsync($"/api/operator/operators/{support.Id}", new { role = "Support", isActive = false }));
        await Bad(await c.PostAsync($"/api/operator/operators/{support.Id}/reset-sign-in", null));
    }

    [SkippableFact]
    public async Task A_reset_by_an_owner_who_just_lost_their_setup_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        // Two owners reset each other at once: whoever goes second finds themselves already reset (not set up), so nothing happens.
        Assert.False(ConsoleOperatorEndpoints.IsSetUpOwner(null));
        var caller = await OperatorAsync(fx);
        var target = await OperatorAsync(fx);
        var touch = new TouchOnce(() => DbAsync(fx, db => db.Operators.Where(o => o.Id == caller.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.TotpConfirmedAt, (DateTimeOffset?)null))));
        var host = fx.Factory!.WithWebHostBuilder(b => b.ConfigureServices(s => s.ConfigureDbContext<FourC.Cmms.Core.Data.CmmsDbContext>(o => o.AddInterceptors(touch))));
        var c = host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await Ok(await PasswordAsync(c, caller.Email, OpPassword));
        await Ok(await CodeAsync(c, CodeNow(caller.Secret)));

        touch.Arm("HOLDLOCK) WHERE Role"); // the owners' lock the reset takes first (not the background workers' own locks): the other owner's reset lands just before
        var refused = await c.PostAsync($"/api/operator/operators/{target.Id}/reset-sign-in", null);
        Assert.True(touch.Fired, "the lock was never seen");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        var stored = await ReadAsync(fx, target.Id);
        Assert.NotNull(stored.PasswordHash); // untouched
        Assert.NotNull(stored.TotpConfirmedAt);
        Assert.Empty(await RowsAsync(fx, target.Email));
        Assert.Empty(await DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.OperatorId == caller.Id).ToListAsync()));
    }

    [SkippableFact]
    public async Task Sent_setup_links_are_not_kept()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await SignedInAsync(fx, await OperatorAsync(fx));
        var email = Addr("kept");
        await Ok(await owner.PostAsJsonAsync("/api/operator/operators", new { email, fullName = "Kept Person", role = "Support" }));
        // Another platform e-mail goes in the same run: it keeps its text.
        var other = Addr("other");
        await DbAsync(fx, async db =>
        {
            await fx.Factory!.Services.GetRequiredService<EmailOutbox>().QueuePlatformAsync(db, "subscription.reminder", other, null,
                EmailTemplates.SubscriptionReminderCopy("Kept Co", new DateOnly(2027, 3, 1), 30), CancellationToken.None);
            return await db.SaveChangesAsync();
        });

        var sender = fx.Factory!.Services.GetRequiredService<EmailSenderService>();
        while (await sender.RunOnceAsync() > 0) { }

        Assert.Matches(TokenIn, Assert.Single(fx.Emails.To(email)).Text); // the operator got the link
        var row = Assert.Single(await RowsAsync(fx, email));
        Assert.Equal(EmailStatus.Sent, row.Status);
        Assert.Equal("Set up your CMX console sign-in", row.Subject);
        Assert.Null(row.ProtectedToken); // the link isn't kept once sent: the stored text only ever held the slot
        Assert.Contains(LinkMail.TokenSlot, row.TextBody);
        Assert.DoesNotMatch(TokenIn, row.TextBody + row.HtmlBody);
        Assert.NotEqual("", Assert.Single(await RowsAsync(fx, other)).TextBody);
    }

    [SkippableFact]
    public async Task Support_cant_manage_operators()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var support = await OperatorAsync(fx, OperatorRole.Support);
        var c = await SignedInAsync(fx, support);
        Assert.Equal("Support", (await Ok(await c.GetAsync("/api/operator/auth/me"))).GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/operator/operators")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/operator/operators", new { email = Addr("op"), fullName = "Someone", role = "Owner" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PutAsJsonAsync($"/api/operator/operators/{support.Id}", new { role = "Owner", isActive = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsync($"/api/operator/operators/{support.Id}/resend-setup", null)).StatusCode);
        Assert.Equal(OperatorRole.Support, (await ReadAsync(fx, support.Id)).Role);
    }

    [SkippableFact]
    public async Task Owners_manage_operators_and_every_change_is_logged()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OperatorAsync(fx);
        var c = await SignedInAsync(fx, owner);
        var other = await OperatorAsync(fx);
        var otherClient = await SignedInAsync(fx, other);

        var list = await Ok(await c.GetAsync("/api/operator/operators"));
        Assert.Contains(list.EnumerateArray(), o => Id(o) == other.Id && o.GetProperty("setUp").GetBoolean() && o.GetProperty("role").GetString() == "Owner");

        // Never yourself.
        await Bad(await c.PutAsJsonAsync($"/api/operator/operators/{owner.Id}", new { role = "Support", isActive = true }));
        await Bad(await c.PutAsJsonAsync($"/api/operator/operators/{owner.Id}", new { role = "Owner", isActive = false }));
        // A used address, a bad address, a missing name.
        await Bad(await c.PostAsJsonAsync("/api/operator/operators", new { email = other.Email.ToUpperInvariant(), fullName = "Twin", role = "Support" }));
        await Bad(await c.PostAsJsonAsync("/api/operator/operators", new { email = "not-an-address", fullName = "Someone", role = "Support" }));
        await Bad(await c.PostAsJsonAsync("/api/operator/operators", new { email = Addr("op"), fullName = " ", role = "Support" }));

        // Demoted: the next request already has the new role.
        await Ok(await c.PutAsJsonAsync($"/api/operator/operators/{other.Id}", new { role = "Support", isActive = true }));
        Assert.Equal(HttpStatusCode.Forbidden, (await otherClient.GetAsync("/api/operator/operators")).StatusCode);
        Assert.Equal("Support", (await Ok(await otherClient.GetAsync("/api/operator/auth/me"))).GetProperty("role").GetString());
        // Deactivated: signed out everywhere at once.
        await Ok(await c.PutAsJsonAsync($"/api/operator/operators/{other.Id}", new { role = "Support", isActive = false }));
        Assert.Equal(HttpStatusCode.Unauthorized, (await otherClient.GetAsync("/api/operator/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(fx.Client(), other.Email, OpPassword)).StatusCode);

        // A new operator's link can be sent again (the old one stops working); a finished operator's can't.
        var email = Addr("invited");
        var invited = Id(await Ok(await c.PostAsJsonAsync("/api/operator/operators", new { email, fullName = "Invited Person", role = "Support" })));
        var firstToken = TokenIn.Match(WithToken(fx, Assert.Single(await RowsAsync(fx, email)))).Groups[1].Value;
        await Ok(await c.PostAsync($"/api/operator/operators/{invited}/resend-setup", null));
        Assert.Equal(2, (await RowsAsync(fx, email)).Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await fx.Client().PostAsJsonAsync("/api/operator/auth/setup/check", new { token = firstToken })).StatusCode);
        await Bad(await c.PostAsync($"/api/operator/operators/{owner.Id}/resend-setup", null));

        var log = await DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.OperatorId == owner.Id).OrderBy(e => e.At).ToListAsync());
        Assert.Equal(["OperatorChanged", "OperatorChanged", "OperatorAdded", "OperatorSetupResent"], log.Select(e => e.Action).ToArray());
        Assert.All(log, e => Assert.Equal("Owner Person", e.OperatorName));
        Assert.Contains("Support", log[0].Changes);
        Assert.DoesNotContain(email, string.Join(" ", log.Select(e => e.Changes))); // names and roles, never an address
    }
}
