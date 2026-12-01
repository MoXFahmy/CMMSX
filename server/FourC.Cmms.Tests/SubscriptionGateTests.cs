using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.ServiceAccountTests;

namespace FourC.Cmms.Tests;

/// <summary>Read-only and suspended organizations (0.29.4): changes are refused while read-only, and a suspended person is told why only with the right password.</summary>
public class SubscriptionGateTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static DateOnly Utc => DateOnly.FromDateTime(DateTime.UtcNow);

    private static object Asset(Guid site, string name = "Pump") => new { name, siteId = site, status = "Active", criticality = "High", warrantyType = "None" };

    private async Task<SubscriptionState> MoveAsync(Guid tenant, Action<Tenant> change)
    {
        await DbAsync(fx, async db =>
        {
            var t = await db.Tenants.FirstAsync(x => x.Id == tenant);
            change(t);
            await db.SaveChangesAsync();
            return 0;
        });
        using var scope = fx.Factory!.Services.CreateScope();
        return await Subscriptions.ApplyAsync(scope.ServiceProvider, tenant, DateTimeOffset.UtcNow, "CMX", null, CancellationToken.None);
    }

    [SkippableFact]
    public async Task Read_only_refuses_changes_but_allows_reading()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var asset = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site))));
        var person = await UserAsync(fx, org.Admin, "Technician");
        Assert.Equal(SubscriptionState.ReadOnly, await MoveAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-2)));

        var refused = await org.Admin.PutAsJsonAsync($"/api/assets/{asset}", Asset(org.Site, "Renamed"));

        Assert.Equal((HttpStatusCode)423, refused.StatusCode);
        Assert.Equal("read-only", refused.Headers.GetValues("X-Subscription").Single());
        var body = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("subscription-read-only", body.GetProperty("code").GetString());
        Assert.Equal(423, body.GetProperty("status").GetInt32());
        Assert.Equal("Your CMX subscription has ended, so nothing can be changed. You can still view and export your data.", body.GetProperty("title").GetString());
        Assert.Equal((HttpStatusCode)423, (await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site, "New"))).StatusCode);
        Assert.Equal("Pump", (await Ok(await org.Admin.GetAsync($"/api/assets/{asset}"))).GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.OK, (await org.Admin.GetAsync("/api/assets")).StatusCode);
        // Not refused: password, sign-out, and phones and sign-ins.
        var change = await org.Admin.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = "wrong", newPassword = "Passw0rd!y" });
        Assert.NotEqual((HttpStatusCode)423, change.StatusCode);
        Assert.NotEqual((HttpStatusCode)423, (await org.Admin.DeleteAsync($"/api/users/{org.AdminId}/devices/{Guid.NewGuid()}")).StatusCode);
        // An administrator can still force someone out (0.30.0).
        await Ok(await org.Admin.PostAsJsonAsync($"/api/users/{person.Id}/sign-out-everywhere", new { resetTwoStep = false, mustChangePassword = false }));
        Assert.Equal(HttpStatusCode.Unauthorized, (await person.Client.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await org.Admin.PostAsync("/api/auth/logout", null)).StatusCode);
    }

    [SkippableFact]
    public async Task Read_only_still_prints_labels()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var asset = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site))));
        Assert.Equal(SubscriptionState.ReadOnly, await MoveAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-2)));

        // Labels are made from what is stored; nothing is saved, so the read-only organization can still print them.
        var labels = await Ok(await org.Admin.PostAsJsonAsync("/api/labels", new { type = "asset", ids = new[] { asset } }));

        Assert.Equal(asset, Id(Assert.Single(labels.EnumerateArray())));
        Assert.Equal((HttpStatusCode)423, (await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site, "New"))).StatusCode);
    }

    [SkippableFact]
    public async Task A_suspended_organization_refuses_changes_whatever_session_is_left()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var asset = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site))));
        // The state is set directly (without ending sessions): the gate itself must stop a request that still arrives with a valid sign-in.
        await DbAsync(fx, async db => { (await db.Tenants.FirstAsync(t => t.Id == org.Tenant)).State = SubscriptionState.Suspended; await db.SaveChangesAsync(); return 0; });
        SubscriptionGate.Invalidate(fx.Factory!.Services.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>(), org.Tenant);

        var refused = await org.Admin.PutAsJsonAsync($"/api/assets/{asset}", Asset(org.Site, "Renamed"));

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        var body = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("subscription-ended", body.GetProperty("code").GetString());
        Assert.Equal("This organization's CMX subscription has ended. Contact CWorks.", body.GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site, "New"))).StatusCode);
        // Signing out is still allowed.
        Assert.Equal(HttpStatusCode.OK, (await org.Admin.PostAsync("/api/auth/logout", null)).StatusCode);
    }

    [SkippableFact]
    public async Task Renewal_lifts_the_refusal_at_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await MoveAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-2));
        Assert.Equal((HttpStatusCode)423, (await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site))).StatusCode);

        await MoveAsync(org.Tenant, t => t.EndsOn = Utc.AddYears(1));

        await Ok(await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site)));
    }

    [SkippableFact]
    public async Task Read_only_applies_to_api_keys_too()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var account = await ServiceAccountAsync(org.Admin, "Writer", "Administrator");
        var (_, key) = await ApiKeyTests.KeyAsync(org.Admin, account);
        var c = ApiKeyTests.KeyClient(fx, key);
        await Ok(await c.PostAsJsonAsync("/api/assets", Asset(org.Site)));
        await MoveAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-2));

        var refused = await c.PostAsJsonAsync("/api/assets", Asset(org.Site, "Again"));

        Assert.Equal((HttpStatusCode)423, refused.StatusCode);
        Assert.Equal("read-only", refused.Headers.GetValues("X-Subscription").Single());
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/assets")).StatusCode);
    }

    [SkippableFact]
    public async Task Me_reports_the_subscription()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await MoveAsync(org.Tenant, t => t.EndsOn = new DateOnly(2027, 3, 1));
        var active = (await Ok(await org.Admin.GetAsync("/api/auth/me"))).GetProperty("subscription");
        Assert.Equal("Active", active.GetProperty("state").GetString());
        Assert.Equal("2027-03-01", active.GetProperty("endsOn").GetString());
        Assert.Equal("2027-03-15", active.GetProperty("readOnlyUntil").GetString());

        await MoveAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-2));

        var readOnly = (await Ok(await org.Admin.GetAsync("/api/auth/me"))).GetProperty("subscription");
        Assert.Equal("ReadOnly", readOnly.GetProperty("state").GetString());
        Assert.Equal(Iso(Utc.AddDays(-2)), readOnly.GetProperty("endsOn").GetString());
        Assert.Equal(Iso(Utc.AddDays(12)), readOnly.GetProperty("readOnlyUntil").GetString());
    }

    [SkippableFact]
    public async Task Me_has_no_dates_without_an_end()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);

        var sub = (await Ok(await org.Admin.GetAsync("/api/auth/me"))).GetProperty("subscription");

        Assert.Equal("Active", sub.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, sub.GetProperty("endsOn").ValueKind);
        Assert.Equal(JsonValueKind.Null, sub.GetProperty("readOnlyUntil").ValueKind);
    }

    [SkippableFact]
    public async Task Suspended_sign_in_says_why_only_with_the_right_password()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var person = await UserAsync(fx, org.Admin, "Viewer");
        Assert.Equal(SubscriptionState.Suspended, await MoveAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-20)));
        var anon = fx.Client();

        var right = await anon.PostAsJsonAsync("/api/auth/login", new { email = person.Email, password = Password, rememberMe = false });
        var rightBody = JsonDocument.Parse(await right.Content.ReadAsStringAsync()).RootElement;
        var wrong = await anon.PostAsJsonAsync("/api/auth/login", new { email = person.Email, password = "Not-the-one-1", rememberMe = false });
        var unknown = await anon.PostAsJsonAsync("/api/auth/login", new { email = Addr("nobody"), password = Password, rememberMe = false });
        var renew = await anon.PostAsJsonAsync("/api/auth/renew-password", new { email = person.Email, password = Password, newPassword = "Passw0rd!z", rememberMe = false });

        Assert.Equal(HttpStatusCode.Forbidden, right.StatusCode);
        Assert.Equal("subscription-ended", rightBody.GetProperty("code").GetString());
        Assert.Equal("This organization's CMX subscription has ended. Contact CWorks.", rightBody.GetProperty("title").GetString());
        Assert.False(right.Headers.Contains("Set-Cookie")); // no session
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal("Invalid email or password.", JsonDocument.Parse(await wrong.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, renew.StatusCode); // same for the renewal form
        Assert.Equal("subscription-ended", JsonDocument.Parse(await renew.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString());
        Assert.Equal(0, await DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().CountAsync(s => s.UserId == person.Id && s.RevokedAt == null)));
        // Wrong password on the renewal form: the usual refusal.
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsJsonAsync("/api/auth/renew-password", new { email = person.Email, password = "Not-the-one-1", newPassword = "Passw0rd!z", rememberMe = false })).StatusCode);
    }

    [SkippableFact]
    public async Task A_switched_off_active_organization_still_answers_like_an_unknown_address()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var person = await UserAsync(fx, org.Admin, "Viewer");
        await MoveAsync(org.Tenant, t => t.IsActive = false); // switched off while Active: no hint

        var r = await fx.Client().PostAsJsonAsync("/api/auth/login", new { email = person.Email, password = Password, rememberMe = false });

        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    [SkippableFact]
    public async Task Refusal_has_Arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var person = await UserAsync(fx, org.Admin, "Viewer");
        var asset = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site))));
        await MoveAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-2));
        var put = new HttpRequestMessage(HttpMethod.Put, $"/api/assets/{asset}") { Content = JsonContent.Create(Asset(org.Site, "x")) };
        put.Headers.AcceptLanguage.ParseAdd("ar");

        var refused = await org.Admin.SendAsync(put);

        Assert.Equal((HttpStatusCode)423, refused.StatusCode);
        Assert.Equal("انتهى اشتراكك في CMX، لذلك لا يمكن تغيير أي شيء. ما زال بإمكانك عرض بياناتك وتصديرها.",
            JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());

        await MoveAsync(org.Tenant, t => t.EndsOn = Utc.AddDays(-20));
        var login = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = JsonContent.Create(new { email = person.Email, password = Password, rememberMe = false }) };
        login.Headers.AcceptLanguage.ParseAdd("ar");
        var ended = await fx.Client().SendAsync(login);
        Assert.Equal(HttpStatusCode.Forbidden, ended.StatusCode);
        Assert.Equal("انتهى اشتراك هذه المنشأة في CMX. تواصل مع CWorks.", JsonDocument.Parse(await ended.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
    }
}
