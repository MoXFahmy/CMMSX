using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.SyncHealthTests;

namespace FourC.Cmms.Tests;

/// <summary>Maps 0.42.0, Task 11: <c>GET /api/devices</c>, the live phone and browser sessions of the organization for managers of people.</summary>
public class DevicesListTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<JsonElement> ListAsync(HttpClient c, string query = "") => await Ok(await c.GetAsync("/api/devices" + query));

    private static List<Guid> Users(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("userId").GetGuid()).ToList();

    /// <summary>A person who may manage users, limited to <paramref name="sites"/>.</summary>
    private async Task<(HttpClient Client, Guid UserId)> ManagerAsync(HttpClient admin, Guid[]? sites)
    {
        var role = Id(await Ok(await admin.PostAsJsonAsync("/api/roles", new { name = $"People {Guid.NewGuid():N}", description = "", permissions = new[] { "users.manage" } })));
        var email = Addr("manager");
        var user = await Ok(await admin.PostAsJsonAsync("/api/users", new { fullName = "Manager", email, isActive = true, roleIds = new[] { role }, password = Password, siteIds = sites }));
        var c = fx.Client();
        await Ok(await c.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false }));
        return (c, Id(user));
    }

    private IQueryable<UserSession> Sessions(CmmsDbContext db, Guid userId) => db.UserSessions.IgnoreQueryFilters().Where(s => s.UserId == userId);

    private Task<int> RevokeAsync(Guid userId) => DbAsync(fx, db => Sessions(db, userId).ExecuteUpdateAsync(x => x.SetProperty(s => s.RevokedAt, DateTimeOffset.UtcNow)));
    private Task<int> ExpireAsync(Guid userId) => DbAsync(fx, db => Sessions(db, userId).ExecuteUpdateAsync(x => x.SetProperty(s => s.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
    private Task<int> PushAsync(Guid userId) => DbAsync(fx, db => Sessions(db, userId).ExecuteUpdateAsync(x => x.SetProperty(s => s.PushToken, "token")));
    private Task<int> SyncedAsync(Guid userId, TimeSpan ago) => DbAsync(fx, db => Sessions(db, userId).ExecuteUpdateAsync(x => x.SetProperty(s => s.LastSyncAt, DateTimeOffset.UtcNow - ago)));

    private static void SameSet(IEnumerable<Guid> expected, IEnumerable<Guid> actual) => Assert.Equal(expected.Order().ToList(), actual.Order().ToList());

    [SkippableFact]
    public async Task Lists_live_sessions_within_reach()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var s2 = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second", isActive = true })));
        var (_, near) = await PersonAsync(fx, org.Admin, "Technician", AppUa, siteIds: [org.Site], name: "Near");
        var (_, far) = await PersonAsync(fx, org.Admin, "Technician", DesktopUa, siteIds: [s2], name: "Far");
        var (_, everywhere) = await PersonAsync(fx, org.Admin, "Technician", DesktopUa, name: "Everywhere");
        var (_, gone) = await PersonAsync(fx, org.Admin, "Technician", DesktopUa, name: "Signed out");
        var (_, lapsed) = await PersonAsync(fx, org.Admin, "Technician", DesktopUa, name: "Lapsed");
        var (manager, managerId) = await ManagerAsync(org.Admin, [org.Site]);
        await RevokeAsync(gone);
        await ExpireAsync(lapsed);
        await PushAsync(near);
        // The support account's visit is not a device.
        var support = await DbAsync(fx, db => SupportAccounts.EnsureAsync(db, org.Tenant, default));
        await DbAsync(fx, async db =>
        {
            db.UserSessions.Add(new UserSession { TenantId = org.Tenant, UserId = support.Id, DeviceName = "Chrome on Windows", CreatedAt = DateTimeOffset.UtcNow, LastSeenAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });

        var all = await ListAsync(org.Admin);
        var seen = Users(all);
        Assert.Contains(near, seen);
        Assert.Contains(far, seen);
        Assert.Contains(everywhere, seen);
        Assert.Contains(managerId, seen);
        Assert.Contains(org.AdminId, seen);
        Assert.DoesNotContain(gone, seen);
        Assert.DoesNotContain(lapsed, seen);
        Assert.DoesNotContain(support.Id, seen);
        Assert.Equal(seen.Count, all.GetProperty("total").GetInt32());
        var row = all.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("userId").GetGuid() == near);
        Assert.Equal("Near", row.GetProperty("personName").GetString());
        Assert.Equal("Android app 0.42.0", row.GetProperty("deviceName").GetString());
        Assert.True(row.GetProperty("push").GetBoolean());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("lastSyncAt").ValueKind);
        Assert.False(all.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("userId").GetGuid() == far).GetProperty("push").GetBoolean());

        // A manager limited to site 1 sees the people whose access is inside theirs, and no one else.
        var limited = Users(await ListAsync(manager));
        SameSet([near, managerId], limited);

        // Without Manage users: the usual refusal.
        var (technician, _) = await PersonAsync(fx, org.Admin, "Technician", AppUa);
        Assert.Equal(HttpStatusCode.Forbidden, (await technician.GetAsync("/api/devices")).StatusCode);
    }

    [SkippableFact]
    public async Task Filters_and_paging()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (_, phoneUser) = await PersonAsync(fx, org.Admin, "Technician", AppUa, name: "Zaki Phone");
        var (_, deskUser) = await PersonAsync(fx, org.Admin, "Technician", DesktopUa, name: "Dina Desk");
        await SyncedAsync(phoneUser, TimeSpan.FromDays(2));
        await SyncedAsync(deskUser, TimeSpan.Zero);

        var one = await ListAsync(org.Admin, "?pageSize=1");
        Assert.Single(one.GetProperty("items").EnumerateArray());
        Assert.Equal(3, one.GetProperty("total").GetInt32());
        var big = await ListAsync(org.Admin, "?pageSize=500");
        Assert.Equal(200, big.GetProperty("pageSize").GetInt32());
        Assert.True(big.GetProperty("items").GetArrayLength() <= 200);
        // By person (name) first, then the newest use: the order of a page-through doesn't move while phones sync.
        Assert.Equal(["Admin", "Dina Desk", "Zaki Phone"], (await ListAsync(org.Admin)).GetProperty("items").EnumerateArray().Select(r => r.GetProperty("personName").GetString()).ToList());
        var second = await ListAsync(org.Admin, "?pageSize=1&page=2");
        Assert.NotEqual(Users(one), Users(second));

        Assert.Equal([phoneUser], Users(await ListAsync(org.Admin, "?appOnly=true")));
        // Never synced (the admin) or not for a day (the phone); the desk synced just now.
        SameSet([phoneUser, org.AdminId], Users(await ListAsync(org.Admin, "?notSyncedDays=1")));
        Assert.Equal([phoneUser], Users(await ListAsync(org.Admin, "?search=zaki")));
        Assert.Equal([deskUser], Users(await ListAsync(org.Admin, "?search=" + (await Ok(await org.Admin.GetAsync("/api/users"))).EnumerateArray()
            .Single(u => u.GetProperty("id").GetGuid() == deskUser).GetProperty("email").GetString())));
        Assert.Equal([phoneUser], Users(await ListAsync(org.Admin, "?search=android")));
    }

    [SkippableFact]
    public async Task Paging_counts_only_what_a_limited_manager_sees()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var s2 = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second", isActive = true })));
        var (manager, managerId) = await ManagerAsync(org.Admin, [org.Site]);
        var (_, a) = await PersonAsync(fx, org.Admin, "Technician", AppUa, siteIds: [org.Site], name: "A");
        var (_, b) = await PersonAsync(fx, org.Admin, "Technician", DesktopUa, siteIds: [org.Site], name: "B");
        await PersonAsync(fx, org.Admin, "Technician", DesktopUa, siteIds: [s2], name: "Elsewhere");

        var page = await ListAsync(manager, "?pageSize=1");
        Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(3, page.GetProperty("total").GetInt32());
        var last = await ListAsync(manager, "?pageSize=1&page=3");
        Assert.Single(last.GetProperty("items").EnumerateArray());
        SameSet([managerId, a, b], Users(await ListAsync(manager)));
    }

    [SkippableFact]
    public async Task Sign_out_from_the_list_reaches_the_phone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (phone, userId) = await PersonAsync(fx, org.Admin, "Technician", AppUa, "E1");
        Assert.Equal(HttpStatusCode.OK, (await phone.GetAsync("/api/tech/bundle")).StatusCode);

        var row = (await ListAsync(org.Admin)).GetProperty("items").EnumerateArray().Single(r => r.GetProperty("userId").GetGuid() == userId);
        await Ok(await org.Admin.PostAsync($"/api/users/{userId}/devices/{row.GetProperty("id").GetGuid()}/sign-out", null));

        var refused = await phone.GetAsync("/api/tech/bundle");
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.True(refused.Headers.TryGetValues("X-Session-Revoked", out var v) && v.Single() == "1");
        Assert.DoesNotContain(userId, Users(await ListAsync(org.Admin)));
    }
}
