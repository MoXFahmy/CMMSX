using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Notifications;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.ApiKeyTests;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.ServiceAccountTests;

namespace FourC.Cmms.Tests;

/// <summary>
/// The monthly export (0.30.0, spec §7.3): an organization can ask for a full copy on the 1st of each month (its own time zone); the copy is
/// tagged <c>cmx-kind=export</c> so Ireland's lifecycle rule can expire its replica, and the administrators who see every site are e-mailed when
/// it is ready. Also the organization's own time zone, asked for by id (R60).
/// </summary>
public class MonthlyExportTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Setting = "/api/settings/data/monthly-export";
    private const string Exports = "/api/organization-exports";

    private async Task RunAsync(DateTimeOffset now)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await MonthlyExports.RunAsync(scope.ServiceProvider, now, CancellationToken.None);
    }

    private static async Task<Loop.Org> MonthlyOrgAsync(ApiFixture fx, string? zone = null, bool emailOn = false)
    {
        var org = await OrgAsync(fx, emailOn);
        if (zone is not null) await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = zone);
        await Ok(await org.Admin.PutAsJsonAsync(Setting, new { on = true }));
        return org;
    }

    private static Task<List<OrganizationExport>> ExportsOfAsync(ApiFixture fx, Guid tenant) =>
        DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().AsNoTracking().Where(e => e.TenantId == tenant).OrderBy(e => e.RequestedAt).ToListAsync());

    private static Task<DateOnly?> LastAsync(ApiFixture fx, Guid tenant) =>
        DbAsync(fx, db => db.Tenants.AsNoTracking().Where(t => t.Id == tenant).Select(t => t.LastMonthlyExportFor).SingleAsync());

    /// <summary>Takes the export for the build (as the worker would) and builds it with <paramref name="storage"/> when given.</summary>
    private async Task BuildAsync(Guid exportId, IFileStorage? storage = null)
    {
        await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == exportId && e.Status == ExportStatus.Queued)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExportStatus.Running).SetProperty(e => e.HeartbeatAt, DateTimeOffset.UtcNow)));
        using var scope = fx.Factory!.Services.CreateScope();
        IServiceProvider sp = storage is null ? scope.ServiceProvider : new WithStorage(scope.ServiceProvider, storage);
        await OrganizationExports.BuildAsync(sp, exportId, CancellationToken.None);
    }

    private sealed class WithStorage(IServiceProvider inner, IFileStorage storage) : IServiceProvider
    {
        public object? GetService(Type t) => t == typeof(IFileStorage) ? storage : inner.GetService(t);
    }

    /// <summary>Remembers the tags of every save (a plain save has none).</summary>
    private sealed class RecordingStorage(IFileStorage inner) : IFileStorage
    {
        public List<(string Key, IReadOnlyDictionary<string, string> Tags)> Saves { get; } = [];
        public Task SaveAsync(string key, Stream content, CancellationToken ct = default)
        {
            Saves.Add((key, new Dictionary<string, string>()));
            return inner.SaveAsync(key, content, ct);
        }
        public Task SaveAsync(string key, Stream content, IReadOnlyDictionary<string, string> tags, CancellationToken ct = default)
        {
            Saves.Add((key, tags));
            return inner.SaveAsync(key, content, ct);
        }
        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default) => inner.OpenReadAsync(key, ct);
        public Task DeleteAsync(string key, CancellationToken ct = default) => inner.DeleteAsync(key, ct);
    }

    // ---------------- When it runs ----------------

    [SkippableFact]
    public async Task Off_by_default_nothing_runs()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        Assert.False((await Ok(await org.Admin.GetAsync(Setting))).GetProperty("on").GetBoolean());
        await RunAsync(new DateTimeOffset(2041, 3, 1, 12, 0, 0, TimeSpan.Zero));
        Assert.Empty(await ExportsOfAsync(fx, org.Tenant));
        Assert.Null(await LastAsync(fx, org.Tenant));
    }

    [SkippableFact]
    public async Task Runs_once_on_the_first_in_local_time()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await MonthlyOrgAsync(fx, "Africa/Cairo");
        await Ok(await org.Admin.PutAsJsonAsync(Setting, new { on = true })); // switching it on again changes nothing
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.LastMonthlyExportFor, new DateOnly(2041, 1, 1))));

        // 21:30 UTC on 31 January is 23:30 in Cairo (UTC+2): still January there, so nothing is due.
        await RunAsync(new DateTimeOffset(2041, 1, 31, 21, 30, 0, TimeSpan.Zero));
        Assert.Empty(await ExportsOfAsync(fx, org.Tenant));

        // 22:30 UTC is 00:30 on 1 February in Cairo: it runs.
        await RunAsync(new DateTimeOffset(2041, 1, 31, 22, 30, 0, TimeSpan.Zero));
        var made = Assert.Single(await ExportsOfAsync(fx, org.Tenant));
        Assert.Equal("Monthly", made.RequestedBy);
        Assert.Equal(new DateOnly(2041, 2, 1), await LastAsync(fx, org.Tenant));

        // Another tick that day (and later in the month) doesn't.
        await RunAsync(new DateTimeOffset(2041, 2, 1, 6, 0, 0, TimeSpan.Zero));
        await RunAsync(new DateTimeOffset(2041, 2, 15, 6, 0, 0, TimeSpan.Zero));
        Assert.Single(await ExportsOfAsync(fx, org.Tenant));

        // The next month's does, once more, after the first copy has finished and the day's wait has gone by.
        await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().Where(e => e.TenantId == org.Tenant)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExportStatus.Ready).SetProperty(e => e.RequestedAt, DateTimeOffset.UtcNow.AddDays(-3))));
        await RunAsync(new DateTimeOffset(2041, 3, 1, 12, 0, 0, TimeSpan.Zero));
        Assert.Equal(2, (await ExportsOfAsync(fx, org.Tenant)).Count);
        Assert.Equal(new DateOnly(2041, 3, 1), await LastAsync(fx, org.Tenant));
    }

    [SkippableFact]
    public async Task Waits_a_day_after_a_recent_copy()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await MonthlyOrgAsync(fx);
        // A person's copy asked for a moment ago: the month's copy waits (it is still being prepared, then it is inside the 24 hours).
        var theirs = Id(await Ok(await org.Admin.PostAsync(Exports, null)));
        var due = new DateTimeOffset(2041, 4, 1, 9, 0, 0, TimeSpan.Zero);
        await RunAsync(due);
        Assert.Equal(theirs, Assert.Single(await ExportsOfAsync(fx, org.Tenant)).Id);
        var marked = await LastAsync(fx, org.Tenant); // switching it on marked the real current month
        Assert.True(marked < new DateOnly(2041, 4, 1));

        await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == theirs).ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExportStatus.Ready)));
        await RunAsync(due.AddHours(1));
        Assert.Single(await ExportsOfAsync(fx, org.Tenant));
        Assert.Equal(marked, await LastAsync(fx, org.Tenant));

        // A day later it goes ahead, and only then is the month recorded.
        await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == theirs).ExecuteUpdateAsync(s => s.SetProperty(e => e.RequestedAt, DateTimeOffset.UtcNow.AddHours(-25))));
        await RunAsync(due.AddHours(2));
        var all = await ExportsOfAsync(fx, org.Tenant);
        Assert.Equal(["Admin", "Monthly"], all.Select(e => e.RequestedBy));
        Assert.Equal(new DateOnly(2041, 4, 1), await LastAsync(fx, org.Tenant));
    }

    [SkippableFact]
    public async Task Suspended_organization_skipped()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await MonthlyOrgAsync(fx);
        var now = new DateTimeOffset(2041, 5, 1, 9, 0, 0, TimeSpan.Zero);
        foreach (var state in new[] { SubscriptionState.Suspended, SubscriptionState.DueForDeletion })
        {
            await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.State, state)));
            await RunAsync(now);
            Assert.Empty(await ExportsOfAsync(fx, org.Tenant));
        }
        // Switched off, being deleted: nothing either.
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.State, SubscriptionState.ReadOnly).SetProperty(t => t.IsActive, false)));
        await RunAsync(now);
        Assert.Empty(await ExportsOfAsync(fx, org.Tenant));
        // Read-only still gets its copy (it can still export); so do Active and Ending soon.
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsActive, true)));
        await RunAsync(now);
        Assert.Single(await ExportsOfAsync(fx, org.Tenant));
        Assert.Equal(new DateOnly(2041, 5, 1), await LastAsync(fx, org.Tenant));
    }

    [SkippableFact]
    public async Task Setup_stage_organization_skipped()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await MonthlyOrgAsync(fx);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.SetupSince, DateTimeOffset.UtcNow)));
        await RunAsync(new DateTimeOffset(2041, 6, 1, 9, 0, 0, TimeSpan.Zero));
        Assert.Empty(await ExportsOfAsync(fx, org.Tenant));
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.SetupSince, (DateTimeOffset?)null)));
        await RunAsync(new DateTimeOffset(2041, 6, 1, 10, 0, 0, TimeSpan.Zero));
        Assert.Single(await ExportsOfAsync(fx, org.Tenant));
    }

    [SkippableFact]
    public async Task Another_organization_is_never_touched()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var on = await MonthlyOrgAsync(fx);
        var off = await OrgAsync(fx, emailOn: false);
        await RunAsync(new DateTimeOffset(2041, 7, 1, 9, 0, 0, TimeSpan.Zero));
        Assert.Single(await ExportsOfAsync(fx, on.Tenant));
        Assert.Empty(await ExportsOfAsync(fx, off.Tenant));
    }

    // ---------------- The setting ----------------

    [SkippableFact]
    public async Task Switching_on_makes_no_copy_until_the_next_first()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = "Africa/Cairo");
        await Ok(await org.Admin.PutAsJsonAsync(Setting, new { on = true }));
        var marker = (await LastAsync(fx, org.Tenant))!.Value;
        Assert.Equal(1, marker.Day);

        // Fixed times inside that month (Cairo is UTC+2 or +3, so noon UTC is the same day there): the 1st, the middle, the last day. Nothing.
        var last = DateTime.DaysInMonth(marker.Year, marker.Month);
        foreach (var day in new[] { 1, 15, last })
            await RunAsync(new DateTimeOffset(marker.Year, marker.Month, day, 12, 0, 0, TimeSpan.Zero));
        Assert.Empty(await ExportsOfAsync(fx, org.Tenant));
        // The next 1st: one copy.
        var next = marker.AddMonths(1);
        await RunAsync(new DateTimeOffset(next.Year, next.Month, 1, 12, 0, 0, TimeSpan.Zero));
        Assert.Single(await ExportsOfAsync(fx, org.Tenant));
        Assert.Equal(next, await LastAsync(fx, org.Tenant));

        // Switching on again changes nothing; switching off leaves the marker.
        await Ok(await org.Admin.PutAsJsonAsync(Setting, new { on = true }));
        Assert.Equal(next, await LastAsync(fx, org.Tenant));
        await Ok(await org.Admin.PutAsJsonAsync(Setting, new { on = false }));
        Assert.Equal(next, await LastAsync(fx, org.Tenant));
    }

    [SkippableFact]
    public async Task The_settings_page_cant_change_the_monthly_copy()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["monthlyExport"] = true);
        Assert.False(await DbAsync(fx, async db => (await db.Tenants.AsNoTracking().Where(t => t.Id == org.Tenant).Select(t => t.Settings).SingleAsync()).MonthlyExport));
        Assert.Null(await LastAsync(fx, org.Tenant));

        await Ok(await org.Admin.PutAsJsonAsync(Setting, new { on = true }));
        var marker = await LastAsync(fx, org.Tenant);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["monthlyExport"] = false); // a page loaded before the switch was changed
        Assert.True(await DbAsync(fx, async db => (await db.Tenants.AsNoTracking().Where(t => t.Id == org.Tenant).Select(t => t.Settings).SingleAsync()).MonthlyExport));
        Assert.Equal(marker, await LastAsync(fx, org.Tenant));
        var entries = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == org.Tenant && a.Changes!.Contains("onthlyExport")).ToListAsync());
        Assert.Single(entries); // only the switch's own entry
        Assert.Contains("data.monthlyExport", entries[0].Changes);
    }

    [SkippableFact]
    public async Task A_read_only_organization_can_switch_it_on()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.State, SubscriptionState.ReadOnly)));
        SubscriptionGate.Invalidate(fx.Factory!.Services.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>(), org.Tenant);
        Assert.True((await Ok(await org.Admin.PutAsJsonAsync(Setting, new { on = true }))).GetProperty("on").GetBoolean());
        // The rest of Settings stays closed to it.
        Assert.Equal(HttpStatusCode.Locked, (await org.Admin.PutAsJsonAsync("/api/settings/security/alerts", new { on = true })).StatusCode);
    }

    [SkippableFact]
    public async Task Ready_email_carries_the_new_copys_date()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await MonthlyOrgAsync(fx, emailOn: true);
        // An older Ready monthly copy that looks newer to a "latest" lookup (ready later, expires on another date).
        await DbAsync(fx, db => { db.OrganizationExports.Add(new OrganizationExport { TenantId = org.Tenant, RequestedAt = DateTimeOffset.UtcNow.AddDays(-30), RequestedBy = "Monthly",
            Status = ExportStatus.Ready, ReadyAt = new DateTimeOffset(2050, 1, 3, 0, 0, 0, TimeSpan.Zero), ExpiresAt = new DateTimeOffset(2050, 1, 10, 0, 0, 0, TimeSpan.Zero) }); return db.SaveChangesAsync(); });
        await RunAsync(new DateTimeOffset(2041, 10, 1, 9, 0, 0, TimeSpan.Zero));
        var export = Assert.Single(await ExportsOfAsync(fx, org.Tenant), e => e.Status == ExportStatus.Queued);
        await BuildAsync(export.Id);
        var built = (await ExportsOfAsync(fx, org.Tenant)).Single(e => e.Id == export.Id);
        var mail = Assert.Single(await MonthlyMailAsync(org.Tenant));
        Assert.Contains(FourC.Cmms.Api.Infrastructure.Translator.Date(DateOnly.FromDateTime(built.ExpiresAt!.Value.UtcDateTime)), mail.TextBody);
        Assert.DoesNotContain("10 Jan 2050", mail.TextBody);
    }

    [SkippableFact]
    public async Task A_person_named_Monthly_gets_no_monthly_email()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: true);
        var named = await UserAsync(fx, org.Admin, "Administrator", name: "Monthly");
        var id = Id(await Ok(await named.Client.PostAsync(Exports, null)));
        Assert.Equal("Monthly", (await ExportsOfAsync(fx, org.Tenant)).Single(e => e.Id == id).RequestedBy);
        await BuildAsync(id);
        Assert.Equal(ExportStatus.Ready, (await ExportsOfAsync(fx, org.Tenant)).Single().Status);
        Assert.Empty(await MonthlyMailAsync(org.Tenant));
    }

    [SkippableFact]
    public async Task Setting_needs_every_site_and_is_logged()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var limited = await UserAsync(fx, org.Admin, "Administrator", [org.Site]);
        var tech = await UserAsync(fx, org.Admin, "Technician");
        foreach (var c in new[] { limited.Client, tech.Client })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await c.PutAsJsonAsync(Setting, new { on = true })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync(Setting)).StatusCode);
        }
        Assert.False((await Ok(await org.Admin.GetAsync(Setting))).GetProperty("on").GetBoolean());

        Assert.True((await Ok(await org.Admin.PutAsJsonAsync(Setting, new { on = true }))).GetProperty("on").GetBoolean());
        Assert.True((await Ok(await org.Admin.GetAsync(Setting))).GetProperty("on").GetBoolean());
        await Ok(await org.Admin.PutAsJsonAsync(Setting, new { on = true })); // no change, no second entry
        var entries = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == org.Tenant && a.EntityType == "Tenant" && a.Action == "SettingsChanged"
            && a.Changes!.Contains("data.monthlyExport")).ToListAsync());
        var entry = Assert.Single(entries);
        Assert.Equal("Admin", entry.UserName);
        // "Last changed by" reads it back.
        var last = await Ok(await org.Admin.GetAsync("/api/activity/last-changed?entityType=Tenant&keys=data.monthlyExport"));
        Assert.Equal("Admin", Assert.Single(last.EnumerateArray()).GetProperty("userName").GetString());

        Assert.False((await Ok(await org.Admin.PutAsJsonAsync(Setting, new { on = false }))).GetProperty("on").GetBoolean());
        Assert.False(await DbAsync(fx, async db => (await db.Tenants.AsNoTracking().Where(t => t.Id == org.Tenant).Select(t => t.Settings).SingleAsync()).MonthlyExport));
    }

    [SkippableFact]
    public async Task Api_keys_cant_change_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (_, key) = await KeyAsync(org.Admin, await ServiceAccountAsync(org.Admin, "Backup robot", "Administrator"));
        var c = KeyClient(fx, key);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.PutAsJsonAsync(Setting, new { on = true })).StatusCode);
        Assert.False((await Ok(await org.Admin.GetAsync(Setting))).GetProperty("on").GetBoolean());
    }

    // ---------------- When it is ready ----------------

    [SkippableFact]
    public async Task Ready_email_to_full_access_admins_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await MonthlyOrgAsync(fx, emailOn: true);
        var second = await UserAsync(fx, org.Admin, "Administrator", name: "Second Admin");
        var limited = await UserAsync(fx, org.Admin, "Administrator", [org.Site], name: "Site Admin");
        var tech = await UserAsync(fx, org.Admin, "Technician");
        var gone = await UserAsync(fx, org.Admin, "Administrator", name: "Gone Admin");
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == second.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.Language, "ar")));
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == gone.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));

        await RunAsync(new DateTimeOffset(2041, 8, 1, 9, 0, 0, TimeSpan.Zero));
        var export = Assert.Single(await ExportsOfAsync(fx, org.Tenant));
        Assert.Empty(await MonthlyMailAsync(org.Tenant)); // nothing until it is ready
        await BuildAsync(export.Id);
        Assert.Equal(ExportStatus.Ready, (await ExportsOfAsync(fx, org.Tenant)).Single().Status);

        var mail = await MonthlyMailAsync(org.Tenant);
        Assert.Equal(new[] { org.AdminEmail, second.Email }.Order(), mail.Select(m => m.ToAddress).Order());
        var english = mail.Single(m => m.ToAddress == org.AdminEmail);
        Assert.Contains("monthly copy", english.Subject, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("7 days", english.TextBody);
        Assert.Contains("Your data", english.TextBody);
        var arabic = mail.Single(m => m.ToAddress == second.Email);
        Assert.DoesNotContain("monthly copy", arabic.Subject, StringComparison.OrdinalIgnoreCase);

        // Building it again (a retried build, a second worker) doesn't send twice; a person's own copy sends nothing.
        await BuildAsync(export.Id);
        Assert.Equal(2, (await MonthlyMailAsync(org.Tenant)).Count);
        await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == export.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.RequestedAt, DateTimeOffset.UtcNow.AddDays(-3))));
        var own = Id(await Ok(await org.Admin.PostAsync(Exports, null)));
        await BuildAsync(own);
        Assert.Equal(2, (await MonthlyMailAsync(org.Tenant)).Count);
        Assert.Empty(await MonthlyMailAsync(org.Tenant, limited.Email, tech.Email, gone.Email));
    }

    private Task<List<OutboundEmail>> MonthlyMailAsync(Guid tenant, params string[] only) => DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().AsNoTracking()
        .Where(e => e.TenantId == tenant && e.EventKey == "export.monthly.ready" && (only.Length == 0 || only.Contains(e.ToAddress))).ToListAsync());

    // ---------------- Tags ----------------

    [SkippableFact]
    public async Task Export_zip_saved_with_the_tag()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await MonthlyOrgAsync(fx);
        var storage = new RecordingStorage(fx.Factory!.Services.GetRequiredService<IFileStorage>());
        await RunAsync(new DateTimeOffset(2041, 9, 1, 9, 0, 0, TimeSpan.Zero));
        var monthly = Assert.Single(await ExportsOfAsync(fx, org.Tenant));
        await BuildAsync(monthly.Id, storage);

        var zip = Assert.Single(storage.Saves.Where(s => s.Key == OrganizationExports.KeyOf(org.Tenant, monthly.Id)));
        Assert.Equal("export", zip.Tags["cmx-kind"]);
        Assert.Equal(ExportStatus.Ready, (await ExportsOfAsync(fx, org.Tenant)).Single().Status);

        // A person's copy is tagged too (every export zip is).
        await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == monthly.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.RequestedAt, DateTimeOffset.UtcNow.AddDays(-3))));
        var own = Id(await Ok(await org.Admin.PostAsync(Exports, null)));
        await BuildAsync(own, storage);
        Assert.Equal("export", Assert.Single(storage.Saves.Where(s => s.Key == OrganizationExports.KeyOf(org.Tenant, own))).Tags["cmx-kind"]);
    }

    private sealed class PlainStorage : IFileStorage
    {
        public string? SavedKey;
        public Task SaveAsync(string key, Stream content, CancellationToken ct = default) { SavedKey = key; return Task.CompletedTask; }
        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default) => Task.FromResult<Stream?>(null);
        public Task DeleteAsync(string key, CancellationToken ct = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task A_storage_that_ignores_tags_still_saves()
    {
        var storage = new PlainStorage();
        await ((IFileStorage)storage).SaveAsync("a/b", new MemoryStream(), new Dictionary<string, string> { ["cmx-kind"] = "export" });
        Assert.Equal("a/b", storage.SavedKey);
    }

    // ---------------- The organization's own time zone (R60) ----------------

    [SkippableFact]
    public async Task Each_organization_has_its_own_zone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var cairo = await OrgAsync(fx, emailOn: false);
        var tokyo = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(cairo.Admin, s => s["timeZone"] = "Africa/Cairo");
        await TestSettings.SetSettingsAsync(tokyo.Admin, s => s["timeZone"] = "Asia/Tokyo");
        foreach (var (org, zone) in new[] { (cairo, "Africa/Cairo"), (tokyo, "Asia/Tokyo") })
            Assert.Equal(zone, await DbAsync(fx, async db =>
            {
                using var scope = fx.Factory!.Services.CreateScope();
                await using var bound = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(org.Tenant));
                return await OrganizationTime.ZoneOfAsync(bound, CancellationToken.None);
            }));

        // The cooldown's "after {time}" is that organization's own clock.
        foreach (var (org, zone) in new[] { (cairo, "Africa/Cairo"), (tokyo, "Asia/Tokyo") })
        {
            var id = Id(await Ok(await org.Admin.PostAsync(Exports, null)));
            await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == id).ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExportStatus.Ready)));
            var again = await org.Admin.PostAsync(Exports, null);
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
            var title = (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString()!;
            var at = (await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.Id == id))).RequestedAt + OrganizationExports.Cooldown;
            var local = TimeZoneInfo.ConvertTime(at, TimeZoneInfo.FindSystemTimeZoneById(zone));
            Assert.EndsWith(local.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) + ".", title);
        }
    }
}
