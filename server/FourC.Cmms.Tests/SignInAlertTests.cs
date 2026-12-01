using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Notifications;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>Sign-in alerts (0.30.0, design §6.6): the viewer's address and country come from the proxy's headers, as with the per-address limits.</summary>
public sealed class SignInAlertFixture : ApiFixture
{
    protected override void Configure(IWebHostBuilder b)
    {
        b.UseSetting("Abuse:ViewerAddressHeader", "CloudFront-Viewer-Address");
        b.UseSetting("Abuse:ViewerCountryHeader", "CloudFront-Viewer-Country");
    }
}

/// <summary>
/// A person who signs in from a device or a country they haven't used is e-mailed (when their organization turned it on). The device is
/// remembered by a cookie, only a country is ever kept (never an address), and a person with no address to write to is simply not e-mailed.
/// </summary>
public class SignInAlertTests(SignInAlertFixture fx) : IClassFixture<SignInAlertFixture>
{
    private const string ChromeOnWindows = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36";
    private const string FirefoxOnLinux = "Mozilla/5.0 (X11; Linux x86_64; rv:130.0) Gecko/20100101 Firefox/130.0";
    private const string Visitor = "203.0.113.9";

    /// <summary>A browser: its own cookie jar, seen from <paramref name="country"/> (null: no country header) at <see cref="Visitor"/>.</summary>
    private HttpClient Browser(string? country = "EG", string ua = ChromeOnWindows)
    {
        var c = fx.Client();
        c.DefaultRequestHeaders.Add("User-Agent", ua);
        c.DefaultRequestHeaders.Add("CloudFront-Viewer-Address", $"{Visitor}:41234");
        return From(c, country);
    }

