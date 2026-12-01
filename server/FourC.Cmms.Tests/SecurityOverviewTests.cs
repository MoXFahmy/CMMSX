using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.ApiKeyTests;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.ServiceAccountTests;

namespace FourC.Cmms.Tests;

/// <summary>Settings › Security › Overview (0.30.0).</summary>
public class SecurityOverviewTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Overview = "/api/settings/security/overview";

    private static Task<HttpResponseMessage> Rule(HttpClient c, params string[] groups) => c.PutAsJsonAsync("/api/settings/security/two-step", new { requireFor = groups });

    private static async Task<Guid> RoleAsync(HttpClient c, string name, params string[] permissions) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/roles", new { name, description = "", permissions })));

    /// <summary>A person with a role of their own, signed in once (so a session exists).</summary>
    private static async Task<User> PersonAsync(ApiFixture fx, HttpClient admin, string who, params string[] permissions)
    {
        var email = Addr(who);
        var role = await RoleAsync(admin, $"{who}-{Guid.NewGuid():N}", permissions);
        var user = await Ok(await admin.PostAsJsonAsync("/api/users", new { fullName = who, email, isActive = true, roleIds = new[] { role }, password = Password }));
        var c = fx.Client();
        await Ok(await c.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false }));
        return new User(c, Id(user), email);
    }

    private static Task SetUserAsync(ApiFixture fx, Guid id, Action<AppUser> change) => DbAsync(fx, async db =>
    {
        var u = await db.Users.IgnoreQueryFilters().FirstAsync(x => x.Id == id);
        change(u);
        await db.SaveChangesAsync();
        return 0;
    });

    private static string[] Names(JsonElement list) => [.. list.EnumerateArray().Select(p => p.GetProperty("name").GetString()!)];

    [SkippableFact]
    public async Task Overview_counts_two_step_coverage()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var withTwoStep = await PersonAsync(fx, org.Admin, "Has two-step", Permissions.AssetsView);
        await PersonAsync(fx, org.Admin, "No two-step", Permissions.AssetsView);
        var gone = await PersonAsync(fx, org.Admin, "Deactivated", Permissions.AssetsView);
        await SetUserAsync(fx, withTwoStep.Id, u => u.TwoStepEnabledAt = DateTimeOffset.UtcNow);
        await SetUserAsync(fx, gone.Id, u => u.IsActive = false);
        await ServiceAccountAsync(org.Admin, "Robot", "Viewer");
        await Ok(await Rule(org.Admin, "everyone"));

        var o = await Ok(await org.Admin.GetAsync(Overview));
        var two = o.GetProperty("twoStep");
        // The admin, "Has two-step" and "No two-step": not the deactivated person or the service account.
        Assert.Equal(3, two.GetProperty("people").GetInt32());
        Assert.Equal(1, two.GetProperty("using").GetInt32());
        var group = Assert.Single(two.GetProperty("missingByGroup").EnumerateArray());
        Assert.Equal("everyone", group.GetProperty("group").GetString());
        Assert.Equal(["Admin", "No two-step"], Names(group.GetProperty("people")).Order().ToArray());
        // The administrators table: the admin only, without two-step.
        var admin = Assert.Single(o.GetProperty("administrators").EnumerateArray());
        Assert.Equal(org.AdminId, admin.GetProperty("id").GetGuid());
        Assert.False(admin.GetProperty("twoStep").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, admin.GetProperty("lastSignInAt").ValueKind);
    }

    [SkippableFact]
    public async Task Old_api_keys_flagged_after_90_days()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var account = await ServiceAccountAsync(org.Admin, "SAP integration", "Viewer");
        var (oldId, _) = await KeyAsync(org.Admin, account, name: "Old key");
        var (freshId, _) = await KeyAsync(org.Admin, account, name: "Fresh key");
        var (revokedId, _) = await KeyAsync(org.Admin, account, name: "Revoked key");
        await Ok(await org.Admin.PostAsync($"/api/api-keys/{revokedId}/revoke", null));
        await DbAsync(fx, db => db.ApiKeys.IgnoreQueryFilters().Where(k => k.Id == oldId).ExecuteUpdateAsync(s => s.SetProperty(k => k.CreatedAt, DateTimeOffset.UtcNow.AddDays(-91))));
        await DbAsync(fx, db => db.ApiKeys.IgnoreQueryFilters().Where(k => k.Id == freshId).ExecuteUpdateAsync(s => s.SetProperty(k => k.CreatedAt, DateTimeOffset.UtcNow.AddDays(-89))));

        var keys = (await Ok(await org.Admin.GetAsync(Overview))).GetProperty("apiKeys").EnumerateArray().ToList();
        Assert.Equal(2, keys.Count); // a revoked key isn't listed
        var old = keys.Single(k => k.GetProperty("id").GetGuid() == oldId);
        Assert.True(old.GetProperty("old").GetBoolean());
        Assert.Equal("SAP integration", old.GetProperty("serviceAccount").GetString());
        Assert.False(string.IsNullOrEmpty(old.GetProperty("prefix").GetString()));
        Assert.False(keys.Single(k => k.GetProperty("id").GetGuid() == freshId).GetProperty("old").GetBoolean());
    }

    [SkippableFact]
    public async Task Inactive_after_90_days_or_unused_invitation_after_30()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var now = DateTimeOffset.UtcNow;
        var quiet = await PersonAsync(fx, org.Admin, "Quiet", Permissions.AssetsView);
        var recent = await PersonAsync(fx, org.Admin, "Recent", Permissions.AssetsView);
        var oldInvite = await PersonAsync(fx, org.Admin, "Old invite", Permissions.AssetsView);
        var newInvite = await PersonAsync(fx, org.Admin, "New invite", Permissions.AssetsView);
        var forgotten = await PersonAsync(fx, org.Admin, "Forgotten", Permissions.AssetsView);
        var fresh = await PersonAsync(fx, org.Admin, "Fresh", Permissions.AssetsView);
        var accepted = await PersonAsync(fx, org.Admin, "Accepted", Permissions.AssetsView);
        var acceptedNew = await PersonAsync(fx, org.Admin, "Accepted new", Permissions.AssetsView);
        await SetUserAsync(fx, quiet.Id, u => u.LastLoginAt = now.AddDays(-91));
        await SetUserAsync(fx, recent.Id, u => u.LastLoginAt = now.AddDays(-89));
        await SetUserAsync(fx, oldInvite.Id, u => { u.LastLoginAt = null; u.PasswordHash = null; u.InvitedAt = now.AddDays(-31); });
        await SetUserAsync(fx, newInvite.Id, u => { u.LastLoginAt = null; u.PasswordHash = null; u.InvitedAt = now.AddDays(-29); u.CreatedAt = now.AddDays(-200); });
        // Never signed in to and never invited: counts from when the account was made.
        await SetUserAsync(fx, forgotten.Id, u => { u.LastLoginAt = null; u.InvitedAt = null; u.CreatedAt = now.AddDays(-100); });
        await SetUserAsync(fx, fresh.Id, u => { u.LastLoginAt = null; u.InvitedAt = null; u.CreatedAt = now.AddDays(-5); });

        // Chose a password from the invitation but hasn't signed in yet: not "invitation unused", but quiet like any account never signed in to.
        await SetUserAsync(fx, accepted.Id, u => { u.LastLoginAt = null; u.InvitedAt = now.AddDays(-31); u.CreatedAt = now.AddDays(-100); });
        await SetUserAsync(fx, acceptedNew.Id, u => { u.LastLoginAt = null; u.InvitedAt = now.AddDays(-31); u.CreatedAt = now.AddDays(-5); });

        var rows = (await Ok(await org.Admin.GetAsync(Overview))).GetProperty("inactive").EnumerateArray().ToDictionary(r => r.GetProperty("name").GetString()!);
        Assert.Equal(["Accepted", "Forgotten", "Old invite", "Quiet"], rows.Keys.Order().ToArray());
        Assert.Equal("no-sign-in", rows["Quiet"].GetProperty("kind").GetString());
        Assert.Equal("invitation", rows["Old invite"].GetProperty("kind").GetString());
        Assert.NotEqual(JsonValueKind.Null, rows["Old invite"].GetProperty("invitedAt").ValueKind);
        Assert.Equal("no-sign-in", rows["Accepted"].GetProperty("kind").GetString());
        Assert.Equal("no-sign-in", rows["Forgotten"].GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, rows["Forgotten"].GetProperty("lastSignInAt").ValueKind);
    }

    [SkippableFact]
    public async Task Signed_in_without_required_two_step_listed_and_signed_out()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var covered = await PersonAsync(fx, org.Admin, "Covered", Permissions.UsersManage);
        var covered2 = await PersonAsync(fx, org.Admin, "Covered with two-step", Permissions.UsersManage);
        var outside = await PersonAsync(fx, org.Admin, "Outside", Permissions.AssetsView);
        await SetUserAsync(fx, covered2.Id, u => u.TwoStepEnabledAt = DateTimeOffset.UtcNow);
        // No rule yet: nobody is listed.
        Assert.Empty((await Ok(await org.Admin.GetAsync(Overview))).GetProperty("signedInWithoutTwoStep").EnumerateArray());
        await Ok(await Rule(org.Admin, "administrators"));

        var listed = (await Ok(await org.Admin.GetAsync(Overview))).GetProperty("signedInWithoutTwoStep");
        Assert.Equal(["Admin", "Covered"], Names(listed).Order().ToArray());

        var done = await Ok(await org.Admin.PostAsync("/api/settings/security/sign-out-uncovered", null));
        // R56: the administrator who pressed it stays signed in, and stays listed.
        Assert.Equal(1, done.GetProperty("signedOut").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await org.Admin.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(["Admin"], Names((await Ok(await org.Admin.GetAsync(Overview))).GetProperty("signedInWithoutTwoStep")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await covered.Client.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await covered2.Client.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await outside.Client.GetAsync("/api/auth/me")).StatusCode);
        // One activity entry for each person signed out.
        var events = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().Where(a => a.Action == "SignedOutEverywhere" && a.TenantId == org.Tenant).Select(a => a.EntityId).ToListAsync());
        Assert.Equal([covered.Id], events);
    }

    [SkippableFact]
    public async Task Access_review_due_three_months_after_sign_off_and_never_reviewed_is_not_overdue()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var none = (await Ok(await org.Admin.GetAsync(Overview))).GetProperty("accessReview");
        Assert.Equal(JsonValueKind.Null, none.GetProperty("lastSignedOffAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, none.GetProperty("dueOn").ValueKind);
        Assert.False(none.GetProperty("overdue").GetBoolean());

        var signed = DateTimeOffset.UtcNow.AddMonths(-4);
        await DbAsync(fx, async db =>
        {
            db.AccessReviews.Add(new AccessReview { TenantId = org.Tenant, StartedAt = signed.AddDays(-1), StartedById = org.AdminId, StartedByName = "Admin", SignedOffAt = signed, Rows = "[]" });
            // A review begun and never signed doesn't count.
            db.AccessReviews.Add(new AccessReview { TenantId = org.Tenant, StartedAt = DateTimeOffset.UtcNow, StartedById = org.AdminId, StartedByName = "Admin", Rows = "[]" });
            return await db.SaveChangesAsync();
        });
        var late = (await Ok(await org.Admin.GetAsync(Overview))).GetProperty("accessReview");
        Assert.Equal(DateOnly.FromDateTime(signed.UtcDateTime).AddMonths(3).ToString("yyyy-MM-dd"), late.GetProperty("dueOn").GetString());
        Assert.True(late.GetProperty("overdue").GetBoolean());

        await DbAsync(fx, db => db.AccessReviews.IgnoreQueryFilters().Where(r => r.SignedOffAt != null).ExecuteUpdateAsync(s => s.SetProperty(r => r.SignedOffAt, DateTimeOffset.UtcNow.AddMonths(-1))));
        Assert.False((await Ok(await org.Admin.GetAsync(Overview))).GetProperty("accessReview").GetProperty("overdue").GetBoolean());
    }

    [SkippableFact]
    public async Task Limited_admin_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var siteAdmin = await UserAsync(fx, org.Admin, "Administrator", siteIds: [org.Site]);
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        var refused = await siteAdmin.Client.GetAsync(Overview);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(SecurityOverview.OnlyEverySite, (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await siteAdmin.Client.PostAsync("/api/settings/security/sign-out-uncovered", null)).StatusCode);
        // Without settings.manage it is the usual refusal.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync(Overview)).StatusCode);
    }

    [SkippableFact]
    public async Task Another_organization_never_appears_or_is_touched()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var other = await OrgAsync(fx, emailOn: false);
        await ServiceAccountAsync(other.Admin, "Other robot", "Viewer");
        var otherAccount = await ServiceAccountAsync(other.Admin, "Other robot 2", "Viewer");
        await KeyAsync(other.Admin, otherAccount, name: "Other key");
        var otherPerson = await PersonAsync(fx, other.Admin, "Other person", Permissions.UsersManage);
        await Ok(await org.Admin.PutAsJsonAsync("/api/settings/security/two-step", new { requireFor = new[] { "everyone" } }));
        await Ok(await other.Admin.PutAsJsonAsync("/api/settings/security/two-step", new { requireFor = new[] { "everyone" } }));
        await SetUserAsync(fx, otherPerson.Id, u => u.LastLoginAt = DateTimeOffset.UtcNow.AddDays(-200));

        var o = await Ok(await org.Admin.GetAsync(Overview));
        Assert.Equal(1, o.GetProperty("twoStep").GetProperty("people").GetInt32());
        Assert.Empty(o.GetProperty("apiKeys").EnumerateArray());
        Assert.Empty(o.GetProperty("inactive").EnumerateArray());
        Assert.Equal(["Admin"], Names(o.GetProperty("signedInWithoutTwoStep")));
        Assert.DoesNotContain("Other", string.Join(",", Names(o.GetProperty("administrators"))));

        Assert.Equal(0, (await Ok(await org.Admin.PostAsync("/api/settings/security/sign-out-uncovered", null))).GetProperty("signedOut").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await otherPerson.Client.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.Admin.GetAsync("/api/auth/me")).StatusCode);
    }
}
