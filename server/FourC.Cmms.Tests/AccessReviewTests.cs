using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.ApiKeyTests;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.ServiceAccountTests;

namespace FourC.Cmms.Tests;

/// <summary>Quarterly access reviews and the public verify endpoint (0.30.0).</summary>
public class AccessReviewTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    internal const string Reviews = "/api/settings/security/access-reviews";
    internal const string Verify = "/api/trust/verify";

    private static JsonElement Row(JsonElement review, Guid personId) =>
        review.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("personId").GetGuid() == personId);

    private static Task<HttpResponseMessage> Decide(HttpClient c, Guid review, Guid person, string decision, string? note = null) =>
        c.PutAsJsonAsync($"{Reviews}/{review}/rows/{person}", new { decision, note });

    /// <summary>Starts a review and marks every row Keep (the person's own row too): ready to sign.</summary>
    internal static async Task<Guid> StartAndDecideAsync(HttpClient admin)
    {
        var review = await Ok(await admin.PostAsync(Reviews, null));
        var id = Id(review);
        foreach (var r in review.GetProperty("rows").EnumerateArray()) await Ok(await Decide(admin, id, r.GetProperty("personId").GetGuid(), "keep"));
        return id;
    }

    internal static async Task<JsonElement> SignedAsync(HttpClient admin)
    {
        var id = await StartAndDecideAsync(admin);
        return await Ok(await admin.PostAsync($"{Reviews}/{id}/sign-off", null));
    }

    [SkippableFact]
    public async Task Review_lists_people_and_service_accounts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var tech = await UserAsync(fx, org.Admin, "Technician", siteIds: [org.Site], name: "Tina Tech");
        var account = await ServiceAccountAsync(org.Admin, "SAP integration", "Viewer");
        var (keyId, secret) = await KeyAsync(org.Admin, account, readOnly: true, name: "Nightly");
        await DbAsync(fx, async db =>
        {
            var u = await db.Users.IgnoreQueryFilters().FirstAsync(x => x.Id == tech.Id);
            u.ProtectedTotpSecret = "protected";
            u.RecoveryCodeHashes = ["v2:x"];
            return await db.SaveChangesAsync();
        });

        var response = await org.Admin.PostAsync(Reviews, null);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        // Never a key's hash, nor the key itself.
        Assert.DoesNotContain(secret, text);
        Assert.DoesNotContain("\"hash\"", text, StringComparison.OrdinalIgnoreCase);
        var review = JsonDocument.Parse(text).RootElement;
        Assert.Equal(3, review.GetProperty("rows").GetArrayLength());
        Assert.False(review.GetProperty("signedOff").GetBoolean());

        var admin = Row(review, org.AdminId);
        Assert.Equal("person", admin.GetProperty("kind").GetString());
        Assert.Equal("office", admin.GetProperty("type").GetString());
        Assert.Contains("Administrator", admin.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        Assert.Empty(admin.GetProperty("twoStep").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, admin.GetProperty("decision").ValueKind);

        var t = Row(review, tech.Id);
        Assert.Equal("technician", t.GetProperty("type").GetString());
        Assert.Equal(tech.Email, t.GetProperty("email").GetString());
        Assert.Equal(["Site"], t.GetProperty("sites").EnumerateArray().Select(s => s.GetString()).ToArray());
        Assert.Equal(["authenticator", "recovery-codes"], t.GetProperty("twoStep").EnumerateArray().Select(s => s.GetString()).Order().ToArray());

        var sa = Row(review, account);
        Assert.Equal("service-account", sa.GetProperty("kind").GetString());
        var key = Assert.Single(sa.GetProperty("keys").EnumerateArray());
        Assert.Contains(key.GetProperty("prefix").GetString()!, secret);
        Assert.True(key.GetProperty("readOnly").GetBoolean());
        Assert.Equal(JsonValueKind.Null, key.GetProperty("lastUsedAt").ValueKind);

        var list = await Ok(await org.Admin.GetAsync(Reviews));
        var entry = Assert.Single(list.EnumerateArray());
        Assert.Equal(Id(review), Id(entry));
        Assert.False(entry.GetProperty("signedOff").GetBoolean());
    }

    [SkippableFact]
    public async Task Deactivate_applies_at_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var tech = await UserAsync(fx, org.Admin, "Technician", name: "Dina Leaver");
        Assert.Equal(HttpStatusCode.OK, (await tech.Client.GetAsync("/api/auth/me")).StatusCode);
        var review = Id(await Ok(await org.Admin.PostAsync(Reviews, null)));

        var after = await Ok(await Decide(org.Admin, review, tech.Id, "deactivate", "left the company"));
        var row = Row(after, tech.Id);
        Assert.Equal("deactivated", row.GetProperty("decision").GetString());
        Assert.Equal("left the company", row.GetProperty("note").GetString());
        Assert.False(await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == tech.Id).Select(u => u.IsActive).SingleAsync()));
        // Their open sign-in ends the same way as when the person is edited to inactive.
        Assert.Equal(HttpStatusCode.Unauthorized, (await tech.Client.GetAsync("/api/auth/me")).StatusCode);
        var events = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().Where(a => a.TenantId == org.Tenant).Select(a => a.Action).ToListAsync());
        Assert.Contains("AccessReviewStarted", events);
        Assert.Contains("AccessReviewDeactivated", events);
        Assert.Contains("AccessReviewRowDecided", events);
        // A deactivated row can't be turned back into Keep: reactivating is done on the Users page.
        Assert.Equal(HttpStatusCode.BadRequest, (await Decide(org.Admin, review, tech.Id, "keep")).StatusCode);
    }

    [SkippableFact]
    public async Task Cannot_deactivate_yourself()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var review = Id(await Ok(await org.Admin.PostAsync(Reviews, null)));
        var body = await Bad(await Decide(org.Admin, review, org.AdminId, "deactivate"));
        Assert.Contains("cannot deactivate your own account", body);
        Assert.True(await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).Select(u => u.IsActive).SingleAsync()));
        // And an unknown decision, or a person who isn't in the review.
        await Bad(await Decide(org.Admin, review, org.AdminId, "maybe"));
        Assert.Equal(HttpStatusCode.NotFound, (await Decide(org.Admin, review, Guid.NewGuid(), "keep")).StatusCode);
    }

    [SkippableFact]
    public async Task Sign_off_needs_every_row()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var tech = await UserAsync(fx, org.Admin, "Technician");
        var review = Id(await Ok(await org.Admin.PostAsync(Reviews, null)));
        await Ok(await Decide(org.Admin, review, org.AdminId, "keep"));

        var body = await Bad(await org.Admin.PostAsync($"{Reviews}/{review}/sign-off", null));
        Assert.Contains("1 more person", body);
        var open = await Ok(await org.Admin.GetAsync($"{Reviews}/{review}"));
        Assert.Equal(1, open.GetProperty("decided").GetInt32());
        Assert.Equal(2, open.GetProperty("total").GetInt32());
        Assert.Equal(JsonValueKind.Null, open.GetProperty("signedOffAt").ValueKind);

        await Ok(await Decide(org.Admin, review, tech.Id, "changed", "needs fewer sites"));
        var signed = await Ok(await org.Admin.PostAsync($"{Reviews}/{review}/sign-off", null));
        Assert.True(signed.GetProperty("signedOff").GetBoolean());
        Assert.Equal("Admin", signed.GetProperty("signedOffByName").GetString());
        Assert.Matches(@"^[A-Z0-9]{4}(-[A-Z0-9]{4}){3}$", signed.GetProperty("verificationCode").GetString()!);
        // A signed review is closed.
        Assert.Equal(HttpStatusCode.BadRequest, (await Decide(org.Admin, review, tech.Id, "keep")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.PostAsync($"{Reviews}/{review}/sign-off", null)).StatusCode);
        var events = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().Where(a => a.TenantId == org.Tenant).Select(a => a.Action).ToListAsync());
        Assert.Contains("AccessReviewSignedOff", events);
    }

    /// <summary>The snapshot exactly as it sits in the download (the bytes the fingerprint covers).</summary>
    private static string RawSnapshot(string download)
    {
        using var doc = JsonDocument.Parse(download);
        var names = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        Assert.Equal("snapshot", names[0]);
        const string lead = "{\"snapshot\":";
        Assert.StartsWith(lead, download);
        var end = download.IndexOf(",\"fingerprint\":", StringComparison.Ordinal);
        Assert.True(end > 0);
        return download[lead.Length..end];
    }

    private static string Hex(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    [SkippableFact]
    public async Task Download_and_verify_carry_the_organizations_time_zone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = "Africa/Cairo");
        var signed = await SignedAsync(org.Admin);
        // The printed page and the public verify page format the sign-off time in this zone (R70), so they show the same day.
        var file = JsonDocument.Parse(await (await org.Admin.GetAsync($"{Reviews}/{Id(signed)}/json")).Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Africa/Cairo", file.GetProperty("timeZone").GetString());
        var verified = await Ok(await fx.Client().GetAsync($"{Verify}?code={signed.GetProperty("verificationCode").GetString()}"));
        Assert.Equal("Africa/Cairo", verified.GetProperty("timeZone").GetString());
    }

    [SkippableFact]
    public async Task Signed_off_snapshot_fingerprint_matches_download()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await UserAsync(fx, org.Admin, "Technician", name: "Zed Tech");
        await UserAsync(fx, org.Admin, "Technician", name: "Abe Tech");
        var signed = await SignedAsync(org.Admin);
        var id = Id(signed);

        var response = await org.Admin.GetAsync($"{Reviews}/{id}/json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var download = await response.Content.ReadAsStringAsync();
        var snapshot = RawSnapshot(download);
        Assert.Equal(signed.GetProperty("fingerprint").GetString(), Hex(snapshot));
        using var doc = JsonDocument.Parse(download);
        Assert.Equal(signed.GetProperty("fingerprint").GetString(), doc.RootElement.GetProperty("fingerprint").GetString());
        Assert.Equal(signed.GetProperty("verificationCode").GetString(), doc.RootElement.GetProperty("verificationCode").GetString());
        Assert.Matches("^[0-9a-f]{64}$", doc.RootElement.GetProperty("fingerprint").GetString()!);

        var s = doc.RootElement.GetProperty("snapshot");
        Assert.Equal("Loop Co", s.GetProperty("organization").GetString());
        Assert.Equal("Admin", s.GetProperty("reviewer").GetString());
        Assert.False(string.IsNullOrWhiteSpace(s.GetProperty("cmxVersion").GetString()));
        Assert.NotEqual(JsonValueKind.Null, s.GetProperty("startedAt").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, s.GetProperty("signedOffAt").ValueKind);
        Assert.DoesNotContain("\n", snapshot); // no indentation
        // Rows are ordered by name.
        var names = s.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(["Abe Tech", "Admin", "Zed Tech"], names);
        Assert.All(s.GetProperty("rows").EnumerateArray(), r => Assert.Equal("keep", r.GetProperty("decision").GetString()));
        // An open review has nothing to download.
        var open = Id(await Ok(await org.Admin.PostAsync(Reviews, null)));
        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.GetAsync($"{Reviews}/{open}/json")).StatusCode);
    }

    [SkippableFact]
    public async Task Verify_page_confirms_and_hides_nothing_else()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await UserAsync(fx, org.Admin, "Technician", name: "Hidden Person");
        var signed = await SignedAsync(org.Admin);
        var code = signed.GetProperty("verificationCode").GetString()!;

        // Anyone, with no sign-in; the code may be typed in lower case or without its dashes.
        var visitor = fx.Client();
        foreach (var typed in new[] { code, code.ToLowerInvariant(), code.Replace("-", "") })
        {
            var response = await visitor.GetAsync($"{Verify}?code={Uri.EscapeDataString(typed)}");
            var body = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var doc = JsonDocument.Parse(body);
            Assert.Equal(["fingerprint", "kind", "organization", "people", "signedOffAt", "signedOffBy", "timeZone"],
                doc.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal("access-review", doc.RootElement.GetProperty("kind").GetString());
            Assert.Equal("Loop Co", doc.RootElement.GetProperty("organization").GetString());
            Assert.Equal("Admin", doc.RootElement.GetProperty("signedOffBy").GetString());
            Assert.Equal(2, doc.RootElement.GetProperty("people").GetInt32());
            Assert.Equal(signed.GetProperty("fingerprint").GetString(), doc.RootElement.GetProperty("fingerprint").GetString());
            Assert.DoesNotContain("Hidden Person", body);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        }
    }

    [SkippableFact]
    public async Task Verify_shows_the_name_signed_not_todays()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var signed = await SignedAsync(org.Admin);
        await DbAsync(fx, db => db.Tenants.IgnoreQueryFilters().Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.Name, "Renamed Since")));

        var verified = await Ok(await fx.Client().GetAsync($"{Verify}?code={signed.GetProperty("verificationCode").GetString()}"));

        Assert.Equal("Loop Co", verified.GetProperty("organization").GetString()); // the name in the signed snapshot
        Assert.Null(FourC.Cmms.Api.Features.TrustEndpoints.SignedName("not json"));
    }

    [SkippableFact]
    public async Task Unknown_code_404()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        // A review begun and not signed has no code to verify.
        var open = await Ok(await org.Admin.PostAsync(Reviews, null));
        Assert.Equal(JsonValueKind.Null, open.GetProperty("verificationCode").ValueKind);
        var visitor = fx.Client();
        foreach (var code in new[] { "AAAA-BBBB-CCCC-DDDD", "nonsense", "", "'; DROP TABLE x;--", new string('A', 500) })
            Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"{Verify}?code={Uri.EscapeDataString(code)}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync(Verify)).StatusCode);
    }

    [SkippableFact]
    public async Task Limited_admin_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var siteAdmin = await UserAsync(fx, org.Admin, "Administrator", siteIds: [org.Site]);
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        var review = Id(await Ok(await org.Admin.PostAsync(Reviews, null)));

        foreach (var refused in new[]
        {
            await siteAdmin.Client.GetAsync(Reviews), await siteAdmin.Client.PostAsync(Reviews, null), await siteAdmin.Client.GetAsync($"{Reviews}/{review}"),
            await Decide(siteAdmin.Client, review, org.AdminId, "keep"), await siteAdmin.Client.PostAsync($"{Reviews}/{review}/sign-off", null),
            await siteAdmin.Client.GetAsync($"{Reviews}/{review}/json"),
        })
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal(SecurityOverview.OnlyEverySite, (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        }
        // Without users.manage it is the usual refusal.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync(Reviews)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PostAsync(Reviews, null)).StatusCode);
    }

    [SkippableFact]
    public async Task Second_start_returns_the_open_review()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var first = await org.Admin.PostAsync(Reviews, null);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstId = Id(await Ok(first));
        await Ok(await Decide(org.Admin, firstId, org.AdminId, "keep"));
        var second = await org.Admin.PostAsync(Reviews, null);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var again = await Ok(second);
        Assert.Equal(firstId, Id(again));
        // The decision already made is still there.
        Assert.Equal("keep", Row(again, org.AdminId).GetProperty("decision").GetString());
        Assert.Single((await Ok(await org.Admin.GetAsync(Reviews))).EnumerateArray());
        // After signing, the next start is a new review.
        await Ok(await org.Admin.PostAsync($"{Reviews}/{firstId}/sign-off", null));
        var next = await org.Admin.PostAsync(Reviews, null);
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
        Assert.NotEqual(firstId, Id(await Ok(next)));
    }

    // ---------------- Reminders ----------------

    private async Task RemindAsync(DateTimeOffset now)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await AccessReviews.RemindAsync(scope.ServiceProvider, now, CancellationToken.None);
    }

    private static Task<List<OutboundEmailRow>> DueMailAsync(ApiFixture fx, Guid tenant) => DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().AsNoTracking()
        .Where(e => e.TenantId == tenant && e.EventKey == "access.review.due").OrderBy(e => e.ToAddress)
        .Select(e => new OutboundEmailRow(e.ToAddress, e.Subject, e.HtmlBody, e.TextBody)).ToListAsync());

    private sealed record OutboundEmailRow(string To, string Subject, string Html, string Text);

    private static Task SignedOffAtAsync(ApiFixture fx, Guid tenant, DateTimeOffset at) => DbAsync(fx, db => db.AccessReviews.IgnoreQueryFilters()
        .Where(r => r.TenantId == tenant).ExecuteUpdateAsync(s => s.SetProperty(r => r.SignedOffAt, at).SetProperty(r => r.StartedAt, at.AddHours(-1))));

    private Task<DateOnly?> SentForAsync(Guid tenant) => DbAsync(fx, async db => (await db.Tenants.AsNoTracking().Where(t => t.Id == tenant).Select(t => t.Settings).SingleAsync()).Security.AccessReviewReminderSentFor);

    [SkippableFact]
    public async Task No_reminder_before_first_review()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        // A review begun but never signed doesn't count.
        await Ok(await org.Admin.PostAsync(Reviews, null));
        await RemindAsync(DateTimeOffset.UtcNow.AddYears(2));
        Assert.Empty(await DueMailAsync(fx, org.Tenant));
        Assert.Null(await DbAsync(fx, db => SentForAsync(org.Tenant)));
    }

    [SkippableFact]
    public async Task Reminder_once_when_due()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var second = await UserAsync(fx, org.Admin, "Administrator", name: "Second Admin");
        var tech = await UserAsync(fx, org.Admin, "Technician");
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = "Africa/Cairo");
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == second.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.Language, "ar")));
        await SignedAsync(org.Admin);

        // Dates are far in the future so a daily run of the platform job at the real time (another test's) can never fire this reminder early.
        // Signed at 21:30 UTC on 30 June: it is already 1 July in Cairo (UTC+3 in summer), so it falls due on 1 October, not 30 September.
        var signedAt = new DateTimeOffset(2040, 6, 30, 21, 30, 0, TimeSpan.Zero);
        var cairo = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        Assert.Equal(new DateOnly(2040, 7, 1), DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(signedAt, cairo).DateTime));
        await SignedOffAtAsync(fx, org.Tenant, signedAt);

        // 30 September, midday in Cairo: due tomorrow, nothing yet (a UTC date would already call it due).
        await RemindAsync(new DateTimeOffset(2040, 9, 30, 10, 0, 0, TimeSpan.Zero));
        Assert.Empty(await DueMailAsync(fx, org.Tenant));

        // 00:30 on 1 October in Cairo (21:30 UTC on the 30th): due today.
        var due = new DateTimeOffset(2040, 9, 30, 21, 30, 0, TimeSpan.Zero);
        await RemindAsync(due);
        await RemindAsync(due.AddDays(3)); // overdue now, still the one reminder
        var mail = await DueMailAsync(fx, org.Tenant);
        // The two administrators (settings.manage); not the technician. Each in their own language.
        Assert.Equal(new[] { org.AdminEmail, second.Email }.Order(), mail.Select(m => m.To).Order());
        Assert.DoesNotContain(tech.Email, mail.Select(m => m.To));
        var english = mail.Single(m => m.To == org.AdminEmail);
        Assert.Contains("access review", english.Subject, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1 Oct 2040", english.Text);
        var arabic = mail.Single(m => m.To == second.Email);
        Assert.DoesNotContain("access review", arabic.Subject, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new DateOnly(2040, 10, 1), await DbAsync(fx, db => SentForAsync(org.Tenant)));

        // A newer review moves the due date, and the next quarter's reminder is sent once more.
        var again = new DateTimeOffset(2040, 10, 5, 8, 0, 0, TimeSpan.Zero);
        await SignedOffAtAsync(fx, org.Tenant, again);
        await RemindAsync(new DateTimeOffset(2041, 1, 6, 12, 0, 0, TimeSpan.Zero));
        Assert.Equal(4, (await DueMailAsync(fx, org.Tenant)).Count);
    }

    [SkippableFact]
    public async Task Reminder_keeps_a_security_change_saved_meanwhile()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await SignedAsync(org.Admin);
        await SignedOffAtAsync(fx, org.Tenant, new DateTimeOffset(2040, 1, 10, 8, 0, 0, TimeSpan.Zero)); // due 10 April 2040

        // An administrator's change, saved but not yet committed, while the daily reminder runs.
        using var scope = fx.Factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FourC.Cmms.Core.Data.CmmsDbContext>();
        Task? reminder = null;
        await db.InTransactionAsync(async tk =>
        {
            var tenant = await db.Tenants.IgnoreQueryFilters().SingleAsync(t => t.Id == org.Tenant, tk);
            var settings = tenant.Settings;
            settings.Security.SignInAlerts = true;
            tenant.Settings = settings;
            db.Entry(tenant).Property(t => t.Settings).IsModified = true;
            await db.SaveChangesAsync(tk);
            reminder = RemindAsync(new DateTimeOffset(2040, 4, 20, 12, 0, 0, TimeSpan.Zero));
            await Task.Delay(1500, tk); // the reminder is waiting for the organization's row
            return true;
        }); // committed here
        await reminder!;

        var security = await DbAsync(fx, async d => (await d.Tenants.AsNoTracking().Where(t => t.Id == org.Tenant).Select(t => t.Settings).SingleAsync()).Security);
        Assert.True(security.SignInAlerts); // the administrator's change stays
        Assert.Equal(new DateOnly(2040, 4, 10), security.AccessReviewReminderSentFor); // and the reminder's marker is saved beside it
        Assert.NotEmpty(await DueMailAsync(fx, org.Tenant));
    }

    [SkippableFact]
    public async Task Overview_due_date_follows_the_organization_date_like_the_reminder()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = "Africa/Cairo");
        await SignedAsync(org.Admin);
        // 21:30 UTC on 30 June is already 1 July in Cairo: due on 1 October, not 30 September (R58).
        await SignedOffAtAsync(fx, org.Tenant, new DateTimeOffset(2040, 6, 30, 21, 30, 0, TimeSpan.Zero));
        var review = (await Ok(await org.Admin.GetAsync("/api/settings/security/overview"))).GetProperty("accessReview");
        Assert.Equal("2040-10-01", review.GetProperty("dueOn").GetString());
        Assert.Equal(new DateOnly(2040, 10, 1), AccessReviews.DueOn(new DateTimeOffset(2040, 6, 30, 21, 30, 0, TimeSpan.Zero), "Africa/Cairo"));
        Assert.Equal(new DateOnly(2040, 9, 30), AccessReviews.DueOn(new DateTimeOffset(2040, 6, 30, 21, 30, 0, TimeSpan.Zero), "UTC"));
    }

    // ---------------- Anonymising (R11) ----------------

    [SkippableFact]
    public async Task Anonymising_rewrites_names_in_reviews_but_not_the_fingerprint()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var leaver = await UserAsync(fx, org.Admin, "Technician", name: "Karim Saad");
        var reviewer = await UserAsync(fx, org.Admin, "Administrator", name: "Zainab Reviewer");
        var id = await StartAndDecideAsync(reviewer.Client);
        var signed = await Ok(await reviewer.Client.PostAsync($"{Reviews}/{id}/sign-off", null));
        var fingerprint = signed.GetProperty("fingerprint").GetString()!;
        var code = signed.GetProperty("verificationCode").GetString()!;
        // A second review, still open, with the leaver's row in it.
        var open = Id(await Ok(await org.Admin.PostAsync(Reviews, null)));

        foreach (var who in new[] { leaver.Id, reviewer.Id })
        {
            await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == who).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
            var preview = await Ok(await org.Admin.GetAsync($"/api/anonymise/preview?userId={who}"));
            await Ok(await org.Admin.PostAsJsonAsync("/api/anonymise", new { userId = who, confirm = preview.GetProperty("confirmWith").GetString() }));
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var download = await (await org.Admin.GetAsync($"{Reviews}/{id}/json")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Karim Saad", download);
        Assert.DoesNotContain("Zainab Reviewer", download);
        Assert.DoesNotContain(leaver.Email, download);
        Assert.DoesNotContain(reviewer.Email, download);
        using var doc = JsonDocument.Parse(download);
        // The fingerprint and code are the ones that were signed, and the verify endpoint still says so.
        Assert.Equal(fingerprint, doc.RootElement.GetProperty("fingerprint").GetString());
        Assert.Equal(code, doc.RootElement.GetProperty("verificationCode").GetString());
        var rewritten = DateOnly.Parse(doc.RootElement.GetProperty("rewrittenByAnonymisingOn").GetString()!);
        Assert.InRange(rewritten.DayNumber, today.DayNumber - 1, today.DayNumber + 1);
        Assert.Contains("Former", doc.RootElement.GetProperty("snapshot").GetProperty("reviewer").GetString());
        var verify = await Ok(await fx.Client().GetAsync($"{Verify}?code={code}"));
        Assert.Equal(fingerprint, verify.GetProperty("fingerprint").GetString());
        Assert.DoesNotContain("Zainab Reviewer", verify.GetProperty("signedOffBy").GetString());

        var detail = await Ok(await org.Admin.GetAsync($"{Reviews}/{id}"));
        Assert.DoesNotContain("Zainab", detail.GetProperty("signedOffByName").GetString());
        Assert.DoesNotContain("Zainab", detail.GetProperty("startedByName").GetString());
        Assert.Equal(JsonValueKind.Null, (await Ok(await org.Admin.GetAsync($"{Reviews}/{open}"))).GetProperty("signedOffAt").ValueKind);
        var stored = await DbAsync(fx, db => db.AccessReviews.IgnoreQueryFilters().Where(r => r.TenantId == org.Tenant).Select(r => r.Rows + r.Snapshot).ToListAsync());
        Assert.All(stored, text => { Assert.DoesNotContain("Karim Saad", text); Assert.DoesNotContain("Zainab Reviewer", text); });
    }

    [SkippableFact]
    public async Task Anonymising_the_signer_removes_the_name_when_another_person_has_it_too()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var signer = await UserAsync(fx, org.Admin, "Administrator", name: "Sam Twin");
        var twin = await UserAsync(fx, org.Admin, "Technician", name: "Sam Twin");
        var id = await StartAndDecideAsync(signer.Client);
        var signed = await Ok(await signer.Client.PostAsync($"{Reviews}/{id}/sign-off", null));

        // The real flow: the signer is made inactive, then previewed and anonymised; the generic name pass clears the columns before the review is looked at.
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == signer.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
        var preview = await Ok(await org.Admin.GetAsync($"/api/anonymise/preview?userId={signer.Id}"));
        var applied = await Ok(await org.Admin.PostAsJsonAsync("/api/anonymise", new { userId = signer.Id, confirm = preview.GetProperty("confirmWith").GetString() }));
        Assert.Equal(preview.GetProperty("records").GetInt32(), applied.GetProperty("records").GetInt32());
        Assert.True(preview.GetProperty("records").GetInt32() > 0);
        Assert.Contains("Sam Twin", string.Join(",", preview.GetProperty("sameNameAs").EnumerateArray().Select(x => x.GetString())));

        var download = await (await org.Admin.GetAsync($"{Reviews}/{id}/json")).Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(download);
        var snapshot = doc.RootElement.GetProperty("snapshot");
        var placeholder = preview.GetProperty("placeholder").GetString()!;
        Assert.Equal(placeholder, snapshot.GetProperty("reviewer").GetString());
        Assert.DoesNotContain("Sam Twin", snapshot.GetProperty("reviewer").GetString());
        Assert.False(string.IsNullOrEmpty(doc.RootElement.GetProperty("rewrittenByAnonymisingOn").GetString()));
        Assert.Equal(signed.GetProperty("verificationCode").GetString(), doc.RootElement.GetProperty("verificationCode").GetString());
        var rows = snapshot.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(placeholder, rows.Single(r => r.GetProperty("personId").GetGuid() == signer.Id).GetProperty("name").GetString());
        // The other Sam Twin keeps their name and address.
        var other = rows.Single(r => r.GetProperty("personId").GetGuid() == twin.Id);
        Assert.Equal("Sam Twin", other.GetProperty("name").GetString());
        Assert.Equal(twin.Email, other.GetProperty("email").GetString());
        Assert.DoesNotContain(signer.Email, download);
        Assert.Equal(signed.GetProperty("fingerprint").GetString(), doc.RootElement.GetProperty("fingerprint").GetString());
    }

    [SkippableFact]
    public async Task Corrupt_rows_refuse_a_change_and_are_left_alone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var review = Id(await Ok(await org.Admin.PostAsync(Reviews, null)));
        await Ok(await Decide(org.Admin, review, org.AdminId, "keep"));
        const string broken = "{ not json";
        await DbAsync(fx, db => db.AccessReviews.IgnoreQueryFilters().Where(r => r.Id == review).ExecuteUpdateAsync(s => s.SetProperty(r => r.Rows, broken)));

        Assert.Equal(HttpStatusCode.BadRequest, (await Decide(org.Admin, review, org.AdminId, "changed")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.PostAsync($"{Reviews}/{review}/sign-off", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.GetAsync($"{Reviews}/{review}")).StatusCode);
        Assert.Equal(broken, await DbAsync(fx, db => db.AccessReviews.IgnoreQueryFilters().Where(r => r.Id == review).Select(r => r.Rows).SingleAsync()));
        // The list still loads (the review shows no counts).
        Assert.Single((await Ok(await org.Admin.GetAsync(Reviews))).EnumerateArray());
    }
}

/// <summary>The verify endpoint's limit per visitor address (0.30.0); the policy is shared with the other public endpoints' limits.</summary>
public class AccessReviewVerifyLimitTests(AbuseFixture fx) : IClassFixture<AbuseFixture>
{
    [SkippableFact]
    public async Task Verify_is_rate_limited()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        HttpClient From(string address)
        {
            var c = fx.Client();
            c.DefaultRequestHeaders.Add("CloudFront-Viewer-Address", $"{address}:1234");
            return c;
        }
        var guesser = From("203.0.113.77");
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.NotFound, (await guesser.GetAsync($"{AccessReviewTests.Verify}?code=AAAA-BBBB-CCCC-DDDD")).StatusCode);
        var refused = await guesser.GetAsync($"{AccessReviewTests.Verify}?code=AAAA-BBBB-CCCC-DDDE");
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        // Another address is not affected.
        Assert.Equal(HttpStatusCode.NotFound, (await From("203.0.113.78").GetAsync($"{AccessReviewTests.Verify}?code=AAAA-BBBB-CCCC-DDDD")).StatusCode);
    }
}
