using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.ApiKeyTests;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.ServiceAccountTests;

namespace FourC.Cmms.Tests;

/// <summary>Allowed networks (0.30.0, design §6.5 and D8): the visitor's address comes from a proxy header, as with the per-address limits.</summary>
public sealed class OrgNetworkFixture : ApiFixture
{
    protected override void Configure(IWebHostBuilder b) => b.UseSetting("Abuse:ViewerAddressHeader", "CloudFront-Viewer-Address");
}

/// <summary>
/// Office users can reach an organization only from its allowed networks (D8: the rule follows the person, on every device, web or Android app);
/// technicians and requesters never. The session isn't ended by a refusal, so coming back inside carries on.
/// </summary>
public class OrgNetworkTests(OrgNetworkFixture fx) : IClassFixture<OrgNetworkFixture>
{
    private const string Header = "CloudFront-Viewer-Address";
    private const string Inside = "203.0.113.20";
    private const string Outside = "198.51.100.77";
    private const string Office = "203.0.113.0/24";
    private const string AndroidUa = "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Mobile Safari/537.36 4CCMMS-Android/0.4.0";
    private const string Wrong = "Invalid email or password.";
    private const string NotAllowed = "Sign-in to this organization isn't allowed from your network. Ask your administrator.";
    private const string CantTell = "CMX can't tell your address, so this list can't be saved safely.";

    /// <summary>Seen from <paramref name="address"/> from now on (null: no address header at all).</summary>
    private static T From<T>(T client, string? address) where T : HttpClient
    {
        client.DefaultRequestHeaders.Remove(Header);
        if (address is not null) client.DefaultRequestHeaders.Add(Header, $"{address}:41234");
        return client;
    }

    private static Task<HttpResponseMessage> SaveAsync(HttpClient c, string[] ranges, bool coverApiKeys = false) =>
        c.PutAsJsonAsync("/api/settings/security/networks", new { ranges, coverApiKeys });

    private static Task<HttpResponseMessage> LoginAsync(HttpClient c, string email, string password = Password) =>
        c.PostAsJsonAsync("/api/auth/login", new { email, password, rememberMe = false });

