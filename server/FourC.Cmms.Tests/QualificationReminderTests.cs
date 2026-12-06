using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Qualifications;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Notifications;
using FourC.Cmms.Core.People;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.41.0 Task 8: the early and "ended" qualification notices, the overdue tool notice and the bell's two counts.</summary>
public class QualificationReminderTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private ReminderNotifier Notifier => fx.Factory!.Services.GetRequiredService<ReminderNotifier>();

    private static readonly DateTimeOffset Now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
    private static DateOnly Today => DateOnly.FromDateTime(Now.UtcDateTime);

    private Task<(int Reminded, int Ended, int Overdue)> RunAsync(Guid tenant, DateTimeOffset? now = null) => Notifier.RunOnceAsync(now ?? Now, CancellationToken.None, tenant);

    private Task<List<OutboundEmail>> MailsAsync(Guid tenant) =>
        DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().AsNoTracking().Where(e => e.TenantId == tenant && (e.EventKey == EmailEvents.QualificationEnding || e.EventKey == EmailEvents.ToolOverdue)).ToListAsync());

    private Task<List<PushMessage>> PushesAsync(Guid tenant) =>
        DbAsync(fx, db => db.PushMessages.IgnoreQueryFilters().AsNoTracking().Where(m => m.TenantId == tenant && (m.EntityType == "EmployeeQualification" || m.EntityType == "ToolCheckout")).ToListAsync());

    private sealed record Person(Guid Employee, Guid User, string Email);

    /// <summary>A technician login in <paramref name="language"/>, linked to an employee, with a phone registered.</summary>
    private async Task<Person> PersonAsync(Loop.Org org, string language = "en")
    {
        var user = await UserAsync(fx, org.Admin, "Technician");
        await Ok(await user.Client.PutAsJsonAsync("/api/auth/me/language", new { language }));
        var emp = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = $"T{Guid.NewGuid():N}"[..8], fullName = "Ali Hassan", userId = user.Id, isContractor = false })));
        await Ok(await user.Client.PostAsJsonAsync("/api/tech/push-token", new { token = $"tok-{Guid.NewGuid():N}" }));
        return new Person(emp, user.Id, user.Email);
    }

    private async Task<Guid> QualificationAsync(Loop.Org org, string name = "Electrical licence", string? nameAr = "رخصة كهرباء", int remindDays = 30, bool active = true)
    {
        return await InTenantAsync(org.Tenant, async db =>
        {
            var q = new Qualification { TenantId = org.Tenant, Code = $"Q{Guid.NewGuid():N}"[..10], Name = name, NameAr = nameAr, Kind = QualificationKind.Licence, RemindDays = remindDays, IsActive = active };
            db.Qualifications.Add(q);
            await db.SaveChangesAsync();
            return q.Id;
        });
    }

    private Task<Guid> RecordAsync(Loop.Org org, Guid employee, Guid qualification, DateOnly issued, DateOnly? expires) => InTenantAsync(org.Tenant, async db =>
    {
        var r = new EmployeeQualification { TenantId = org.Tenant, EmployeeId = employee, QualificationId = qualification, IssuedOn = issued, ExpiresOn = expires };
        db.EmployeeQualifications.Add(r);
        await db.SaveChangesAsync();
        return r.Id;
    });

    private Task<EmployeeQualification> ReadAsync(Guid id) => DbAsync(fx, db => db.EmployeeQualifications.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == id));

    private static string D(DateOnly d) => d.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);

    [SkippableFact]
    public async Task An_early_reminder_goes_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var ali = await PersonAsync(org);
        var q = await QualificationAsync(org);
        var ends = Today.AddDays(30);
        var record = await RecordAsync(org, ali.Employee, q, Today.AddYears(-1), ends);
        // Ends in 31 days: not yet within its 30 reminder days.
        var later = await RecordAsync(org, (await PersonAsync(org)).Employee, q, Today.AddYears(-1), Today.AddDays(31));

        Assert.Equal((1, 0, 0), await RunAsync(org.Tenant));

        var mail = Assert.Single(await MailsAsync(org.Tenant));
        Assert.Equal((EmailEvents.QualificationEnding, ali.Email), (mail.EventKey, mail.ToAddress));
        Assert.Equal($"Your Electrical licence ends on {D(ends)}.", mail.Subject);
        var push = Assert.Single(await PushesAsync(org.Tenant));
        Assert.Equal((ali.User, $"Your Electrical licence ends on {D(ends)}."), (push.UserId, push.Body));
        Assert.Equal(ends, (await ReadAsync(record)).RemindedFor);
        Assert.Null((await ReadAsync(later)).RemindedFor);

        // A second pass queues nothing.
        Assert.Equal((0, 0, 0), await RunAsync(org.Tenant));
        Assert.Single(await MailsAsync(org.Tenant));
        Assert.Single(await PushesAsync(org.Tenant));
    }

    [SkippableFact]
    public async Task The_markers_are_set_with_email_off()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var ali = await PersonAsync(org);
        var q = await QualificationAsync(org);
        var soon = await RecordAsync(org, ali.Employee, q, Today.AddYears(-1), Today.AddDays(10));
        var q2 = await QualificationAsync(org, "Crane licence");
        var gone = await RecordAsync(org, ali.Employee, q2, Today.AddYears(-1), Today.AddDays(-1));

        Assert.Equal((1, 1, 0), await RunAsync(org.Tenant));

        Assert.Empty(await MailsAsync(org.Tenant));
        Assert.Equal(Today.AddDays(10), (await ReadAsync(soon)).RemindedFor);
        Assert.Equal(Today.AddDays(-1), (await ReadAsync(gone)).EndedNotifiedFor);
        Assert.Equal((0, 0, 0), await RunAsync(org.Tenant));
    }

    [SkippableFact]
    public async Task The_ended_notice_goes_once_within_7_days()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var ali = await PersonAsync(org);
        var q = await QualificationAsync(org);
        var yesterday = Today.AddDays(-1);
        var record = await RecordAsync(org, ali.Employee, q, Today.AddYears(-1), yesterday);
        var q2 = await QualificationAsync(org, "Crane licence");
        var old = await RecordAsync(org, ali.Employee, q2, Today.AddYears(-1), Today.AddDays(-8));

        Assert.Equal((0, 1, 0), await RunAsync(org.Tenant));

        var mail = Assert.Single(await MailsAsync(org.Tenant));
        Assert.Equal($"Your Electrical licence ended on {D(yesterday)}.", mail.Subject);
        Assert.Equal(($"Your Electrical licence ended on {D(yesterday)}.", ali.User), (Assert.Single(await PushesAsync(org.Tenant)).Body, ali.User));
        Assert.Equal(yesterday, (await ReadAsync(record)).EndedNotifiedFor);
        Assert.Null((await ReadAsync(old)).EndedNotifiedFor);
        Assert.Equal((0, 0, 0), await RunAsync(org.Tenant));
        Assert.Single(await MailsAsync(org.Tenant));
    }

    [SkippableFact]
    public async Task No_reminder_after_a_renewal()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var ali = await PersonAsync(org);
        var q = await QualificationAsync(org);
        var soon = await RecordAsync(org, ali.Employee, q, Today.AddYears(-1), Today.AddDays(10));
        await RecordAsync(org, ali.Employee, q, Today.AddDays(5), Today.AddYears(1)); // the renewal already covers the day after
        var q2 = await QualificationAsync(org, "Crane licence");
        await RecordAsync(org, ali.Employee, q2, Today.AddYears(-2), Today.AddDays(-2));
        await RecordAsync(org, ali.Employee, q2, Today.AddDays(-3), Today.AddYears(1)); // renewed before it ended

        Assert.Equal((0, 0, 0), await RunAsync(org.Tenant));

        Assert.Empty(await MailsAsync(org.Tenant));
        Assert.Null((await ReadAsync(soon)).RemindedFor);
    }

    [SkippableFact]
    public async Task None_to_inactive_or_anonymised_people()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var inactive = await PersonAsync(org);
        var anonymised = await PersonAsync(org);
        var q = await QualificationAsync(org);
        await RecordAsync(org, inactive.Employee, q, Today.AddYears(-1), Today.AddDays(10));
        await RecordAsync(org, anonymised.Employee, q, Today.AddYears(-1), Today.AddDays(-1));
        await InTenantAsync(org.Tenant, async db =>
        {
            (await db.Employees.SingleAsync(e => e.Id == inactive.Employee)).IsActive = false;
            (await db.Employees.SingleAsync(e => e.Id == anonymised.Employee)).AnonymisedAt = Now;
            return await db.SaveChangesAsync();
        });

        Assert.Equal((0, 0, 0), await RunAsync(org.Tenant));
        Assert.Empty(await MailsAsync(org.Tenant));
        Assert.Empty(await PushesAsync(org.Tenant));
    }

    [SkippableFact]
    public async Task None_for_an_inactive_qualification()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var ali = await PersonAsync(org);
        var q = await QualificationAsync(org, active: false);
        await RecordAsync(org, ali.Employee, q, Today.AddYears(-1), Today.AddDays(10));
        await RecordAsync(org, ali.Employee, q, Today.AddYears(-2), Today.AddDays(-1));

        Assert.Equal((0, 0, 0), await RunAsync(org.Tenant));
        Assert.Empty(await MailsAsync(org.Tenant));
    }

    [SkippableFact]
    public async Task Reminders_follow_the_organizations_date()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = "Africa/Cairo");
        var ali = await PersonAsync(org);
        var q = await QualificationAsync(org, remindDays: 30);
        await RecordAsync(org, ali.Employee, q, new DateOnly(2025, 1, 4), new DateOnly(2027, 1, 4));

        // 21:30 UTC on 4 Dec is 23:30 in Cairo, still 4 Dec: 31 days to go.
        Assert.Equal((0, 0, 0), await RunAsync(org.Tenant, new DateTimeOffset(2026, 12, 4, 21, 30, 0, TimeSpan.Zero)));
        Assert.Empty(await MailsAsync(org.Tenant));
        // 22:30 UTC is 00:30 on 5 Dec in Cairo: 30 days to go.
        Assert.Equal((1, 0, 0), await RunAsync(org.Tenant, new DateTimeOffset(2026, 12, 4, 22, 30, 0, TimeSpan.Zero)));
        Assert.Equal("Your Electrical licence ends on 4 Jan 2027.", Assert.Single(await MailsAsync(org.Tenant)).Subject);
    }

    [SkippableFact]
    public async Task An_Arabic_holder_reads_Arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var ali = await PersonAsync(org, "ar");
        var q = await QualificationAsync(org);
        var ends = Today.AddDays(10);
        await RecordAsync(org, ali.Employee, q, Today.AddYears(-1), ends);

        Assert.Equal((1, 0, 0), await RunAsync(org.Tenant));

        var arabicDate = ends.ToString("d MMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("ar-EG"));
        var expected = $"تنتهي صلاحية رخصة كهرباء في {arabicDate}.";
        Assert.Equal(expected, Assert.Single(await MailsAsync(org.Tenant)).Subject);
        Assert.Equal(expected, Assert.Single(await PushesAsync(org.Tenant)).Body);
    }

    [SkippableFact]
    public async Task The_overdue_tool_notice_goes_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var ali = await PersonAsync(org);
        var (part, store) = await ToolPartAsync(org);
        var held = await CheckoutAsync(org, part, store, "U-0001", ali.Employee, Now.AddMinutes(-1), org.AdminId);
        // Not yet due: nothing.
        await CheckoutAsync(org, part, store, "U-0002", ali.Employee, Now.AddHours(2), org.AdminId);

        Assert.Equal((0, 0, 1), await RunAsync(org.Tenant));

        var sentence = "Insulation tester (U-0001) was due back at 6 Dec 2026 08:59 (UTC). Please return it.";
        var mail = Assert.Single(await MailsAsync(org.Tenant));
        Assert.Equal((EmailEvents.ToolOverdue, ali.Email, sentence), (mail.EventKey, mail.ToAddress, mail.Subject));
        var push = Assert.Single(await PushesAsync(org.Tenant));
        Assert.Equal((ali.User, sentence), (push.UserId, push.Body));
        Assert.NotNull((await DbAsync(fx, db => db.ToolCheckouts.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == held))).OverdueNotifiedAt);

        Assert.Equal((0, 0, 0), await RunAsync(org.Tenant));
        Assert.Single(await MailsAsync(org.Tenant));

        // With no holder employee, the person who checked it out hears (the admin here; e-mail goes to their login).
        var bare = await CheckoutAsync(org, part, store, "U-0003", null, Now.AddMinutes(-5), org.AdminId, workOrder: true);
        Assert.Equal((0, 0, 1), await RunAsync(org.Tenant));
        Assert.Contains(await MailsAsync(org.Tenant), m => m.ToAddress == org.AdminEmail && m.EntityId == bare);
    }

    [SkippableFact]
    public async Task At_most_200_records_per_organization_per_pass()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var ali = await PersonAsync(org);
        await InTenantAsync(org.Tenant, async db =>
        {
            for (var i = 0; i < 201; i++)
            {
                var q = new Qualification { TenantId = org.Tenant, Code = $"B{i:000}", Name = $"Badge {i}", Kind = QualificationKind.Training, RemindDays = 30 };
                db.Qualifications.Add(q);
                db.EmployeeQualifications.Add(new EmployeeQualification { TenantId = org.Tenant, EmployeeId = ali.Employee, QualificationId = q.Id, IssuedOn = Today.AddYears(-1), ExpiresOn = Today.AddDays(10) });
            }
            return await db.SaveChangesAsync();
        });

        Assert.Equal((200, 0, 0), await RunAsync(org.Tenant));
        Assert.Equal(200, (await MailsAsync(org.Tenant)).Count);
        Assert.Equal((1, 0, 0), await RunAsync(org.Tenant));
        Assert.Equal(201, (await MailsAsync(org.Tenant)).Count);
    }

    [SkippableFact]
    public async Task Overdue_tools_go_first_in_a_pass()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var ali = await PersonAsync(org);
        await InTenantAsync(org.Tenant, async db =>
        {
            for (var i = 0; i < 200; i++)
            {
                var q = new Qualification { TenantId = org.Tenant, Code = $"B{i:000}", Name = $"Badge {i}", Kind = QualificationKind.Training, RemindDays = 30 };
                db.Qualifications.Add(q);
                db.EmployeeQualifications.Add(new EmployeeQualification { TenantId = org.Tenant, EmployeeId = ali.Employee, QualificationId = q.Id, IssuedOn = Today.AddYears(-1), ExpiresOn = Today.AddDays(10) });
            }
            return await db.SaveChangesAsync();
        });
        var (part, store) = await ToolPartAsync(org);
        await CheckoutAsync(org, part, store, "U-0001", ali.Employee, Now.AddMinutes(-1), org.AdminId);

        Assert.Equal((199, 0, 1), await RunAsync(org.Tenant));
        Assert.Single(await MailsAsync(org.Tenant), m => m.EventKey == EmailEvents.ToolOverdue);
    }

    [SkippableFact]
    public async Task The_overdue_time_is_in_the_organizations_zone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = "Africa/Cairo");
        var ali = await PersonAsync(org);
        var (part, store) = await ToolPartAsync(org);
        await CheckoutAsync(org, part, store, "U-0001", ali.Employee, Now.AddMinutes(-1), org.AdminId);

        Assert.Equal((0, 0, 1), await RunAsync(org.Tenant));

        // 08:59 UTC is 10:59 in Cairo in December.
        Assert.Equal("Insulation tester (U-0001) was due back at 6 Dec 2026 10:59 (Africa/Cairo). Please return it.", Assert.Single(await MailsAsync(org.Tenant)).Subject);
    }

    [SkippableFact]
    public async Task An_Arabic_holder_reads_the_overdue_sentence_in_Arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = "Africa/Cairo");
        var ali = await PersonAsync(org, "ar");
        var (part, store) = await ToolPartAsync(org);
        await CheckoutAsync(org, part, store, "U-0001", ali.Employee, Now.AddMinutes(-1), org.AdminId);

        Assert.Equal((0, 0, 1), await RunAsync(org.Tenant));

        string when;
        using (FourC.Cmms.Api.Infrastructure.Translator.Use("ar")) when = FourC.Cmms.Api.Features.EmailTemplates.When(Now.AddMinutes(-1), "Africa/Cairo");
        var expected = $"كان موعد إعادة جهاز اختبار العزل (U-0001) في {when}. يُرجى إعادتها.";
        Assert.Equal(expected, Assert.Single(await MailsAsync(org.Tenant)).Subject);
        Assert.Equal(expected, Assert.Single(await PushesAsync(org.Tenant)).Body);
        // No English left but the unit number and the zone's own name.
        var english = System.Text.RegularExpressions.Regex.Matches(expected.Replace("U-0001", "").Replace("Africa/Cairo", ""), "[A-Za-z]{2,}");
        Assert.Empty(english);
    }

    [SkippableFact]
    public async Task The_bell_counts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);

        // Nothing set up: both are 0.
        var empty = await Ok(await org.Admin.GetAsync("/api/alerts"));
        Assert.Equal((0, 0), (empty.GetProperty("qualificationsEnding").GetInt32(), empty.GetProperty("toolsOverdue").GetInt32()));

        var a = await PersonAsync(org);
        var b = await PersonAsync(org);
        var c = await PersonAsync(org);
        var q = await QualificationAsync(org);
        var today = Loop.Today;
        await RecordAsync(org, a.Employee, q, today.AddYears(-1), today.AddDays(10));          // ends in 10 days
        await RecordAsync(org, b.Employee, q, today.AddYears(-2), today.AddDays(-20));         // ended 20 days ago
        await RecordAsync(org, c.Employee, q, today.AddYears(-2), today.AddDays(-5));          // replaced by a later record: not counted
        await RecordAsync(org, c.Employee, q, today.AddDays(-5), today.AddYears(1));
        var (part, store) = await ToolPartAsync(org);
        await CheckoutAsync(org, part, store, "U-0001", a.Employee, DateTimeOffset.UtcNow.AddMinutes(-1), org.AdminId);
        await CheckoutAsync(org, part, store, "U-0002", a.Employee, DateTimeOffset.UtcNow.AddHours(3), org.AdminId);   // not due yet
        var back = await CheckoutAsync(org, part, store, "U-0003", a.Employee, DateTimeOffset.UtcNow.AddMinutes(-30), org.AdminId);
        await InTenantAsync(org.Tenant, async db =>
        {
            var row = await db.ToolCheckouts.SingleAsync(x => x.Id == back);
            row.ReturnedAt = DateTimeOffset.UtcNow; row.ReturnedById = org.AdminId; row.ReturnedByName = "Admin"; row.Hours = 0;
            return await db.SaveChangesAsync();
        });

        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager");
        var seen = await Ok(await manager.Client.GetAsync("/api/alerts"));
        Assert.Equal((2, 1), (seen.GetProperty("qualificationsEnding").GetInt32(), seen.GetProperty("toolsOverdue").GetInt32()));

        // A technician may view tools but not manage people.
        var tech = await UserAsync(fx, org.Admin, "Technician");
        var limited = await Ok(await tech.Client.GetAsync("/api/alerts"));
        Assert.Equal(JsonValueKind.Null, limited.GetProperty("qualificationsEnding").ValueKind);
        Assert.Equal(1, limited.GetProperty("toolsOverdue").GetInt32());
        var viewer = await UserAsync(fx, org.Admin, "Requester");
        Assert.Equal(JsonValueKind.Null, (await Ok(await viewer.Client.GetAsync("/api/alerts"))).GetProperty("toolsOverdue").ValueKind);
    }

    // ---------------- Helpers ----------------

    private Task<(Guid Part, Guid Store)> ToolPartAsync(Loop.Org org) => InTenantAsync(org.Tenant, async db =>
    {
        var part = new Part { TenantId = org.Tenant, PartNumber = $"TL-{Guid.NewGuid():N}"[..12], Name = "Insulation tester", NameAr = "جهاز اختبار العزل", UnitOfMeasure = "ea", IsSerialTracked = true, IsTool = true };
        var store = new Store { TenantId = org.Tenant, Code = $"ST{Guid.NewGuid():N}"[..8], Name = "Crib", SiteId = org.Site };
        db.AddRange(part, store);
        await db.SaveChangesAsync();
        return (part.Id, store.Id);
    });

    /// <summary>An open checkout of a new unit numbered <paramref name="unitNumber"/>, due back at <paramref name="due"/>.</summary>
    private Task<Guid> CheckoutAsync(Loop.Org org, Guid part, Guid store, string unitNumber, Guid? holder, DateTimeOffset due, Guid outBy, bool workOrder = false) => InTenantAsync(org.Tenant, async db =>
    {
        var unit = new Asset { TenantId = org.Tenant, AssetNumber = $"{unitNumber}", Name = "Insulation tester unit", SiteId = org.Site, PartId = part, SerialNumber = Guid.NewGuid().ToString("N")[..8] };
        db.Assets.Add(unit);
        Guid? wo = null;
        if (workOrder)
        {
            var w = new FourC.Cmms.Core.Work.WorkOrder { TenantId = org.Tenant, Number = $"WO-{Guid.NewGuid():N}"[..14], Title = "Test the panel", SiteId = org.Site };
            db.WorkOrders.Add(w);
            wo = w.Id;
        }
        var checkout = new ToolCheckout
        {
            TenantId = org.Tenant, UnitId = unit.Id, PartId = part, StoreId = store, SiteId = org.Site, EmployeeId = holder, WorkOrderId = wo,
            OutAt = due.AddHours(-4), OutById = outBy, OutByName = "Admin", DueBackAt = due, Rate = 5m,
        };
        db.ToolCheckouts.Add(checkout);
        await db.SaveChangesAsync();
        return checkout.Id;
    });

    private async Task<T> InTenantAsync<T>(Guid tenant, Func<CmmsDbContext, Task<T>> work)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant));
        return await work(db);
    }
}
