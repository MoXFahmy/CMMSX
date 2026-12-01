using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>Who must use two-step sign-in (0.30.0): groups follow permissions, never role names.</summary>
public class TwoStepRuleTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static HashSet<string> Perms(params string[] p) => [.. p];

    private static Task<HttpResponseMessage> Set(HttpClient c, params string[] groups) => c.PutAsJsonAsync("/api/settings/security/two-step", new { requireFor = groups });

    private static async Task<Guid> RoleAsync(HttpClient c, string name, params string[] permissions) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/roles", new { name, description = "", permissions })));

    private static async Task<User> PersonAsync(ApiFixture fx, HttpClient admin, Guid role, string who)
    {
        var email = Addr(who);
        var user = await Ok(await admin.PostAsJsonAsync("/api/users", new { fullName = who, email, isActive = true, roleIds = new[] { role }, password = Password }));
        var c = fx.Client();
        await Ok(await c.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false }));
        return new User(c, Id(user), email);
    }

    [Fact]
    public void Groups_follow_permissions_not_role_names()
    {
        // A custom role holding only purchasing.create is a buyer, not an administrator.
        var buyer = Perms(Permissions.PurchasingCreate);
        Assert.True(TwoStepRules.Covers(TwoStepGroups.Buyers, buyer));
        Assert.False(TwoStepRules.Covers(TwoStepGroups.Administrators, buyer));
        Assert.False(TwoStepRules.Covers(TwoStepGroups.Approvers, buyer));
        Assert.True(TwoStepRules.Covers(TwoStepGroups.Administrators, Perms(Permissions.UsersManage)));
        Assert.True(TwoStepRules.Covers(TwoStepGroups.Administrators, Perms(Permissions.SettingsManage)));
        Assert.True(TwoStepRules.Covers(TwoStepGroups.Approvers, Perms(Permissions.PurchasingApprove)));
        Assert.True(TwoStepRules.Covers(TwoStepGroups.Approvers, Perms(Permissions.PurchasingApproveRequests)));
        Assert.True(TwoStepRules.Covers(TwoStepGroups.Administrators | TwoStepGroups.Buyers, buyer));
        Assert.False(TwoStepRules.Covers(TwoStepGroups.None, Perms(Permissions.UsersManage, Permissions.PurchasingCreate)));
    }

    [Fact]
    public void Everyone_covers_requesters() =>
        Assert.True(TwoStepRules.Covers(TwoStepGroups.Everyone, Perms()));

    [SkippableFact]
    public async Task Service_accounts_never_covered()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        // Made (and signed in) before the rule: since 0.30.0's sign-in gate, a covered person's sign-in asks for two-step first.
        var service = await PersonAsync(fx, org.Admin, await RoleAsync(org.Admin, "Robot", Permissions.UsersManage), "robot");
        await Ok(await Set(org.Admin, "everyone"));
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == service.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsServiceAccount, true)));
        var (admin, robot) = await DbAsync(fx, async db =>
        {
            var perms = new PermissionService(new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()),
                fx.Factory!.Services.GetRequiredService<IServiceScopeFactory>());
            var a = await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == org.AdminId);
            var r = await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == service.Id);
            return (await TwoStepRules.RequiredAsync(db, perms, a, default), await TwoStepRules.RequiredAsync(db, perms, r, default));
        });
        Assert.True(admin);
        Assert.False(robot);
        // The preview counts only people: the admin alone.
        var preview = await Ok(await org.Admin.PostAsJsonAsync("/api/settings/security/two-step/preview", new { requireFor = new[] { "everyone" } }));
        Assert.Equal(1, preview.GetProperty("asked").GetInt32());
    }

    [SkippableFact]
    public async Task Preview_counts_people_without_two_step()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var buyerRole = await RoleAsync(org.Admin, "Buyer only", Permissions.PurchasingCreate);
        var one = await PersonAsync(fx, org.Admin, buyerRole, "buyer-one");
        var two = await PersonAsync(fx, org.Admin, buyerRole, "buyer-two");
        await PersonAsync(fx, org.Admin, await RoleAsync(org.Admin, "View only", Permissions.PurchasingView), "viewer");

        var buyers = await Ok(await org.Admin.PostAsJsonAsync("/api/settings/security/two-step/preview", new { requireFor = new[] { "buyers" } }));
        // The Administrator role holds every permission, so the admin is a buyer too.
        Assert.Equal((3, 0), (buyers.GetProperty("asked").GetInt32(), buyers.GetProperty("already").GetInt32()));

        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == one.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.TwoStepEnabledAt, DateTimeOffset.UtcNow)));
        buyers = await Ok(await org.Admin.PostAsJsonAsync("/api/settings/security/two-step/preview", new { requireFor = new[] { "buyers" } }));
        Assert.Equal((2, 1), (buyers.GetProperty("asked").GetInt32(), buyers.GetProperty("already").GetInt32()));

        var admins = await Ok(await org.Admin.PostAsJsonAsync("/api/settings/security/two-step/preview", new { requireFor = new[] { "administrators" } }));
        Assert.Equal((1, 0), (admins.GetProperty("asked").GetInt32(), admins.GetProperty("already").GetInt32()));
        // Everyone: admin + 2 buyers + viewer.
        var all = await Ok(await org.Admin.PostAsJsonAsync("/api/settings/security/two-step/preview", new { requireFor = new[] { "everyone" } }));
        Assert.Equal((3, 1), (all.GetProperty("asked").GetInt32(), all.GetProperty("already").GetInt32()));
        // Nothing is saved by a preview.
        Assert.Empty((await Ok(await org.Admin.GetAsync("/api/settings/security/two-step"))).GetProperty("requireFor").EnumerateArray());

        // A passkey is two-step, as at sign-in and on the Overview (E6), even with no switch-on date recorded.
        using var key = new SoftPasskey();
        var options = await Ok(await two.Client.PostAsJsonAsync("/api/auth/me/passkeys/options", new { password = Password }));
        await Ok(await two.Client.PostAsJsonAsync("/api/auth/me/passkeys", new { credentialJson = key.Create(options), name = "Laptop" }));
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == two.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.TwoStepEnabledAt, (DateTimeOffset?)null)));
        buyers = await Ok(await org.Admin.PostAsJsonAsync("/api/settings/security/two-step/preview", new { requireFor = new[] { "buyers" } }));
        Assert.Equal((1, 2), (buyers.GetProperty("asked").GetInt32(), buyers.GetProperty("already").GetInt32()));
    }

    [SkippableFact]
    public async Task Saving_logs_each_change()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var saved = await Ok(await Set(org.Admin, "administrators", "everyone", "buyers"));
        // "Everyone" covers all the others, so it is kept alone.
        Assert.Equal(["everyone"], saved.GetProperty("requireFor").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(["everyone"], (await Ok(await org.Admin.GetAsync("/api/settings/security/two-step"))).GetProperty("requireFor").EnumerateArray().Select(e => e.GetString()).ToArray());
        await Ok(await Set(org.Admin, "everyone")); // unchanged: no second entry
        await Ok(await Set(org.Admin, "approvers", "administrators"));
        var rows = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().Where(a => a.TenantId == org.Tenant && a.EntityType == "Tenant" && a.Action == "SettingsChanged")
            .OrderBy(a => a.Timestamp).Select(a => a.Changes).ToListAsync());
        var mine = rows.Where(c => c != null && c.Contains("security.requireTwoStepFor")).ToList();
        Assert.Equal(2, mine.Count);
        Assert.Contains("everyone", mine[0]);
        Assert.Contains("administrators", mine[1]);
        // A group CMX doesn't have is refused.
        Assert.Contains("Choose who must use two-step sign-in from the list.", await Bad(await Set(org.Admin, "bosses")));
        // So is no list at all (D7): only an empty list means nobody, and the rule saved stays.
        Assert.Contains("Choose who must use two-step sign-in from the list.", await Bad(await org.Admin.PutAsJsonAsync("/api/settings/security/two-step", new { requireFor = (string[]?)null })));
        Assert.Contains("Choose who must use two-step sign-in from the list.", await Bad(await org.Admin.PutAsJsonAsync("/api/settings/security/two-step", new { })));
        Assert.Equal(["administrators", "approvers"], (await Ok(await org.Admin.GetAsync("/api/settings/security/two-step"))).GetProperty("requireFor").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Empty((await Ok(await Set(org.Admin))).GetProperty("requireFor").EnumerateArray()); // an empty list: nobody
    }

    [SkippableFact]
    public async Task Saving_the_password_rules_keeps_the_two_step_groups()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await Set(org.Admin, "approvers", "buyers"));
        await DbAsync(fx, async db =>
        {
            var t = await db.Tenants.IgnoreQueryFilters().FirstAsync(t => t.Id == org.Tenant);
            var s = t.Settings; s.Security.AllowedNetworks = ["10.0.0.0/8"]; s.Security.IdleMinutes = 60; s.Security.SignInAlerts = true; t.Settings = s;
            db.Entry(t).Property(x => x.Settings).IsModified = true;
            return await db.SaveChangesAsync();
        });
        await Ok(await PasswordRuleTests.SetSecurity(org.Admin, min: 10, history: 2));
        var two = await Ok(await org.Admin.GetAsync("/api/settings/security/two-step"));
        Assert.Equal(["approvers", "buyers"], two.GetProperty("requireFor").EnumerateArray().Select(e => e.GetString()).ToArray());
        var kept = await DbAsync(fx, async db => (await db.Tenants.IgnoreQueryFilters().AsNoTracking().FirstAsync(t => t.Id == org.Tenant)).Settings.Security);
        Assert.Equal((10, 2, 60, true), (kept.PasswordMinLength, kept.PasswordHistory, kept.IdleMinutes, kept.SignInAlerts));
        Assert.Equal(["10.0.0.0/8"], kept.AllowedNetworks);
        Assert.Equal(TwoStepGroups.Approvers | TwoStepGroups.Buyers, kept.RequireTwoStepFor);
    }

    [SkippableFact]
    public async Task Rules_need_the_settings_permission()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var tech = await UserAsync(fx, org.Admin, "Technician");
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await Set(tech.Client, "everyone")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await tech.Client.GetAsync("/api/settings/security/two-step")).StatusCode);
    }

    [SkippableFact]
    public async Task Nudge_weekly_only_for_settings_admins_while_nobody_required()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        static JsonElement Step(JsonElement me) => me.GetProperty("twoStep");
        var me = await Ok(await org.Admin.GetAsync("/api/auth/me"));
        Assert.Equal((false, false, true), (Step(me).GetProperty("enabled").GetBoolean(), Step(me).GetProperty("required").GetBoolean(), Step(me).GetProperty("nudge").GetBoolean()));

        // Not for people without settings.manage.
        var tech = await UserAsync(fx, org.Admin, "Technician");
        Assert.False(Step(await Ok(await tech.Client.GetAsync("/api/auth/me"))).GetProperty("nudge").GetBoolean());

        // Dismissed: quiet for a week, then back.
        await Ok(await org.Admin.PostAsync("/api/auth/me/two-step/nudge-seen", null));
        Assert.False(Step(await Ok(await org.Admin.GetAsync("/api/auth/me"))).GetProperty("nudge").GetBoolean());
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.TwoStepNudgedAt, DateTimeOffset.UtcNow.AddDays(-8))));
        Assert.True(Step(await Ok(await org.Admin.GetAsync("/api/auth/me"))).GetProperty("nudge").GetBoolean());

        // An administrator who already uses two-step is exactly who should set the organization's rule.
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.TwoStepEnabledAt, DateTimeOffset.UtcNow)));
        var enabledMe = Step(await Ok(await org.Admin.GetAsync("/api/auth/me")));
        Assert.Equal((true, true), (enabledMe.GetProperty("enabled").GetBoolean(), enabledMe.GetProperty("nudge").GetBoolean()));

        // Once the organization requires anybody, the banner is not needed: the sign-in itself asks.
        await Ok(await Set(org.Admin, "buyers"));
        var after = Step(await Ok(await org.Admin.GetAsync("/api/auth/me")));
        Assert.False(after.GetProperty("nudge").GetBoolean());
        Assert.True(after.GetProperty("required").GetBoolean()); // the Administrator role holds every permission, so it is a buyer too
        // A technician holds none of the group permissions, so is not made to until everyone is.
        Assert.False(Step(await Ok(await tech.Client.GetAsync("/api/auth/me"))).GetProperty("required").GetBoolean());
        await Ok(await Set(org.Admin, "everyone"));
        Assert.True(Step(await Ok(await tech.Client.GetAsync("/api/auth/me"))).GetProperty("required").GetBoolean());
    }
}
