using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Dashboards;
using FourC.Cmms.Api.Features.Import;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Dashboards;
using FourC.Cmms.Core.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.ApiKeyTests;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.ServiceAccountTests;

namespace FourC.Cmms.Tests;

/// <summary>
/// Scheduled report e-mails (0.36.0): when a schedule runs (in the organization's time zone), what each recipient gets (their sites, permissions
/// and language), and that a run is never sent twice or in a burst after a pause.
/// </summary>
public class ReportScheduleTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Key = "report.scheduled";
    private const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private ReportScheduleWorker Worker => fx.Factory!.Services.GetRequiredService<ReportScheduleWorker>();

    private static object Schedule(Guid? report = null, Guid? dashboard = null, Guid[]? to = null, string frequency = "Weekly", string? day = "Monday",
        int? dayOfMonth = null, int hour = 7, bool active = true) =>
        new { savedReportId = report, dashboardId = dashboard, frequency, dayOfWeek = day, dayOfMonth, hour, recipientUserIds = to ?? [], active };

    private static async Task<Guid> SavedAsync(HttpClient c, string name, string key = "assets-by-category", Guid[]? roles = null) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/saved-reports", new { name, reportKey = key, choices = new { }, sharedRoleIds = roles ?? [] })));

    private static object ReportWidget(string key, string id) => new { id, type = "report", width = "full", reportKey = key, view = "table", choices = new { preset = "last30" } };

    private static async Task<Guid> DashboardAsync(HttpClient c, string name, object[] widgets, Guid[]? roles = null) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/dashboards", new { name, widgets, sharedRoleIds = roles ?? [] })));

    private static async Task<Guid> ScheduleAsync(HttpClient c, object body) => Id(await Ok(await c.PostAsJsonAsync("/api/report-schedules", body)));

    private static async Task<Guid> AssetAsync(HttpClient c, Guid site, string name) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/assets", new { name, siteId = site, status = "Active", criticality = "High", warrantyType = "None" })));

    private static async Task<Guid> NewRoleAsync(HttpClient admin, string name, params string[] permissions) =>
        Id(await Ok(await admin.PostAsJsonAsync("/api/roles", new { name, description = "", permissions })));

    /// <summary>Makes the schedule due, as if its hour came <paramref name="ago"/> (a minute by default) and no server has run it yet.</summary>
    private Task<int> DueAsync(Guid id, TimeSpan? ago = null)
    {
        var at = DateTimeOffset.UtcNow - (ago ?? TimeSpan.FromMinutes(1));
        return DbAsync(fx, db => db.ReportSchedules.IgnoreQueryFilters().Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.NextRunAt, at)));
    }

    /// <summary>One pass of the worker over this organization's due schedules (other test classes' organizations are left alone).</summary>
    private Task<int> RunAsync(Loop.Org org, DateTimeOffset? now = null) => Worker.RunDueAsync(now ?? DateTimeOffset.UtcNow, CancellationToken.None, org.Tenant);

    private Task<ReportSchedule> RowAsync(Guid id) => DbAsync(fx, db => db.ReportSchedules.IgnoreQueryFilters().AsNoTracking().FirstAsync(s => s.Id == id));

    private sealed record Mail(OutboundEmail Email, List<OutboundEmailAttachment> Files);

    private Task<List<Mail>> MailAsync(Guid scheduleId) => DbAsync(fx, async db =>
    {
        var emails = await db.OutboundEmails.IgnoreQueryFilters().AsNoTracking().Where(e => e.EntityId == scheduleId && e.EventKey == Key).ToListAsync();
        var ids = emails.Select(e => e.Id).ToList();
        var files = await db.OutboundEmailAttachments.AsNoTracking().Where(a => ids.Contains(a.OutboundEmailId)).ToListAsync();
        return emails.Select(e => new Mail(e, files.Where(f => f.OutboundEmailId == e.Id).ToList())).ToList();
    });

    private static SpreadsheetBook Book(OutboundEmailAttachment file) => SpreadsheetReader.Read(new MemoryStream(file.Content), file.FileName);

    /// <summary>The sum of a sheet's column headed <paramref name="heading"/>.</summary>
    private static decimal Sum(SpreadsheetSheet sheet, string heading)
    {
        var col = sheet.Rows[0].ToList().IndexOf(heading);
        Assert.True(col >= 0, $"no column {heading}");
        return sheet.Rows.Skip(1).Sum(r => Convert.ToDecimal(r.ElementAtOrDefault(col) ?? 0m));
    }

    // ---------------------------------------------------------------- the clock

    [Fact]
    public void Weekly_monday_7_cairo_next_run_is_utc_correct()
    {
        var s = new ReportSchedule { Frequency = ScheduleFrequency.Weekly, DayOfWeek = DayOfWeek.Monday, Hour = 7 };
        var cairo = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        // Friday 4 December 2026 at noon UTC: Monday 7 December, 07:00 in Cairo (UTC+2 in winter), is 05:00 UTC.
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 5, 0, 0, TimeSpan.Zero), ScheduleClock.Next(s, cairo, new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero)));
        // At that very moment the next run is a week later: strictly after.
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 5, 0, 0, TimeSpan.Zero), ScheduleClock.Next(s, cairo, new DateTimeOffset(2026, 12, 7, 5, 0, 0, TimeSpan.Zero)));
        // Sunday 23:30 UTC is already Monday 01:30 in Cairo: 07:00 that Monday is still to come.
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 5, 0, 0, TimeSpan.Zero), ScheduleClock.Next(s, cairo, new DateTimeOffset(2026, 12, 13, 23, 30, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Monthly_day_28_runs_in_february()
    {
        var s = new ReportSchedule { Frequency = ScheduleFrequency.Monthly, DayOfMonth = 28, Hour = 6 };
        Assert.Equal(new DateTimeOffset(2027, 2, 28, 6, 0, 0, TimeSpan.Zero), ScheduleClock.Next(s, TimeZoneInfo.Utc, new DateTimeOffset(2027, 1, 28, 7, 0, 0, TimeSpan.Zero)));
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 6, 0, 0, TimeSpan.Zero), ScheduleClock.Next(s, TimeZoneInfo.Utc, new DateTimeOffset(2027, 2, 28, 6, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Daily_next_is_tomorrow_when_hour_passed()
    {
        var s = new ReportSchedule { Frequency = ScheduleFrequency.Daily, Hour = 7 };
        var cairo = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        // 08:00 in Cairo: today's 07:00 has gone, so tomorrow's.
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 5, 0, 0, TimeSpan.Zero), ScheduleClock.Next(s, cairo, new DateTimeOffset(2026, 12, 4, 6, 0, 0, TimeSpan.Zero)));
        // 06:00 in Cairo: today's.
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 5, 0, 0, TimeSpan.Zero), ScheduleClock.Next(s, cairo, new DateTimeOffset(2026, 12, 4, 4, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Clock_changes_neither_skip_nor_repeat_a_run()
    {
        var ny = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        // 14 March 2027: 02:00 doesn't exist (clocks go to 03:00 EDT) → the run is at 03:00 EDT, 07:00 UTC.
        var two = new ReportSchedule { Frequency = ScheduleFrequency.Daily, Hour = 2 };
        Assert.Equal(new DateTimeOffset(2027, 3, 14, 7, 0, 0, TimeSpan.Zero), ScheduleClock.Next(two, ny, new DateTimeOffset(2027, 3, 14, 5, 0, 0, TimeSpan.Zero)));
        // 7 November 2027: 01:00 happens twice → the first (EDT, 05:00 UTC), and after it the next day's, not the repeat.
        var one = new ReportSchedule { Frequency = ScheduleFrequency.Daily, Hour = 1 };
        Assert.Equal(new DateTimeOffset(2027, 11, 7, 5, 0, 0, TimeSpan.Zero), ScheduleClock.Next(one, ny, new DateTimeOffset(2027, 11, 7, 4, 0, 0, TimeSpan.Zero)));
        Assert.Equal(new DateTimeOffset(2027, 11, 8, 6, 0, 0, TimeSpan.Zero), ScheduleClock.Next(one, ny, new DateTimeOffset(2027, 11, 7, 5, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Every_result_text_has_arabic()
    {
        // A result is stored in English and read in each reader's language, a part at a time.
        Assert.All(ReportScheduleWorker.ResultPhrases, p => Assert.NotEqual(p, Translator.T(p, "ar")));
        using (Translator.Use("ar"))
        {
            var text = ReportScheduleWorker.ResultText("Sent to 3 · Skipped 1: opted out")!;
            Assert.Equal($"{Translator.T("Sent to 3", "ar")} · {Translator.T("Skipped 1: opted out", "ar")}", text);
            Assert.DoesNotContain("opted", text);
        }
    }

    // ---------------------------------------------------------------- saving

    [SkippableFact]
    public async Task Recipient_who_cannot_see_target_refused_on_save_with_names()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        var viewer = await UserAsync(fx, org.Admin, "Viewer", name: "Mona Viewer");
        var mine = await SavedAsync(org.Admin, "Mine only");

        var body = await Bad(await org.Admin.PostAsJsonAsync("/api/report-schedules", Schedule(mine, to: [org.AdminId, viewer.Id])));
        Assert.Contains("Share the report with their role first", body);
        Assert.Contains("Mona Viewer", body);

        var board = await DashboardAsync(org.Admin, "Mine", [ReportWidget("wo-throughput", "r1")]);
        body = await Bad(await org.Admin.PostAsJsonAsync("/api/report-schedules", Schedule(dashboard: board, to: [viewer.Id])));
        Assert.Contains("Share the dashboard with their role first", body);
        Assert.Contains("Mona Viewer", body);

        // Shared with their role: accepted, and the next run is in the future.
        var shared = await SavedAsync(org.Admin, "For viewers", roles: [viewerRole]);
        var id = await ScheduleAsync(org.Admin, Schedule(shared, to: [org.AdminId, viewer.Id]));
        var saved = await Ok(await org.Admin.GetAsync($"/api/report-schedules/{id}"));
        Assert.True(saved.GetProperty("nextRunAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
        Assert.Equal("For viewers", saved.GetProperty("targetName").GetString());

        // Exactly one target, a day for weekly and monthly, an hour of the day, 1 to 50 people of the organization.
        Assert.Contains("Choose a saved report or a dashboard", await Bad(await org.Admin.PostAsJsonAsync("/api/report-schedules", Schedule(shared, board, [org.AdminId]))));
        await Bad(await org.Admin.PostAsJsonAsync("/api/report-schedules", Schedule(shared, to: [org.AdminId], day: null)));
        await Bad(await org.Admin.PostAsJsonAsync("/api/report-schedules", Schedule(shared, to: [org.AdminId], frequency: "Monthly", day: null, dayOfMonth: 29)));
        await Bad(await org.Admin.PostAsJsonAsync("/api/report-schedules", Schedule(shared, to: [org.AdminId], hour: 24)));
        await Bad(await org.Admin.PostAsJsonAsync("/api/report-schedules", Schedule(shared, to: [])));
        var stranger = await OrgAsync(fx, emailOn: false);
        await Bad(await org.Admin.PostAsJsonAsync("/api/report-schedules", Schedule(shared, to: [stranger.AdminId])));
        // A viewer may not schedule at all.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PostAsJsonAsync("/api/report-schedules", Schedule(shared, to: [viewer.Id]))).StatusCode);
    }

    [SkippableFact]
    public async Task Recipient_without_the_reports_permission_refused_on_save_with_names()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        // In the role the report is shared with, but the role can't see assets: the asset register isn't theirs to open, so it isn't theirs by e-mail.
        var role = await NewRoleAsync(org.Admin, "Shelf readers", "reports.view", "dashboard.view", "inventory.view");
        var reader = await UserAsync(fx, org.Admin, "Shelf readers", name: "Sami Shelf");
        var report = await SavedAsync(org.Admin, "Asset register", roles: [role]);

        var body = await Bad(await org.Admin.PostAsJsonAsync("/api/report-schedules", Schedule(report, to: [org.AdminId, reader.Id])));
        Assert.Contains("Their role doesn't let them see this report", body);
        Assert.Contains("Sami Shelf", body);
        Assert.DoesNotContain("Share the report with their role first", body);

        // The same rule on a run: a schedule made before the role lost the permission skips them as having no access.
        var stock = await SavedAsync(org.Admin, "Stock", "stock-valuation", roles: [role]);
        var id = await ScheduleAsync(org.Admin, Schedule(stock, to: [org.AdminId, reader.Id]));
        await Ok(await org.Admin.PutAsJsonAsync($"/api/roles/{role}", new { name = "Shelf readers", description = "", permissions = new[] { "reports.view", "dashboard.view" } }));
        await DueAsync(id);
        await RunAsync(org);
        Assert.Equal("Sent to 1 · Skipped 1: no access", (await RowAsync(id)).LastResult);
    }

    [SkippableFact]
    public async Task Dashboard_without_emailable_widget_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var links = await DashboardAsync(org.Admin, "Links", [new { id = "l1", type = "link", width = "half", label = "BI", url = "https://bi.example.com/plant" }]);
        Assert.Contains("This dashboard has nothing to send by e-mail", await Bad(await org.Admin.PostAsJsonAsync("/api/report-schedules", Schedule(dashboard: links, to: [org.AdminId]))));
    }

    // ---------------------------------------------------------------- running

    [SkippableFact]
    public async Task Run_sends_one_email_per_recipient_with_xlsx()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        await AssetAsync(org.Admin, org.Site, "Pump");
        var report = await SavedAsync(org.Admin, "Asset register", roles: [viewerRole]);
        var id = await ScheduleAsync(org.Admin, Schedule(report, to: [org.AdminId, viewer.Id]));
        await DueAsync(id);

        Assert.Equal(1, await RunAsync(org));

        var mail = await MailAsync(id);
        Assert.Equal(new[] { org.AdminEmail, viewer.Email }.Order(), mail.Select(m => m.Email.ToAddress).Order());
        Assert.All(mail, m =>
        {
            Assert.Contains("Asset register", m.Email.Subject);
            Assert.Contains("https://cmms.test/reports/assets-by-category", m.Email.HtmlBody);
            Assert.Contains("Admin", m.Email.HtmlBody); // the footer names who scheduled it
            var file = Assert.Single(m.Files);
            Assert.Equal(XlsxType, file.ContentType);
            Assert.EndsWith(".xlsx", file.FileName);
            Assert.Equal(1m, Sum(Book(file).Sheets[0], "Total"));
        });
        var row = await RowAsync(id);
        Assert.Equal("Sent to 2", row.LastResult);
        Assert.True(row.NextRunAt > DateTimeOffset.UtcNow);
        Assert.NotNull(row.LastRunAt);
    }

    [SkippableFact]
    public async Task Site_limited_recipient_xlsx_has_only_their_site()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var siteB = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        await AssetAsync(org.Admin, org.Site, "Here");
        await AssetAsync(org.Admin, siteB, "There");
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        var limited = await UserAsync(fx, org.Admin, "Viewer", [org.Site]);
        var report = await SavedAsync(org.Admin, "All assets", roles: [viewerRole]);
        var id = await ScheduleAsync(org.Admin, Schedule(report, to: [org.AdminId, limited.Id]));
        await DueAsync(id);
        await RunAsync(org);

        var mail = await MailAsync(id);
        Assert.Equal(2m, Sum(Book(mail.Single(m => m.Email.ToAddress == org.AdminEmail).Files.Single()).Sheets[0], "Total"));
        Assert.Equal(1m, Sum(Book(mail.Single(m => m.Email.ToAddress == limited.Email).Files.Single()).Sheets[0], "Total"));
    }

    [SkippableFact]
    public async Task Arabic_recipient_gets_arabic_titles_and_rtl_table()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        await DbAsync(fx, db => db.Users.Where(u => u.Id == viewer.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.Language, "ar")));
        await AssetAsync(org.Admin, org.Site, "Pump");
        var report = await SavedAsync(org.Admin, "Asset register", roles: [viewerRole]);
        var id = await ScheduleAsync(org.Admin, Schedule(report, to: [org.AdminId, viewer.Id]));
        await DueAsync(id);
        await RunAsync(org);

        var title = Translator.T("Asset register summary", "ar");
        var total = Translator.T("Total", "ar");
        Assert.NotEqual("Asset register summary", title);
        var mail = await MailAsync(id);
        var arabic = mail.Single(m => m.Email.ToAddress == viewer.Email);
        Assert.Contains(title, arabic.Email.HtmlBody);
        Assert.Contains(total, arabic.Email.HtmlBody);
        Assert.Contains("<table dir=\"rtl\"", arabic.Email.HtmlBody);
        Assert.Contains(total, Book(arabic.Files.Single()).Sheets[0].Rows[0].Select(c => c as string));
        var english = mail.Single(m => m.Email.ToAddress == org.AdminEmail);
        Assert.Contains("Asset register summary", english.Email.HtmlBody);
        Assert.DoesNotContain("dir=\"rtl\"", english.Email.HtmlBody);
    }

    [SkippableFact]
    public async Task Second_run_same_hour_sends_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var report = await SavedAsync(org.Admin, "Assets");
        var id = await ScheduleAsync(org.Admin, Schedule(report, to: [org.AdminId]));
        await DueAsync(id);
        var now = DateTimeOffset.UtcNow;

        Assert.Equal(1, await RunAsync(org, now));
        Assert.Equal(0, await RunAsync(org, now));
        Assert.Equal(0, await RunAsync(org, now.AddMinutes(5)));
        Assert.Single(await MailAsync(id));
    }

    [SkippableFact]
    public async Task Two_concurrent_runs_send_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        var report = await SavedAsync(org.Admin, "Assets", roles: [viewerRole]);
        var id = await ScheduleAsync(org.Admin, Schedule(report, to: [org.AdminId, viewer.Id]));
        await DueAsync(id);
        var now = DateTimeOffset.UtcNow;

        // Two servers (two scopes each) at the same moment: one claims the run, the other finds it gone.
        var handled = await Task.WhenAll(RunAsync(org, now), RunAsync(org, now));
        Assert.Equal(1, handled.Sum());
        var mail = await MailAsync(id);
        Assert.Equal(2, mail.Count);
        Assert.Equal(2, mail.Select(m => m.Email.ToAddress).Distinct().Count());
    }

    [SkippableFact]
    public async Task Three_days_overdue_sends_once_and_moves_to_future()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var report = await SavedAsync(org.Admin, "Assets");
        var id = await ScheduleAsync(org.Admin, Schedule(report, to: [org.AdminId], frequency: "Daily", day: null));
        await DueAsync(id, TimeSpan.FromDays(3));
        var now = DateTimeOffset.UtcNow;

        Assert.Equal(1, await RunAsync(org, now));
        Assert.Single(await MailAsync(id));
        var row = await RowAsync(id);
        Assert.True(row.NextRunAt > now);
        Assert.True(row.NextRunAt <= now.AddDays(1));
        Assert.Equal(0, await RunAsync(org, now));
    }

    [SkippableFact]
    public async Task Deleted_target_pauses_with_reason()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var report = await SavedAsync(org.Admin, "Soon gone");
        var id = await ScheduleAsync(org.Admin, Schedule(report, to: [org.AdminId]));
        await Ok(await org.Admin.DeleteAsync($"/api/saved-reports/{report}"));
        await DueAsync(id);

        Assert.Equal(1, await RunAsync(org));
        var row = await RowAsync(id);
        Assert.False(row.Active);
        Assert.Equal("Paused: the report was deleted", row.LastResult);
        Assert.Empty(await MailAsync(id));
        Assert.Equal(0, await RunAsync(org, DateTimeOffset.UtcNow.AddDays(30)));
    }

    [SkippableFact]
    public async Task Owner_without_manage_pauses()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var role = await NewRoleAsync(org.Admin, "Schedulers", "reports.view", "assets.view", "dashboards.manage");
        var owner = await UserAsync(fx, org.Admin, "Schedulers");
        var report = await SavedAsync(owner.Client, "Owner's");
        var id = await ScheduleAsync(owner.Client, Schedule(report, to: [owner.Id]));
        await Ok(await org.Admin.PutAsJsonAsync($"/api/roles/{role}", new { name = "Schedulers", description = "", permissions = new[] { "reports.view", "assets.view" } }));
        await DueAsync(id);

        Assert.Equal(1, await RunAsync(org));
        var row = await RowAsync(id);
        Assert.False(row.Active);
        Assert.Equal("Paused: the owner can no longer schedule e-mails", row.LastResult);
        Assert.Empty(await MailAsync(id));
    }

    [SkippableFact]
    public async Task Recipient_opted_out_is_skipped_and_counted()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        // The person's own e-mail settings list the new e-mail and keep the choice.
        Assert.Equal([Key], (await Ok(await viewer.Client.PutAsJsonAsync("/api/auth/me/email-opt-outs", new[] { Key }))).EnumerateArray().Select(e => e.GetString()));
        var report = await SavedAsync(org.Admin, "Assets", roles: [viewerRole]);
        var id = await ScheduleAsync(org.Admin, Schedule(report, to: [org.AdminId, viewer.Id]));
        await DueAsync(id);
        await RunAsync(org);

        Assert.Equal([org.AdminEmail], (await MailAsync(id)).Select(m => m.Email.ToAddress));
        Assert.Equal("Sent to 1 · Skipped 1: opted out", (await RowAsync(id)).LastResult);
        // The list shows the result in the reader's language.
        var listed = await Ok(await org.Admin.GetAsync($"/api/report-schedules/{id}"));
        Assert.Equal("Sent to 1 · Skipped 1: opted out", listed.GetProperty("lastResult").GetString());
    }

    [SkippableFact]
    public async Task Dashboard_hidden_widget_left_out_with_note()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var role = await NewRoleAsync(org.Admin, "Work readers", "reports.view", "workorders.view", "dashboard.view");
        var reader = await UserAsync(fx, org.Admin, "Work readers");
        var board = await DashboardAsync(org.Admin, "Plant", [ReportWidget("wo-throughput", "r1"), ReportWidget("stock-valuation", "r2"),
            new { id = "k1", type = "kpi-trend", width = "full", kpiKeys = new[] { "wo-raised" }, months = 6 }], [role]);
        var id = await ScheduleAsync(org.Admin, Schedule(dashboard: board, to: [org.AdminId, reader.Id]));
        await DueAsync(id);
        await RunAsync(org);

        var mail = await MailAsync(id);
        var theirs = mail.Single(m => m.Email.ToAddress == reader.Email);
        Assert.Contains("1 part of this dashboard is not shown to you", theirs.Email.HtmlBody);
        Assert.Single(Book(theirs.Files.Single()).Sheets);
        Assert.Contains("https://cmms.test/dashboards/", theirs.Email.HtmlBody);
        var admin = mail.Single(m => m.Email.ToAddress == org.AdminEmail);
        Assert.DoesNotContain("not shown to you", admin.Email.HtmlBody);
        Assert.Equal(2, Book(admin.Files.Single()).Sheets.Count);
        Assert.Equal("Sent to 2", (await RowAsync(id)).LastResult);
    }

    [SkippableFact]
    public async Task Dashboard_widget_that_fails_to_run_is_left_out_not_the_whole_email()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var board = await DashboardAsync(org.Admin, "Plant", [ReportWidget("wo-throughput", "r1"), ReportWidget("wo-backlog", "r2")]);
        // A stored choice no screen would let through: an end date at the start of time makes the report's range throw an ArgumentOutOfRangeException, not a DomainException.
        await DbAsync(fx, async db =>
        {
            var row = await db.Dashboards.IgnoreQueryFilters().FirstAsync(d => d.Id == board);
            row.Widgets = row.Widgets.Select(w => { if (w.Id == "r2") w.Choices = w.Choices! with { Preset = null, From = null, To = DateOnly.MinValue }; return w; }).ToList();
            return await db.SaveChangesAsync();
        });
        var id = await ScheduleAsync(org.Admin, Schedule(dashboard: board, to: [org.AdminId]));
        await DueAsync(id);
        await RunAsync(org);

        var mail = Assert.Single(await MailAsync(id));
        Assert.Contains("1 part of this dashboard is not shown to you", mail.Email.HtmlBody);
        Assert.Single(Book(mail.Files.Single()).Sheets);
        Assert.Equal("Sent to 1", (await RowAsync(id)).LastResult);
    }

    [SkippableFact]
    public async Task Owner_can_pause_a_schedule_whose_recipient_lost_access()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var role = await NewRoleAsync(org.Admin, "Shelf readers", "reports.view", "dashboard.view", "inventory.view");
        var reader = await UserAsync(fx, org.Admin, "Shelf readers", name: "Sami Shelf");
        var stock = await SavedAsync(org.Admin, "Stock", "stock-valuation", roles: [role]);
        var id = await ScheduleAsync(org.Admin, Schedule(stock, to: [org.AdminId, reader.Id]));
        await Ok(await org.Admin.PutAsJsonAsync($"/api/roles/{role}", new { name = "Shelf readers", description = "", permissions = new[] { "reports.view", "dashboard.view" } }));

        // The page's Pause sends the whole schedule back: it still goes through, though the same body would be refused as it stands.
        Assert.Contains("Sami Shelf", await Bad(await org.Admin.PutAsJsonAsync($"/api/report-schedules/{id}", Schedule(stock, to: [org.AdminId, reader.Id]))));
        await Ok(await org.Admin.PutAsJsonAsync($"/api/report-schedules/{id}", Schedule(stock, to: [org.AdminId, reader.Id], active: false)));
        Assert.False((await RowAsync(id)).Active);
        // Resuming is checked again.
        Assert.Contains("Sami Shelf", await Bad(await org.Admin.PutAsJsonAsync($"/api/report-schedules/{id}", Schedule(stock, to: [org.AdminId, reader.Id], active: true))));
        Assert.False((await RowAsync(id)).Active);
    }

    [SkippableFact]
    public async Task Too_large_attachment_sends_note_instead()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var report = await SavedAsync(org.Admin, "Assets");
        var id = await ScheduleAsync(org.Admin, Schedule(report, to: [org.AdminId]));
        await DueAsync(id);
        var limit = Worker.MaxFileBytes;
        Worker.MaxFileBytes = 64;
        try { await RunAsync(org); }
        finally { Worker.MaxFileBytes = limit; }

        var mail = Assert.Single(await MailAsync(id));
        Assert.Empty(mail.Files);
        Assert.Contains("The data was too large to attach; open it in CMX.", mail.Email.HtmlBody);
        Assert.Equal("Sent to 1", (await RowAsync(id)).LastResult);
    }

    // ---------------------------------------------------------------- the endpoints

    [SkippableFact]
    public async Task Send_now_goes_to_owner_only_and_is_limited()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var viewerRole = await RoleAsync(org.Admin, "Viewer");
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager");
        var report = await SavedAsync(org.Admin, "Assets", roles: [viewerRole]);
        var id = await ScheduleAsync(org.Admin, Schedule(report, to: [org.AdminId, viewer.Id]));
        var before = await RowAsync(id);

        for (var i = 0; i < ReportSchedule.SendNowPerHour; i++) await Ok(await org.Admin.PostAsync($"/api/report-schedules/{id}/send-now", null));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await org.Admin.PostAsync($"/api/report-schedules/{id}/send-now", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.Client.PostAsync($"/api/report-schedules/{id}/send-now", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PostAsync($"/api/report-schedules/{id}/send-now", null)).StatusCode);

        var mail = await MailAsync(id);
        Assert.Equal(ReportSchedule.SendNowPerHour, mail.Count);
        Assert.All(mail, m => Assert.Equal(org.AdminEmail, m.Email.ToAddress));
        var after = await RowAsync(id);
        Assert.Equal(before.NextRunAt, after.NextRunAt);
        Assert.Null(after.LastResult);
    }

    [SkippableFact]
    public async Task Admin_sees_and_pauses_any_schedule()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager");
        var other = await UserAsync(fx, org.Admin, "Maintenance Manager");
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        var report = await SavedAsync(manager.Client, "Manager's");
        var id = await ScheduleAsync(manager.Client, Schedule(report, to: [manager.Id]));
        var body = Schedule(report, to: [manager.Id]);

        Assert.Equal([id], (await Ok(await manager.Client.GetAsync("/api/report-schedules"))).EnumerateArray().Select(Id));
        Assert.Empty((await Ok(await other.Client.GetAsync("/api/report-schedules"))).EnumerateArray());
        Assert.Contains(id, (await Ok(await org.Admin.GetAsync("/api/report-schedules"))).EnumerateArray().Select(Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync("/api/report-schedules")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PutAsJsonAsync($"/api/report-schedules/{id}", body)).StatusCode);

        // The admin may pause it, but not change what it sends.
        Assert.Equal(HttpStatusCode.Forbidden, (await org.Admin.PutAsJsonAsync($"/api/report-schedules/{id}", Schedule(report, to: [manager.Id], hour: 9))).StatusCode);
        await Ok(await org.Admin.PutAsJsonAsync($"/api/report-schedules/{id}", Schedule(report, to: [manager.Id], active: false)));
        Assert.False((await RowAsync(id)).Active);
        await DueAsync(id);
        Assert.Equal(0, await RunAsync(org));

        // The owner turns it back on: the next run is worked out again, in the future.
        await Ok(await manager.Client.PutAsJsonAsync($"/api/report-schedules/{id}", body));
        var row = await RowAsync(id);
        Assert.True(row.Active);
        Assert.True(row.NextRunAt > DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/report-schedules/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.Client.GetAsync($"/api/report-schedules/{id}")).StatusCode);
    }

    [SkippableFact]
    public async Task People_lists_accounts_for_schedulers()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager");
        var viewer = await UserAsync(fx, org.Admin, "Viewer", name: "Mona Viewer");
        var robot = await ServiceAccountAsync(org.Admin, "ERP", "Viewer");

        var people = (await Ok(await manager.Client.GetAsync("/api/report-schedules/people"))).EnumerateArray().ToList();
        Assert.Contains(people, p => Id(p) == viewer.Id && p.GetProperty("name").GetString() == "Mona Viewer");
        Assert.Contains(people, p => Id(p) == org.AdminId);
        Assert.DoesNotContain(people, p => Id(p) == robot);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync("/api/report-schedules/people")).StatusCode);
    }

    [SkippableFact]
    public async Task Api_key_cannot_reach_schedules()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var account = await ServiceAccountAsync(org.Admin, "ERP", "Administrator");
        var c = KeyClient(fx, (await KeyAsync(org.Admin, account)).Key);
        var report = await SavedAsync(org.Admin, "Assets");
        var id = await ScheduleAsync(org.Admin, Schedule(report, to: [org.AdminId]));
        var attempts = new Func<Task<HttpResponseMessage>>[]
        {
            () => c.GetAsync("/api/report-schedules"),
            () => c.GetAsync("/api/report-schedules/people"),
            () => c.PostAsJsonAsync("/api/report-schedules", Schedule(report, to: [org.AdminId])),
            () => c.PostAsync($"/api/report-schedules/{id}/send-now", null),
            () => c.DeleteAsync($"/api/report-schedules/{id}"),
        };
        foreach (var attempt in attempts)
        {
            var r = await attempt();
            Assert.True(r.StatusCode == HttpStatusCode.Forbidden, $"{r.RequestMessage!.Method} {r.RequestMessage.RequestUri}: {(int)r.StatusCode}");
            Assert.Contains("API keys can't do this.", await r.Content.ReadAsStringAsync());
        }
        Assert.Empty(await MailAsync(id));
    }
}