    private static async Task<JsonElement> Problem(HttpResponseMessage r, HttpStatusCode status, string? code = null)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode}: {body}");
        var json = JsonDocument.Parse(body).RootElement.Clone();
        if (code is not null) Assert.Equal(code, json.GetProperty("code").GetString());
        return json;
    }

    private static bool Refused(HttpResponseMessage r) => r.StatusCode == HttpStatusCode.Forbidden && r.Headers.Contains("X-Network-Refused");

    /// <summary>An organization whose administrator has saved <see cref="Office"/> (and is inside it); the administrator is an office user.</summary>
    private async Task<Loop.Org> LockedOrgAsync(bool coverApiKeys = false)
    {
        var org = await OrgAsync(fx, emailOn: false);
        From(org.Admin, Inside);
        await Ok(await SaveAsync(org.Admin, [Office], coverApiKeys));
        return org;
    }

    [SkippableFact]
    public async Task Empty_list_changes_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var settings = await Ok(await From(org.Admin, Outside).GetAsync("/api/settings/security/networks"));
        Assert.Empty(settings.GetProperty("ranges").EnumerateArray());
        Assert.False(settings.GetProperty("coverApiKeys").GetBoolean());
        Assert.Equal(Outside, settings.GetProperty("yourAddress").GetString());
        // From anywhere, even an address CMX can't see, nothing is refused and nobody is asked.
        await Ok(await org.Admin.GetAsync("/api/auth/me"));
        await Ok(await From(org.Admin, null).GetAsync("/api/auth/me"));
        await Ok(await LoginAsync(From(fx.Client(), null), org.AdminEmail, "Passw0rd!x"));
        await Ok(await From(org.Admin, "2001:db8::5").GetAsync("/api/assets"));
        // Clearing a list that was saved puts everything back.
        await Ok(await SaveAsync(From(org.Admin, Inside), [Office]));
        Assert.True(Refused(await From(org.Admin, Outside).GetAsync("/api/assets")));
        await Ok(await SaveAsync(From(org.Admin, Inside), []));
        await Ok(await From(org.Admin, Outside).GetAsync("/api/assets"));
    }

    [SkippableFact]
    public async Task Office_user_outside_refused_after_password()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var office = await UserAsync(fx, org.Admin, "Administrator");
        await Ok(await SaveAsync(From(org.Admin, Inside), [Office]));
        var c = From(fx.Client(), Outside);
        // A wrong password from outside learns nothing about the list.
        var wrong = await Problem(await LoginAsync(c, office.Email, "not-the-password"), HttpStatusCode.Unauthorized);
        Assert.Equal(Wrong, wrong.GetProperty("title").GetString());
        var unknown = await Problem(await LoginAsync(c, Addr("nobody")), HttpStatusCode.Unauthorized);
        Assert.Equal(Wrong, unknown.GetProperty("title").GetString());
        // The right password from outside is refused, with no session.
        var refused = await Problem(await LoginAsync(c, office.Email), HttpStatusCode.Forbidden, "network");
        Assert.Equal(NotAllowed, refused.GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        // The renew-password route obeys the same rule.
        var renew = await c.PostAsJsonAsync("/api/auth/renew-password", new { email = office.Email, password = Password, newPassword = "Another0ne!x" });
        await Problem(renew, HttpStatusCode.Forbidden, "network");
        // From inside the same sign-in works; the refusal is in the activity log, without any address.
        await Ok(await LoginAsync(From(fx.Client(), Inside), office.Email));
        var events = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.EntityType == "AppUser" && a.EntityId == office.Id).ToListAsync());
        var refusals = events.Where(e => e.Action == "SignInRefusedNetwork").ToList();
        Assert.Equal(2, refusals.Count); // the login and the renewal; the wrong passwords weren't this person's refusal
        foreach (var e in refusals)
        {
            Assert.DoesNotContain(Outside, e.Changes ?? "");
            Assert.DoesNotContain(Inside, e.Changes ?? "");
        }
    }

    [SkippableFact]
    public async Task Technician_outside_allowed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var tech = await UserAsync(fx, org.Admin, "Technician");
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        await Ok(await SaveAsync(From(org.Admin, Inside), [Office]));
        foreach (var person in new[] { tech, viewer })
        {
            var c = From(fx.Client(), Outside);
            await Ok(await LoginAsync(c, person.Email));
            await Ok(await c.GetAsync("/api/auth/me"));
            Assert.False(Refused(await c.GetAsync("/api/tech/bundle")));
        }
    }

    [SkippableFact]
    public async Task Office_user_on_phone_outside_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var office = await UserAsync(fx, org.Admin, "Administrator");
        await Ok(await SaveAsync(From(org.Admin, Inside), [Office]));
        // D8: the rule follows the person, not the device. The Android app is no way round it.
        var phone = From(fx.Client(), Outside);
        phone.DefaultRequestHeaders.UserAgent.ParseAdd(AndroidUa);
        await Problem(await phone.PostAsJsonAsync("/api/auth/login", new { email = office.Email, password = Password, rememberMe = true, technician = true }), HttpStatusCode.Forbidden, "network");
        // A phone already signed in from inside, then outside (mobile data): refused too, not signed out.
        var signedIn = From(fx.Client(), Inside);
        signedIn.DefaultRequestHeaders.UserAgent.ParseAdd(AndroidUa);
        await Ok(await signedIn.PostAsJsonAsync("/api/auth/login", new { email = office.Email, password = Password, rememberMe = true, technician = true }));
        From(signedIn, Outside);
        Assert.True(Refused(await signedIn.GetAsync("/api/auth/me")));
        await Ok(await From(signedIn, Inside).GetAsync("/api/auth/me"));
    }

    [SkippableFact]
    public async Task Signed_in_request_from_outside_refused_not_ended()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await LockedOrgAsync();
        await Ok(await org.Admin.GetAsync("/api/assets"));
        var outside = await From(org.Admin, Outside).GetAsync("/api/assets");
        Assert.True(Refused(outside), $"{(int)outside.StatusCode}");
        Assert.Contains("X-Network-Refused", outside.Headers.Select(h => h.Key));
        Assert.Equal("1", outside.Headers.GetValues("X-Network-Refused").Single());
        // Sign-out still works from outside, and so does anything anonymous.
        var anonymous = await From(fx.Client(), Outside).GetAsync("/api/auth/options");
        Assert.Equal(HttpStatusCode.OK, anonymous.StatusCode);
        // The session wasn't ended: back inside, the same cookie works.
        await Ok(await From(org.Admin, Inside).GetAsync("/api/assets"));
        Assert.True(Refused(await From(org.Admin, null).GetAsync("/api/assets"))); // an address CMX can't see counts as outside
        var logout = await From(org.Admin, Outside).PostAsync("/api/auth/logout", null);
        Assert.True(logout.IsSuccessStatusCode, $"{(int)logout.StatusCode}");
        Assert.Equal(HttpStatusCode.Unauthorized, (await From(org.Admin, Inside).GetAsync("/api/auth/me")).StatusCode);
    }

    [SkippableFact]
    public async Task Role_change_applies_on_next_request()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var person = await UserAsync(fx, org.Admin, "Technician");
        await Ok(await SaveAsync(From(org.Admin, Inside), [Office]));
        var c = From(person.Client, Outside);
        await Ok(await c.GetAsync("/api/auth/me"));
        var roles = await Ok(await org.Admin.GetAsync("/api/roles"));
        Guid RoleOf(string name) => Id(roles.EnumerateArray().First(r => r.GetProperty("name").GetString() == name));
        async Task SetRoleAsync(string role) => await Ok(await org.Admin.PutAsJsonAsync($"/api/users/{person.Id}",
            new { fullName = "Technician", email = person.Email, isActive = true, roleIds = new[] { RoleOf(role) } }));
        await SetRoleAsync("Administrator");
        Assert.True(Refused(await c.GetAsync("/api/auth/me")));
        await SetRoleAsync("Technician");
        await Ok(await c.GetAsync("/api/auth/me"));
    }

    [SkippableFact]
    public async Task Api_keys_only_when_ticked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var account = await ServiceAccountAsync(org.Admin, "ERP", "Viewer");
        var key = (await KeyAsync(org.Admin, account)).Key;
        await Ok(await SaveAsync(From(org.Admin, Inside), [Office], coverApiKeys: false));
        var c = From(KeyClient(fx, key), Outside);
        await Ok(await c.GetAsync("/api/assets")); // not ticked: keys are not covered
        await Ok(await SaveAsync(From(org.Admin, Inside), [Office], coverApiKeys: true));
        Assert.True(Refused(await c.GetAsync("/api/assets")));
        await Ok(await From(c, Inside).GetAsync("/api/assets"));
    }

    [SkippableFact]
    public async Task Saving_without_own_address_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        From(org.Admin, Outside);
        var r = await SaveAsync(org.Admin, [Office]);
        var body = await Bad(r);
        Assert.Contains("Your own address isn't in this list", body);
        var settings = await Ok(await org.Admin.GetAsync("/api/settings/security/networks"));
        Assert.Empty(settings.GetProperty("ranges").EnumerateArray());
        // Any range that holds the saver's address is fine, a single address among them.
        await Ok(await SaveAsync(org.Admin, [Office, $"{Outside}/32", "2001:db8:10::/48"]));
    }

    [SkippableFact]
    public async Task Saving_private_range_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        From(org.Admin, Inside);
        foreach (var range in new[] { "10.0.0.0/8", "192.168.1.0/24", "172.16.0.0/12", "127.0.0.1", "169.254.0.0/16", "::1", "fe80::/10", "fd00::/8", "100.64.0.0/10" })
        {
            var body = await Bad(await SaveAsync(org.Admin, [Office, range]));
            Assert.Contains("Use public address ranges only.", body);
            Assert.Contains(range, body);
        }
        // A part that isn't a range is named.
        var notRange = await Bad(await SaveAsync(org.Admin, [Office, "office-lan"]));
        Assert.Contains("office-lan", notRange);
        var settings = await Ok(await org.Admin.GetAsync("/api/settings/security/networks"));
        Assert.Empty(settings.GetProperty("ranges").EnumerateArray());
        // Saved as the range it names (the console's rules read it so), once, and an address on its own is that one address.
        var saved = await Ok(await SaveAsync(org.Admin, ["203.0.113.5/24", $"{Inside}", " 203.0.113.0/24 ,"]));
        Assert.Equal(["203.0.113.0/24", "203.0.113.20/32"], saved.GetProperty("ranges").EnumerateArray().Select(x => x.GetString()!).ToArray());
    }

    [SkippableFact]
    public async Task Unknown_address_cannot_save_a_list()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        From(org.Admin, null); // no viewer header: CMX can't tell where this request comes from
        var settings = await Ok(await org.Admin.GetAsync("/api/settings/security/networks"));
        Assert.Equal(JsonValueKind.Null, settings.GetProperty("yourAddress").ValueKind); // the test host has no connection address either
        var body = await Bad(await SaveAsync(org.Admin, [Office]));
        Assert.Contains(CantTell, body);
        // An empty list can always be saved: it asks nothing of anyone.
        await Ok(await SaveAsync(org.Admin, []));
        var after = await Ok(await org.Admin.GetAsync("/api/settings/security/networks"));
        Assert.Empty(after.GetProperty("ranges").EnumerateArray());
    }

    [SkippableFact]
    public async Task Passkey_sign_in_obeys_networks()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        using var key = new SoftPasskey();
        var options = await Ok(await org.Admin.PostAsJsonAsync("/api/auth/me/passkeys/options", new { password = "Passw0rd!x" }));
        await Ok(await org.Admin.PostAsJsonAsync("/api/auth/me/passkeys", new { credentialJson = key.Create(options), name = "Laptop" }));
        await Ok(await SaveAsync(From(org.Admin, Inside), [Office]));

        async Task<HttpResponseMessage> SignInAsync(string address)
        {
            var c = From(fx.Client(), address);
            var o = await Ok(await c.PostAsJsonAsync("/api/auth/passkey/options", new { email = org.AdminEmail }));
            return await c.PostAsJsonAsync("/api/auth/passkey", new { credentialJson = key.Get(o, null), rememberMe = false });
        }

        var refused = await Problem(await SignInAsync(Outside), HttpStatusCode.Forbidden, "network");
        Assert.Equal(NotAllowed, refused.GetProperty("title").GetString());
        await Ok(await SignInAsync(Inside));
    }

    [SkippableFact]
    public async Task Ticket_started_inside_is_refused_from_outside()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var start = await Ok(await org.Admin.PostAsync("/api/auth/me/two-step/authenticator/start", null));
        var secret = start.GetProperty("secret").GetString()!;
        await Ok(await org.Admin.PostAsJsonAsync("/api/auth/me/two-step/authenticator/confirm",
            new { setupToken = start.GetProperty("setupToken").GetString(), code = Authenticator.Code(secret, -1) }));
        await Ok(await SaveAsync(From(org.Admin, Inside), [Office]));
        var c = From(fx.Client(), Inside);
        await Problem(await LoginAsync(c, org.AdminEmail, "Passw0rd!x"), HttpStatusCode.Forbidden, "two-step");
        // The person left the network between the steps: the code step is refused, and no session starts.
        From(c, Outside);
        await Problem(await c.PostAsJsonAsync("/api/auth/two-step", new { code = Authenticator.Code(secret, 0) }), HttpStatusCode.Forbidden, "network");
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
    }

    [SkippableFact]
    public async Task A_private_viewer_address_counts_as_unknown()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        // R40: behind the proxy a missing header leaves the proxy's own (private) address; it is never "your address".
        var org = await OrgAsync(fx, emailOn: false);
        foreach (var address in new[] { "10.1.2.3", "127.0.0.1", "192.168.1.9", "169.254.1.1", "fd00::5" })
        {
            var settings = await Ok(await From(org.Admin, address).GetAsync("/api/settings/security/networks"));
            Assert.Equal(JsonValueKind.Null, settings.GetProperty("yourAddress").ValueKind);
            Assert.Contains(CantTell, await Bad(await SaveAsync(org.Admin, [Office])));
        }
        // And a signed-in office user from such an address is outside, never inside.
        await Ok(await SaveAsync(From(org.Admin, Inside), [Office]));
        Assert.True(Refused(await From(org.Admin, "10.1.2.3").GetAsync("/api/assets")));
        await Ok(await From(org.Admin, Inside).GetAsync("/api/assets"));
    }

    [SkippableFact]
    public async Task A_stored_list_with_nothing_readable_fails_closed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        foreach (var stored in new[] { "10.0.0.0/8", "not-a-range", "0.0.0.0/0" })
        {
            var org = await OrgAsync(fx, emailOn: false);
            var office = await UserAsync(fx, org.Admin, "Administrator");
            var tech = await UserAsync(fx, org.Admin, "Technician");
            await DbAsync(fx, async db =>
            {
                var tenant = await db.Tenants.IgnoreQueryFilters().FirstAsync(t => t.Id == org.Tenant);
                var settings = tenant.Settings;
                settings.Security.AllowedNetworks = [stored];
                tenant.Settings = settings;
                db.Entry(tenant).Property(t => t.Settings).IsModified = true;
                await db.SaveChangesAsync();
                return 0;
            });
            FourC.Cmms.Api.Features.OrgNetworks.Invalidate(fx.Factory!.Services.GetRequiredService<IMemoryCache>(), org.Tenant);
            // Not "nothing restricted": office users are refused, from anywhere, at sign-in and after.
            Assert.True(Refused(await From(org.Admin, Inside).GetAsync("/api/assets")), stored);
            await Problem(await LoginAsync(From(fx.Client(), Inside), office.Email), HttpStatusCode.Forbidden, "network");
            // Technicians are still never covered.
            await Ok(await LoginAsync(From(fx.Client(), Outside), tech.Email));
        }
    }
}
