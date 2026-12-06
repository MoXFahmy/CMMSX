using System.Net.Http.Json;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;

namespace FourC.Cmms.Tests;

/// <summary>
/// Maps 0.42.0, Task 11: the phone says which app version it runs and how many changes wait to be sent, each time it syncs; the session keeps
/// when it last did, written at most every 5 minutes unless something changed (<c>SyncRules</c>).
/// </summary>
public class SyncHealthTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    internal const string AppUa = "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Mobile Safari/537.36 4CCMMS-Android/0.42.0";
    internal const string DesktopUa = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36";

    /// <summary>A person with <paramref name="role"/> signed in with <paramref name="userAgent"/> (one session); when <paramref name="employee"/> is given, linked to an employee so the bundle answers.</summary>
    internal static async Task<(HttpClient Client, Guid UserId)> PersonAsync(ApiFixture fx, HttpClient admin, string role, string userAgent, string? employee = null,
        Guid[]? siteIds = null, string? name = null)
    {
        var roles = await Ok(await admin.GetAsync("/api/roles"));
        var roleId = roles.EnumerateArray().First(r => r.GetProperty("name").GetString() == role).GetProperty("id").GetGuid();
        var email = Addr(role.ToLowerInvariant().Replace(' ', '-'));
        var user = await Ok(await admin.PostAsJsonAsync("/api/users", new { fullName = name ?? role, email, isActive = true, roleIds = new[] { roleId }, password = Password, siteIds }));
        var c = fx.Client();
        c.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        await Ok(await c.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false }));
        if (employee is not null) await TechMap10.LinkedAsync(admin, Id(user), employee);
        return (c, Id(user));
    }

    private static Task<HttpResponseMessage> BundleAsync(HttpClient c, string? version = null, string? pending = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/tech/bundle");
        if (version is not null) req.Headers.Add("X-App-Version", version);
        if (pending is not null) req.Headers.Add("X-Pending", pending);
        return c.SendAsync(req);
    }

    private Task<UserSession> SessionAsync(Guid userId) =>
        DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.UserId == userId && s.RevokedAt == null));

    private Task MoveBackAsync(Guid sessionId, TimeSpan by) =>
        DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().Where(s => s.Id == sessionId)
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.LastSyncAt, DateTimeOffset.UtcNow - by)));

    [SkippableFact]
    public async Task Bundle_stamps_the_session_once_per_5_minutes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (phone, userId) = await PersonAsync(fx, org.Admin, "Technician", AppUa, "E1");

        Assert.Null((await SessionAsync(userId)).LastSyncAt);
        await Ok(await BundleAsync(phone, "0.42.0", "3"));
        var first = await SessionAsync(userId);
        Assert.NotNull(first.LastSyncAt);
        Assert.Equal(("0.42.0", "0.42.0", (short?)3), (first.AppVersion, first.ViewVersion, first.PendingActions));

        // At once again with the same answers: nothing is written.
        await Ok(await BundleAsync(phone, "0.42.0", "3"));
        Assert.Equal(first.LastSyncAt, (await SessionAsync(userId)).LastSyncAt);

        // The waiting count changed: written at once.
        await Ok(await BundleAsync(phone, "0.42.0", "4"));
        var changed = await SessionAsync(userId);
        Assert.True(changed.LastSyncAt > first.LastSyncAt);
        Assert.Equal((short?)4, changed.PendingActions);

        // Unchanged for 5 minutes and a second: written on the next call.
        await MoveBackAsync(changed.Id, TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        var old = (await SessionAsync(userId)).LastSyncAt;
        await Ok(await BundleAsync(phone, "0.42.0", "4"));
        Assert.True((await SessionAsync(userId)).LastSyncAt > old);
    }

    [SkippableFact]
    public async Task Bad_headers_keep_the_stored_values()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (phone, userId) = await PersonAsync(fx, org.Admin, "Technician", AppUa, "E1");
        await Ok(await BundleAsync(phone, "0.42.0", "3"));
        var before = await SessionAsync(userId);

        await Ok(await BundleAsync(phone, "latest", "-1"));
        var after = await SessionAsync(userId);
        Assert.Equal(before.LastSyncAt, after.LastSyncAt);
        Assert.Equal(("0.42.0", "0.42.0", (short?)3), (after.AppVersion, after.ViewVersion, after.PendingActions));
    }

    [SkippableFact]
    public async Task Actions_stamp_too()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (phone, userId) = await PersonAsync(fx, org.Admin, "Technician", AppUa, "E1");
        await Ok(await BundleAsync(phone, "0.42.0", "3"));
        var session = await SessionAsync(userId);
        await MoveBackAsync(session.Id, TimeSpan.FromMinutes(10));
        var old = (await SessionAsync(userId)).LastSyncAt;

        await ActAsync(phone, "comment.add", new { body = "On my way" }, Guid.NewGuid());
        var after = await SessionAsync(userId);
        Assert.True(after.LastSyncAt > old);
        Assert.Equal((short?)3, after.PendingActions); // no X-Pending sent: the stored count stays
    }

    [SkippableFact]
    public async Task A_browser_has_no_app_version()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (browser, userId) = await PersonAsync(fx, org.Admin, "Technician", DesktopUa, "E1");
        await Ok(await BundleAsync(browser));
        var plain = await SessionAsync(userId);
        Assert.NotNull(plain.LastSyncAt);
        Assert.Equal((null, null, null), (plain.AppVersion, plain.ViewVersion, (short?)plain.PendingActions));

        await Ok(await BundleAsync(browser, "0.42.0"));
        var withView = await SessionAsync(userId);
        Assert.Null(withView.AppVersion);
        Assert.Equal("0.42.0", withView.ViewVersion);
    }
}