    private static HttpClient From(HttpClient c, string? country)
    {
        c.DefaultRequestHeaders.Remove("CloudFront-Viewer-Country");
        if (country is not null) c.DefaultRequestHeaders.Add("CloudFront-Viewer-Country", country);
        return c;
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient c, string email) =>
        c.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false });

    private static Task<HttpResponseMessage> TurnAlertsAsync(HttpClient admin, bool on) => admin.PutAsJsonAsync("/api/settings/security/alerts", new { on });

    /// <summary>An organization (alerts on unless <paramref name="on"/> is false) and a technician who hasn't signed in yet.</summary>
    private async Task<(Loop.Org Org, Guid Id, string Email)> PersonAsync(bool on = true, string? email = null)
    {
        var org = await OrgAsync(fx);
        if (on) await Ok(await TurnAlertsAsync(org.Admin, true));
        var role = (await Ok(await org.Admin.GetAsync("/api/roles"))).EnumerateArray().First(r => r.GetProperty("name").GetString() == "Technician").GetProperty("id").GetGuid();
        var address = email ?? Addr("person");
        var user = await Ok(await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "Person", email = address, isActive = true, roleIds = new[] { role }, password = Password }));
        return (org, Id(user), address);
    }

    private async Task<List<OutboundEmail>> AlertsAsync(string email) => (await RowsAsync(fx, email)).Where(r => r.EventKey == "signin.alert").ToList();

    private Task<List<KnownDevice>> DevicesOfAsync(Guid user) =>
        DbAsync(fx, db => db.KnownDevices.IgnoreQueryFilters().AsNoTracking().Where(d => d.UserId == user).OrderBy(d => d.FirstSeenAt).ToListAsync());

    private Task<List<string>> ActivityAsync(Guid user) =>
        DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().Where(a => a.EntityType == "AppUser" && a.EntityId == user).Select(a => a.Action).ToListAsync());

    [SkippableFact]
    public async Task First_device_is_silent()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (_, id, email) = await PersonAsync();

        var login = await LoginAsync(Browser(), email);

        await Ok(login);
        Assert.Empty(await AlertsAsync(email));
        var device = Assert.Single(await DevicesOfAsync(id));
        Assert.Equal("EG", device.LastCountry);
        Assert.Equal("Chrome on Windows", device.DeviceName);
        Assert.Equal(64, device.DeviceKeyHash.Length);
        // The device cookie: 32 random bytes in Base64Url, kept 400 days, never readable by the page's script.
        var cookie = Assert.Single(login.Headers.GetValues("Set-Cookie"), c => c.StartsWith("cmx.device=", StringComparison.Ordinal));
        var value = cookie["cmx.device=".Length..cookie.IndexOf(';')];
        Assert.Equal(43, value.Length);
        Assert.Equal(32, System.Buffers.Text.Base64Url.DecodeFromChars(value).Length);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        var expires = DateTimeOffset.Parse(cookie.Split(';').Select(p => p.Trim()).First(p => p.StartsWith("expires=", StringComparison.OrdinalIgnoreCase))["expires=".Length..]);
        Assert.InRange((expires - DateTimeOffset.UtcNow).TotalDays, 399, 401);
        // The cookie is stored only as a hash.
        Assert.DoesNotContain(value, device.DeviceKeyHash);
    }

    [SkippableFact]
    public async Task Known_device_same_country_silent()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (_, id, email) = await PersonAsync();
        var browser = Browser();
        await Ok(await LoginAsync(browser, email));

        await Ok(await LoginAsync(browser, email));

        Assert.Empty(await AlertsAsync(email));
        Assert.Single(await DevicesOfAsync(id));
    }

    [SkippableFact]
    public async Task New_device_alerts_when_on()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (_, id, email) = await PersonAsync();
        await Ok(await LoginAsync(Browser(), email));

        await Ok(await LoginAsync(Browser(ua: FirefoxOnLinux), email));

        var alert = Assert.Single(await AlertsAsync(email));
        Assert.Contains("Firefox on Linux", alert.TextBody);
        Assert.Contains("Egypt", alert.TextBody);
        Assert.Contains("https://cmms.test/?devices=1", alert.TextBody);
        Assert.DoesNotContain("rtl", alert.HtmlBody);
        Assert.Equal(2, (await DevicesOfAsync(id)).Count);
        Assert.Contains("NewDeviceSignIn", await ActivityAsync(id));
    }

    [SkippableFact]
    public async Task New_country_alerts_on_known_device()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (_, id, email) = await PersonAsync();
        var browser = Browser("EG");
        await Ok(await LoginAsync(browser, email));

        await Ok(await LoginAsync(From(browser, "US"), email));

        var alert = Assert.Single(await AlertsAsync(email));
        Assert.Contains("United States", alert.TextBody);
        Assert.Contains("Chrome on Windows", alert.TextBody);
        Assert.Equal("US", Assert.Single(await DevicesOfAsync(id)).LastCountry);
        // Once the country is among the last 90 days' sessions, it isn't news any more.
        await Ok(await LoginAsync(browser, email));
        Assert.Single(await AlertsAsync(email));
    }

    [SkippableFact]
    public async Task A_country_the_edge_does_not_name_is_never_news()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (_, id, email) = await PersonAsync();
        var browser = Browser("EG");
        await Ok(await LoginAsync(browser, email));

        await Ok(await LoginAsync(From(browser, null), email));
        await Ok(await LoginAsync(From(browser, "not a country"), email));

        Assert.Empty(await AlertsAsync(email));
        Assert.Equal("EG", Assert.Single(await DevicesOfAsync(id)).LastCountry); // unknown doesn't wipe what was known
    }

    [SkippableFact]
    public async Task Alerts_off_records_but_sends_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (_, id, email) = await PersonAsync(on: false);
        await Ok(await LoginAsync(Browser("EG"), email));

        await Ok(await LoginAsync(Browser("US", FirefoxOnLinux), email));

        Assert.Empty(await AlertsAsync(email));
        Assert.Equal(["EG", "US"], (await DevicesOfAsync(id)).Select(d => d.LastCountry));
        Assert.DoesNotContain("NewDeviceSignIn", await ActivityAsync(id));
        var countries = await DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().Where(s => s.UserId == id).Select(s => s.Country).ToListAsync());
        Assert.Equivalent(new[] { "EG", "US" }, countries);
    }

    [SkippableFact]
    public async Task Turning_on_does_not_alert_for_known_devices()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, _, email) = await PersonAsync(on: false);
        var browser = Browser();
        await Ok(await LoginAsync(browser, email));
        await Ok(await LoginAsync(browser, email));

        await Ok(await TurnAlertsAsync(org.Admin, true));
        await Ok(await LoginAsync(browser, email));

        Assert.Empty(await AlertsAsync(email));
    }

    [SkippableFact]
    public async Task No_address_stored()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (_, id, email) = await PersonAsync();
        await Ok(await LoginAsync(Browser(), email));
        await Ok(await LoginAsync(Browser("US", FirefoxOnLinux), email));
        Assert.Single(await AlertsAsync(email)); // an alert was written, so its text is checked below too

        var stored = await DbAsync(fx, async db => JsonSerializer.Serialize(new
        {
            sessions = await db.UserSessions.IgnoreQueryFilters().AsNoTracking().Where(s => s.UserId == id).ToListAsync(),
            devices = await db.KnownDevices.IgnoreQueryFilters().AsNoTracking().Where(d => d.UserId == id).ToListAsync(),
            mail = await db.OutboundEmails.IgnoreQueryFilters().AsNoTracking().Where(m => m.ToAddress == email).Select(m => new { m.Subject, m.HtmlBody, m.TextBody }).ToListAsync(),
            activity = await db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.EntityId == id).Select(a => new { a.Action, a.Changes, a.UserName }).ToListAsync(),
        }));
        Assert.DoesNotContain(Visitor, stored);
        Assert.DoesNotContain("41234", stored);
        // No column of the two tables is for an address.
        var columns = await DbAsync(fx, db => Task.FromResult(new[] { typeof(UserSession), typeof(KnownDevice) }
            .SelectMany(t => db.Model.FindEntityType(t)!.GetProperties().Select(p => p.Name)).ToList()));
        Assert.DoesNotContain(columns, n => n.Contains("Address", StringComparison.OrdinalIgnoreCase) || n == "Ip" || n.StartsWith("Ip", StringComparison.Ordinal));
    }

    [SkippableFact]
    public async Task Arabic_alert_names_the_country_in_arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (_, _, email) = await PersonAsync();
        var first = Browser("EG");
        await Ok(await LoginAsync(first, email));
        await Ok(await first.PutAsJsonAsync("/api/auth/me/language", new { language = "ar" }));

        await Ok(await LoginAsync(Browser("EG", FirefoxOnLinux), email));

        var alert = Assert.Single(await AlertsAsync(email));
        Assert.Contains("مصر", alert.TextBody);
        Assert.DoesNotContain("Egypt", alert.TextBody);
        Assert.Contains("dir=\"rtl\"", alert.HtmlBody);
        Assert.Contains("Firefox on Linux", alert.TextBody); // the device's name is shown as the device reports it
    }

    [SkippableFact]
    public async Task Person_without_email_alerts_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (_, id, email) = await PersonAsync(email: $"workshop-{Guid.NewGuid():N}@shared.invalid");
        await Ok(await LoginAsync(Browser("EG"), email));

        var second = await LoginAsync(Browser("US", FirefoxOnLinux), email); // a new device and a new country

        await Ok(second); // nothing throws, and the sign-in itself isn't refused
        Assert.Empty(await RowsAsync(fx, email));
        Assert.Equal(0, await DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().CountAsync(m => m.EntityId == id)));
        Assert.Equal(2, (await DevicesOfAsync(id)).Count); // the device is still remembered
    }

    [SkippableFact]
    public async Task Prune_removes_devices_unused_180_days()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, _) = await PersonAsync();
        var now = DateTimeOffset.UtcNow;
        KnownDevice Row(string hash, int daysAgo) => new() { TenantId = org.Tenant, UserId = id, DeviceKeyHash = hash.PadRight(64, '0'), DeviceName = "Old", FirstSeenAt = now.AddDays(-400), LastSeenAt = now.AddDays(-daysAgo) };
        var stale = Row("a", 181);
        var fresh = Row("b", 179);
        await DbAsync(fx, async db => { db.KnownDevices.AddRange(stale, fresh); await db.SaveChangesAsync(); return 0; });

        var removed = await DbAsync(fx, db => Housekeeping.TrimKnownDevicesAsync(db, now, CancellationToken.None));

        Assert.Equal(1, removed);
        Assert.Equal([fresh.Id], (await DevicesOfAsync(id)).Select(d => d.Id));
    }

    [SkippableFact]
    public async Task The_daily_job_prunes_devices()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, _) = await PersonAsync();
        var now = DateTimeOffset.UtcNow;
        await DbAsync(fx, async db =>
        {
            db.KnownDevices.Add(new KnownDevice { TenantId = org.Tenant, UserId = id, DeviceKeyHash = new string('c', 64), DeviceName = "Old", FirstSeenAt = now.AddDays(-400), LastSeenAt = now.AddDays(-200) });
            await db.SaveChangesAsync();
            return 0;
        });

        await fx.Factory!.Services.GetRequiredService<PlatformJobs>().RunDailyAsync(now, CancellationToken.None);

        Assert.Empty(await DevicesOfAsync(id));
    }

    [SkippableFact]
    public async Task Anonymise_removes_devices()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync();
        await Ok(await LoginAsync(Browser(), email));
        Assert.Single(await DevicesOfAsync(id));
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false)));
        var code = id.ToString("N")[..6];

        await Ok(await org.Admin.PostAsJsonAsync("/api/anonymise", new { userId = id, confirm = code }));

        Assert.Empty(await DevicesOfAsync(id));
    }

    [SkippableFact]
    public async Task Devices_list_shows_country()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync(on: false);
        var browser = Browser("EG");
        await Ok(await LoginAsync(browser, email));
        await Ok(await LoginAsync(Browser(null, FirefoxOnLinux), email)); // a second device from an unknown country

        var mine = (await Ok(await browser.GetAsync("/api/auth/me/devices"))).EnumerateArray().ToList();
        var theirs = (await Ok(await org.Admin.GetAsync($"/api/users/{id}/devices"))).EnumerateArray().ToList();

        Assert.Equal("EG", Assert.Single(mine, d => d.GetProperty("current").GetBoolean()).GetProperty("country").GetString());
        Assert.Equal(JsonValueKind.Null, Assert.Single(mine, d => !d.GetProperty("current").GetBoolean()).GetProperty("country").ValueKind);
        Assert.Equal(2, theirs.Count);
        Assert.Contains(theirs, d => d.GetProperty("country").GetString() == "EG");
    }

    [SkippableFact]
    public async Task The_setting_is_saved_on_its_own_logged_and_for_administrators_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var (org, id, email) = await PersonAsync(on: false);
        Assert.False((await Ok(await org.Admin.GetAsync("/api/settings/security/alerts"))).GetProperty("on").GetBoolean());
        var person = Browser();
        await Ok(await LoginAsync(person, email));
        Assert.Equal(HttpStatusCode.Forbidden, (await TurnAlertsAsync(person, true)).StatusCode);
        var before = await Ok(await org.Admin.GetAsync("/api/settings/security"));

        await Ok(await TurnAlertsAsync(org.Admin, true));
        await Ok(await TurnAlertsAsync(org.Admin, true)); // saving the same value again writes nothing more

        Assert.True((await Ok(await org.Admin.GetAsync("/api/settings/security/alerts"))).GetProperty("on").GetBoolean());
        var after = await Ok(await org.Admin.GetAsync("/api/settings/security"));
        Assert.Equal(before.GetProperty("passwordMinLength").GetInt32(), after.GetProperty("passwordMinLength").GetInt32());
        var logged = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().Where(a => a.EntityId == org.Tenant && a.Action == "SettingsChanged" && a.Changes!.Contains("security.signInAlerts")).CountAsync());
        Assert.Equal(1, logged);
    }

    /// <summary>
    /// .NET keeps a region's localized name from the first reader of the process, so a country is named from its own table in each language
    /// (Arabic) or by its English name: whoever asks first can't change what the next reader sees.
    /// </summary>
    [Fact]
    public void Country_names_follow_the_reader_not_the_first_reader()
    {
        string In(string language, string code) { using (Translator.Use(language)) return SignInAlerts.CountryName(code); }

        Assert.Equal("ألمانيا", In("ar", "DE"));
        Assert.Equal("Germany", In("en", "DE"));
        Assert.Equal("France", In("en", "FR"));
        Assert.Equal("فرنسا", In("ar", "FR"));
        Assert.Equal("مصر", In("ar", "EG"));
        Assert.Equal("Egypt", In("en", "EG"));
        Assert.Equal("المملكة العربية السعودية", In("ar", "SA"));
        Assert.Equal("ZZ", In("en", "ZZ")); // nothing is known about it: the code itself
    }

    [Fact]
    public void Every_country_has_an_arabic_name_and_the_English_one_is_known()
    {
        Assert.True(CountryNames.Arabic.Count >= 240, "the ISO list");
        foreach (var (code, name) in CountryNames.Arabic)
        {
            Assert.Matches("^[A-Z]{2}$", code);
            Assert.True(name.Any(c => c is >= '\u0600' and <= '\u06FF'), $"{code} has no Arabic letters");
        }
        // .NET names (nearly) every one of them in English; the few it doesn't know are shown by their code.
        using (Translator.Use("en")) Assert.True(CountryNames.Arabic.Keys.Count(code => SignInAlerts.CountryName(code) == code) <= 12);
    }

    [Theory]
    [InlineData("EG", "EG")]
    [InlineData("eg", "EG")]
    [InlineData(" us ", "US")]
    [InlineData("E", null)]
    [InlineData("EGY", null)]
    [InlineData("E1", null)]
    [InlineData("XX", null)]
    [InlineData("", null)]
    public void Country_header_is_two_letters_or_nothing(string header, string? expected)
    {
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        http.Request.Headers["CloudFront-Viewer-Country"] = header;
        var named = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Abuse:ViewerCountryHeader"] = "CloudFront-Viewer-Country" }).Build();

        Assert.Equal(expected, VisitorCountry.Of(http, named));
        // With no header named, the country is never read.
        Assert.Null(VisitorCountry.Of(http, new ConfigurationBuilder().Build()));
    }
}
