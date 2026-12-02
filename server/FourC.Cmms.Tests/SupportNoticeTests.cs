using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Notifications;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;

namespace FourC.Cmms.Tests;

/// <summary>Telling the client about CWorks support visits (0.30.1, spec §6.5): the e-mail, the names for the banner, the access review's visits.</summary>
public class SupportNoticeTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static Task<HttpResponseMessage> OpenAsync(HttpClient console, Guid client, string? reason = null) =>
        console.PostAsJsonAsync($"/api/operator/clients/{client}/open", new { reason });

    private static async Task<HttpClient> ConsoleAsync(ApiFixture f, OperatorRole role) => await SignedInAsync(f, await OperatorAsync(f, role));

    private static async Task<List<OutboundEmail>> VisitMailsAsync(ApiFixture f, Guid tenant, params string[] to) =>
        [.. (await RowsAsync(f, to)).Where(e => e.EventKey == SupportNotice.EventKey && e.TenantId == tenant)];

    private static async Task<Guid> AssetAsync(HttpClient c, Loop.Org org, string name) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/assets", new { name, siteId = org.Site, locationId = org.Location, status = "Active", criticality = "High", warrantyType = "None" })));

    [SkippableFact]
    public async Task One_email_a_day()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var c = await ConsoleAsync(fx, OperatorRole.Owner);

        await Ok(await OpenAsync(c, org.Tenant, "Fixing the PM plan"));
        await Ok(await OpenAsync(c, org.Tenant));

        var mail = Assert.Single(await VisitMailsAsync(fx, org.Tenant, org.AdminEmail));
        Assert.Equal("CWorks support opened your CMX organization", mail.Subject);
        Assert.Contains("CWorks support (Owner Person) opened your CMX organization at", mail.TextBody);
        Assert.Contains("Reason: Fixing the PM plan", mail.TextBody);
        Assert.Contains("listed in your activity log as CWorks (Owner Person).", mail.TextBody);
    }

    /// <summary>The day is the organization's: a visit after its local midnight is a new day, one before it is the same.</summary>
    [SkippableTheory]
    [InlineData(20, 30, 21, 30, 2)] // 23:30 and then 00:30 the next day in Riyadh (UTC+3)
    [InlineData(21, 10, 22, 0, 1)] // 00:10 and 01:00 on the same day
    public async Task The_day_is_in_the_organizations_time_zone(int firstHour, int firstMinute, int secondHour, int secondMinute, int expected)
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = "Asia/Riyadh");
        var first = new DateTimeOffset(2026, 3, 10, firstHour, firstMinute, 0, TimeSpan.Zero);
        var second = new DateTimeOffset(2026, 3, 10, secondHour, secondMinute, 0, TimeSpan.Zero);

        foreach (var at in new[] { first, second })
        {
            using var scope = fx.Factory!.Services.CreateScope();
            var sp = scope.ServiceProvider;
            await using var db = new CmmsDbContext(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(org.Tenant, null, "CWorks", "CWorks"));
            db.SupportVisits.Add(new SupportVisit { TenantId = org.Tenant, OperatorId = Guid.NewGuid(), OperatorName = "Mona", OperatorSessionId = Guid.NewGuid(), StartedAt = at });
            await db.SaveChangesAsync();
            var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == org.Tenant);
            await SupportNotice.QueueAsync(db, sp.GetRequiredService<EmailOutbox>(), tenant, "Mona", null, at, CancellationToken.None);
            // The rows are stamped with the real clock; the visits here are in March.
            await db.OutboundEmails.IgnoreQueryFilters().Where(e => e.TenantId == org.Tenant && e.EventKey == SupportNotice.EventKey).ExecuteUpdateAsync(s => s.SetProperty(e => e.CreatedAt, at));
        }

        Assert.Equal(expected, (await VisitMailsAsync(fx, org.Tenant, org.AdminEmail)).Count);
    }

    [SkippableFact]
    public async Task A_visit_whose_email_was_not_queued_does_not_silence_the_day()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var c = await ConsoleAsync(fx, OperatorRole.Owner);
        await Ok(await OpenAsync(c, org.Tenant));
        Assert.Single(await VisitMailsAsync(fx, org.Tenant, org.AdminEmail));
        // The first visit's e-mail never got queued.
        await DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().Where(e => e.TenantId == org.Tenant && e.EventKey == SupportNotice.EventKey).ExecuteDeleteAsync());

        await Ok(await OpenAsync(c, org.Tenant));

        Assert.Single(await VisitMailsAsync(fx, org.Tenant, org.AdminEmail));
    }

    [SkippableFact]
    public async Task Only_people_get_the_support_email()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var inactive = await UserAsync(fx, org.Admin, "Administrator", name: "Inactive Admin");
        var gone = await UserAsync(fx, org.Admin, "Administrator", name: "Gone Admin");
        var roles = await Ok(await org.Admin.GetAsync("/api/roles"));
        var adminRole = roles.EnumerateArray().First(r => r.GetProperty("name").GetString() == "Administrator").GetProperty("id").GetGuid();
        var robot = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/service-accounts", new { fullName = "Robot", roleIds = new[] { adminRole }, isActive = true })));
        await DbAsync(fx, async db =>
        {
            await db.Users.IgnoreQueryFilters().Where(u => u.Id == inactive.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
            await db.Users.IgnoreQueryFilters().Where(u => u.Id == gone.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.AnonymisedAt, DateTimeOffset.UtcNow));
            return 0;
        });

        await Ok(await OpenAsync(await ConsoleAsync(fx, OperatorRole.Owner), org.Tenant));

        // The support account itself exists now, with the administrator's rights; it is not a person either.
        var rows = await DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().AsNoTracking().Where(e => e.TenantId == org.Tenant && e.EventKey == SupportNotice.EventKey).ToListAsync());
        Assert.Equal(org.AdminEmail, Assert.Single(rows).ToAddress, ignoreCase: true);
        Assert.NotEqual(Guid.Empty, robot);
        Assert.True(await DbAsync(fx, db => db.Users.IgnoreQueryFilters().AnyAsync(u => u.TenantId == org.Tenant && u.IsSupportAccount)));
    }

    [SkippableTheory]
    [InlineData("console-expired")]
    [InlineData("console-signed-out")]
    [InlineData("client-session-revoked")]
    [InlineData("client-suspended")]
    public async Task Only_live_visits_are_named(string how)
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var owner = await ConsoleAsync(fx, OperatorRole.Owner);
        var support = await ConsoleAsync(fx, OperatorRole.Support);
        await Ok(await OpenAsync(owner, org.Tenant));
        await Ok(await OpenAsync(support, org.Tenant));
        Assert.Equal(2, (await Ok(await org.Admin.GetAsync("/api/alerts"))).GetProperty("supportVisits").GetArrayLength());
        // A third visit whose operator was switched off since: not named.
        var gone = await OperatorAsync(fx, OperatorRole.Support);
        await DbAsync(fx, db => db.Operators.Where(o => o.Id == gone.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.FullName, "Gone Person")));
        await Ok(await OpenAsync(await SignedInAsync(fx, gone), org.Tenant));
        await DbAsync(fx, db => db.Operators.Where(o => o.Id == gone.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.IsActive, false)));

        await DbAsync(fx, async db =>
        {
            var visit = await db.SupportVisits.IgnoreQueryFilters().SingleAsync(v => v.TenantId == org.Tenant && v.OperatorName == "Owner Person");
            switch (how)
            {
                case "console-expired":
                    await db.OperatorSessions.Where(s => s.Id == visit.OperatorSessionId).ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
                    break;
                case "console-signed-out":
                    await db.OperatorSessions.Where(s => s.Id == visit.OperatorSessionId).ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTimeOffset.UtcNow));
                    break;
                case "client-session-revoked":
                    await db.UserSessions.IgnoreQueryFilters().Where(s => s.Id == visit.UserSessionId).ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTimeOffset.UtcNow));
                    break;
                default:
                    await db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsActive, false));
                    break;
            }
            return 0;
        });

        if (how == "client-suspended")
        {
            // A switched-off client refuses its people too; the names are read for the admin's next visit of the page, so check the rule itself.
            var names = await DbAsync(fx, db => SupportVisits.ActiveNamesAsync(db, org.Tenant, DateTimeOffset.UtcNow, CancellationToken.None));
            Assert.Empty(names);
            return;
        }
        Assert.Equal(["Support Person"], Names(await Ok(await org.Admin.GetAsync("/api/alerts"))));
        Assert.Equal(["Support Person"], Names(await Ok(await org.Admin.GetAsync("/api/auth/me"))));

        static string[] Names(JsonElement e) => [.. e.GetProperty("supportVisits").EnumerateArray().Select(n => n.GetString()!)];
    }

    [SkippableTheory]
    [InlineData("setup")]
    [InlineData("internal")]
    public async Task No_email_in_setup_or_internal(string mode)
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await DbAsync(fx, db => mode == "setup"
            ? db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.SetupSince, DateTimeOffset.UtcNow))
            : db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.Kind, PlanKind.Internal)));
        var c = await ConsoleAsync(fx, OperatorRole.Support);

        await Ok(await OpenAsync(c, org.Tenant));

        Assert.Empty(await VisitMailsAsync(fx, org.Tenant, org.AdminEmail));
        Assert.Equal(1, await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().CountAsync(a => a.TenantId == org.Tenant && a.Action == "SupportVisitStarted")));
    }

    [SkippableFact]
    public async Task Email_in_arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["defaultLanguage"] = "ar");
        var c = await ConsoleAsync(fx, OperatorRole.Owner);

        await Ok(await OpenAsync(c, org.Tenant, "Fixing the PM plan"));

        var mail = Assert.Single(await VisitMailsAsync(fx, org.Tenant, org.AdminEmail));
        var subject = Translator.T("CWorks support opened your CMX organization", "ar");
        Assert.NotEqual("CWorks support opened your CMX organization", subject);
        Assert.Equal(subject, mail.Subject);
        Assert.Contains("فتح دعم CWorks (Owner Person) مؤسستك في CMX في", mail.TextBody);
        Assert.Contains("السبب: Fixing the PM plan", mail.TextBody);
        Assert.Contains("باسم CWorks (Owner Person).", mail.TextBody);
        Assert.DoesNotContain("opened your CMX organization", mail.TextBody);
    }

    [SkippableFact]
    public async Task Alerts_and_me_name_the_visitors()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var tech = await UserAsync(fx, org.Admin, "Technician");
        var owner = await ConsoleAsync(fx, OperatorRole.Owner);
        var support = await ConsoleAsync(fx, OperatorRole.Support);
        Assert.Empty((await Ok(await org.Admin.GetAsync("/api/alerts"))).GetProperty("supportVisits").EnumerateArray());

        await Ok(await OpenAsync(owner, org.Tenant));
        await Ok(await OpenAsync(support, org.Tenant));

        foreach (var who in new[] { org.Admin, tech.Client })
        {
            Assert.Equal(["Owner Person", "Support Person"], Names(await Ok(await who.GetAsync("/api/alerts"))));
            Assert.Equal(["Owner Person", "Support Person"], Names(await Ok(await who.GetAsync("/api/auth/me"))));
        }

        await Ok(await support.PostAsync("/api/auth/support/leave", null));

        Assert.Equal(["Owner Person"], Names(await Ok(await org.Admin.GetAsync("/api/alerts"))));
        Assert.Equal(["Owner Person"], Names(await Ok(await tech.Client.GetAsync("/api/auth/me"))));

        static string[] Names(JsonElement e) => [.. e.GetProperty("supportVisits").EnumerateArray().Select(n => n.GetString()!)];
    }

    [SkippableFact]
    public async Task Security_overview_names_the_support_account()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var before = await Ok(await org.Admin.GetAsync("/api/settings/security/overview"));
        Assert.Equal(JsonValueKind.Null, before.GetProperty("supportAccountId").ValueKind);

        await Ok(await OpenAsync(await ConsoleAsync(fx, OperatorRole.Owner), org.Tenant));

        var account = await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.TenantId == org.Tenant && u.IsSupportAccount).Select(u => u.Id).SingleAsync());
        Assert.Equal(account, (await Ok(await org.Admin.GetAsync("/api/settings/security/overview"))).GetProperty("supportAccountId").GetGuid());
    }

    [SkippableFact]
    public async Task Access_review_lists_visits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await ConsoleAsync(fx, OperatorRole.Owner);
        await Ok(await OpenAsync(c, org.Tenant, "Importing the asset list"));
        await AssetAsync(c, org, "Pump A");
        await AssetAsync(c, org, "Pump B");
        await AssetAsync(org.Admin, org, "Pump C"); // the client's own change is not CWorks'

        var open = await Ok(await org.Admin.PostAsync(AccessReviewTests.Reviews, null));
        var visit = Assert.Single(open.GetProperty("supportVisits").EnumerateArray());
        Assert.Equal("Owner Person", visit.GetProperty("operatorName").GetString());
        Assert.Equal("Importing the asset list", visit.GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, visit.GetProperty("endedAt").ValueKind);
        Assert.Equal(2, visit.GetProperty("changes").GetInt32());

        var signed = await AccessReviewTests.SignedAsync(org.Admin);
        var id = Id(signed);
        Assert.Equal(2, Assert.Single(signed.GetProperty("supportVisits").EnumerateArray()).GetProperty("changes").GetInt32());
        var file = JsonDocument.Parse(await (await org.Admin.GetAsync($"{AccessReviewTests.Reviews}/{id}/json")).Content.ReadAsStringAsync()).RootElement;
        var inSnapshot = Assert.Single(file.GetProperty("snapshot").GetProperty("supportVisits").EnumerateArray());
        Assert.Equal(2, inSnapshot.GetProperty("changes").GetInt32());
        Assert.Equal("Owner Person", inSnapshot.GetProperty("operatorName").GetString());

        // What was signed stays as signed, and the verify page still checks the fingerprint.
        await AssetAsync(c, org, "Pump D");
        Assert.Equal(2, Assert.Single((await Ok(await org.Admin.GetAsync($"{AccessReviewTests.Reviews}/{id}"))).GetProperty("supportVisits").EnumerateArray()).GetProperty("changes").GetInt32());
        var verify = await Ok(await fx.Client().GetAsync($"{AccessReviewTests.Verify}?code={signed.GetProperty("verificationCode").GetString()}"));
        Assert.Equal(signed.GetProperty("fingerprint").GetString(), verify.GetProperty("fingerprint").GetString());
        Assert.Equal(AccessReviewRows.Fingerprint(file.GetProperty("snapshot").GetRawText()), file.GetProperty("fingerprint").GetString());
    }
}
