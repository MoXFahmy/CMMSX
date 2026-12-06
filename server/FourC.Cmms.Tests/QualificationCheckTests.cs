using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Qualifications;
using FourC.Cmms.Api.Features.Safety;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Pm12;
using static FourC.Cmms.Tests.SafetyRig;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.41.0 Task 4: qualification requirements on work templates, permit types and work orders; the copies at creation and generation; the lifted
/// load; the check (organization date, job day, levels) and its route; the work order's own list and the detail's part.
/// </summary>
public class QualificationCheckTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Ended3Dec = "Ali Hassan can't be put on this job. Electrical work needs a valid Electrical licence: ended on 3 Dec 2026.";
    private const string Banner = "Ali Hassan has no valid Electrical licence, which Electrical work needs. The permit can't be issued while they are on the job.";
    private const string BannerAr = "لا توجد صلاحية سارية لـرخصة كهربائية لدى Ali Hassan، وهي مطلوبة لـأعمال كهربائية. لا يمكن إصدار التصريح ما دام الشخص على هذا العمل.";
    private const string NotOpen = "This work order is no longer open, so its plan can't change. Reopen it first.";
    private static readonly DateOnly EndedOn = new(2026, 12, 3);

    // ---------------- Helpers ----------------

    private static async Task<Guid> QualificationAsync(HttpClient c, string code, string name, string? nameAr = null) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/qualifications", new { code, name, nameAr, kind = "Licence", validityMonths = 36, remindDays = 30, isActive = true })));

    private static async Task<Guid> PersonAsync(HttpClient c, string code, string fullName) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/employees", new { code, fullName, email = Addr(code.ToLowerInvariant()) })));

    private static async Task RecordAsync(HttpClient c, Guid employee, Guid qualification, DateOnly issued, DateOnly? expires) =>
        await Ok(await c.PostAsJsonAsync($"/api/employees/{employee}/qualifications",
            new { qualificationId = qualification, issuedOn = Iso(issued), expiresOn = expires is { } e ? Iso(e) : null }));

    private Task<Guid> TypeIdAsync(Loop.Org org, string code) =>
        DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == org.Tenant && t.Code == code && !t.IsDeleted).Select(t => t.Id).SingleAsync());

    private static async Task<JsonElement> TypeViewAsync(HttpClient c, Guid type) =>
        (await Ok(await c.GetAsync("/api/permit-types"))).EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == type);

    /// <summary>Saves the permit type as the screen shows it, with <paramref name="qualificationIds"/> (left out when null).</summary>
    private static async Task<HttpResponseMessage> SaveTypeAsync(HttpClient c, Guid type, Guid[]? qualificationIds, bool? isActive = null)
    {
        var body = JsonSerializer.Deserialize<Dictionary<string, object?>>((await TypeViewAsync(c, type)).GetRawText())!;
        body.Remove("qualificationIds");
        if (qualificationIds is not null) body["qualificationIds"] = qualificationIds;
        if (isActive is { } on) body["isActive"] = on;
        return await c.PutAsJsonAsync($"/api/permit-types/{type}", body);
    }

    private static async Task<Guid> NewTypeAsync(HttpClient c, string code) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/permit-types", new
        {
            code, name = $"Type {code}", gasTestRequired = false, gasReadings = Array.Empty<object>(), maxValidityHours = 8, needsApproval = false,
            questions = Array.Empty<object>(), extraSignatures = Array.Empty<object>(),
        })));

    private static Task<HttpResponseMessage> PlanAsync(HttpClient c, string path, params Guid[] types) =>
        c.PostAsJsonAsync(path, new { items = types.Select(t => new { permitTypeId = t, fromAi = false }).ToArray() });

    private static async Task<Guid> WorkAsync(HttpClient c, Loop.Org org, Guid? template = null, Guid[]? assignees = null, Guid? asset = null, Guid? location = null) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Panel job", siteId = org.Site, locationId = location ?? org.Location, assetId = asset, templateId = template, assigneeIds = assignees,
            priority = "Medium", type = "Corrective",
        })));

    private Task<List<Guid>?> ListAsync(Guid workOrder) =>
        DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == workOrder).Select(w => w.QualificationIds).SingleAsync());

    private static async Task<JsonElement> DetailAsync(HttpClient c, Guid workOrder, string? language = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/work-orders/{workOrder}");
        if (language is not null) request.Headers.Add("Accept-Language", language);
        return (await Ok(await c.SendAsync(request))).GetProperty("qualifications");
    }

    private static Task<HttpResponseMessage> EditListAsync(HttpClient c, Guid workOrder, params Guid[] ids) =>
        c.PutAsJsonAsync($"/api/work-orders/{workOrder}/qualifications", new { qualificationIds = ids });

    /// <summary>A context of the organization, unlimited unless <paramref name="sites"/> and <paramref name="branches"/> limit it.</summary>
    private static CmmsDbContext Context(IServiceScope scope, Guid tenant, IReadOnlyList<Guid>? sites = null, IReadOnlyList<string>? branches = null) =>
        new(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant, null, "Test", siteIds: sites, branchPaths: branches));

    private async Task<IReadOnlyList<QualificationNeed>> NeedsAsync(Loop.Org org, Guid workOrder)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = Context(scope, org.Tenant);
        var w = await db.WorkOrders.Include(x => x.Assets).SingleAsync(x => x.Id == workOrder);
        return await QualificationCheck.NeedsAsync(db, w, CancellationToken.None);
    }

    /// <summary>The standard ELEC type needs <paramref name="qualification"/>.</summary>
    private async Task<Guid> ElecNeedsAsync(Loop.Org org, Guid qualification)
    {
        var elec = await TypeIdAsync(org, "ELEC");
        await Ok(await SaveTypeAsync(org.Admin, elec, [qualification]));
        return elec;
    }

    // ---------------- Tests ----------------

    [SkippableFact]
    public async Task Nothing_to_check_without_requirements()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var ali = await PersonAsync(org.Admin, "ALI", "Ali Hassan");
        var wo = await WorkAsync(org.Admin, org, assignees: [ali]);
        await RequireAsync(fx, wo, "ELEC");

        // No qualification in the organization: nothing to check, and the page's part is empty.
        Assert.Empty(await NeedsAsync(org, wo));
        var empty = await DetailAsync(org.Admin, wo);
        Assert.Empty(empty.GetProperty("needed").EnumerateArray());
        Assert.Empty(empty.GetProperty("gaps").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("banner").ValueKind);

        // A qualification nothing asks for: still nothing.
        await QualificationAsync(org.Admin, "ELIC", "Electrical licence");
        Assert.Empty(await NeedsAsync(org, wo));
        var detail = await DetailAsync(org.Admin, wo);
        Assert.Empty(detail.GetProperty("needed").EnumerateArray());
        Assert.Empty(detail.GetProperty("gaps").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("banner").ValueKind);
    }

    [SkippableFact]
    public async Task Templates_copy_and_permit_types_are_read_live()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var fork = await QualificationAsync(org.Admin, "FORK", "Forklift licence");
        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence");
        var template = await TemplateAsync(org.Admin, "QT1", ["Look"], new() { ["qualificationIds"] = new[] { fork, fork } });
        Assert.Equal([fork], (await Ok(await org.Admin.GetAsync($"/api/pm-tasks/{template}"))).GetProperty("qualificationIds").EnumerateArray().Select(x => x.GetGuid()));

        // A new work order from the template copies its list.
        var wo = await WorkAsync(org.Admin, org, template);
        Assert.Equal([fork], await ListAsync(wo));
        var needed = (await DetailAsync(org.Admin, wo)).GetProperty("needed").EnumerateArray().Single();
        Assert.Equal((fork, "warn", "template"), (needed.GetProperty("id").GetGuid(), needed.GetProperty("level").GetString(), needed.GetProperty("source").GetString()));

        // Editing the template afterwards doesn't reach the work order (a copy); a template edit that leaves the list out keeps it.
        await Ok(await org.Admin.PutAsJsonAsync($"/api/pm-tasks/{template}", new { code = "QT1", name = "Template QT1", steps = new[] { "Look" }, isActive = true, qualificationIds = new[] { elic } }));
        await Ok(await org.Admin.PutAsJsonAsync($"/api/pm-tasks/{template}", new { code = "QT1", name = "Template QT1", steps = new[] { "Look" }, isActive = true }));
        Assert.Equal([elic], (await Ok(await org.Admin.GetAsync($"/api/pm-tasks/{template}"))).GetProperty("qualificationIds").EnumerateArray().Select(x => x.GetGuid()));
        Assert.Equal([fork], await ListAsync(wo));
        // ...and FORK is no longer in the template's current list, so the work order's own copy reads as added.
        Assert.Equal("added", (await DetailAsync(org.Admin, wo)).GetProperty("needed").EnumerateArray().Single().GetProperty("source").GetString());

        // A permit type is read live: ELEC, required after creation, gains ELIC after that, and the Block need appears.
        await RequireAsync(fx, wo, "ELEC");
        Assert.Equal([(fork, QualificationLevel.Warn)], (await NeedsAsync(org, wo)).Select(n => (n.QualificationId, n.Level)));
        var elec = await ElecNeedsAsync(org, elic);
        Assert.Equal([elic], (await TypeViewAsync(org.Admin, elec)).GetProperty("qualificationIds").EnumerateArray().Select(x => x.GetGuid()));
        Assert.Equal([new QualificationNeed(elic, QualificationLevel.Block, elec), new QualificationNeed(fork, QualificationLevel.Warn, null)], await NeedsAsync(org, wo));
        var block = (await DetailAsync(org.Admin, wo)).GetProperty("needed").EnumerateArray().First();
        Assert.Equal(("block", "permitType", "Electrical work"),
            (block.GetProperty("level").GetString(), block.GetProperty("source").GetString(), block.GetProperty("permitType").GetProperty("name").GetString()));

        // A permit type saved without the list keeps it; an empty list clears it.
        await Ok(await SaveTypeAsync(org.Admin, elec, null));
        Assert.Equal([elic], (await TypeViewAsync(org.Admin, elec)).GetProperty("qualificationIds").EnumerateArray().Select(x => x.GetGuid()));
        await Ok(await SaveTypeAsync(org.Admin, elec, []));
        Assert.Empty((await TypeViewAsync(org.Admin, elec)).GetProperty("qualificationIds").EnumerateArray());
        Assert.Null(await DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.Id == elec).Select(t => t.QualificationIds).SingleAsync()));

        // The limits: at most 10, all known.
        Assert.Contains(QualificationRules.TooManyListed, await Bad(await SaveTypeAsync(org.Admin, elec, Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).ToArray())));
        Assert.Contains("Unknown qualification.", await Bad(await SaveTypeAsync(org.Admin, elec, [Guid.NewGuid()])));
        Assert.Contains(QualificationRules.TooManyListed, await Bad(await org.Admin.PutAsJsonAsync($"/api/pm-tasks/{template}",
            new { code = "QT1", name = "Template QT1", steps = new[] { "Look" }, isActive = true, qualificationIds = Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).ToArray() })));
        Assert.Contains("Unknown qualification.", await Bad(await org.Admin.PutAsJsonAsync($"/api/pm-tasks/{template}",
            new { code = "QT1", name = "Template QT1", steps = new[] { "Look" }, isActive = true, qualificationIds = new[] { Guid.NewGuid() } })));
    }

    [SkippableFact]
    public async Task PM_generation_takes_the_union_of_round_templates()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var fork = await QualificationAsync(org.Admin, "FORK", "Forklift licence");
        var cse = await QualificationAsync(org.Admin, "CSE-T", "Confined space training");
        var routine = await TemplateAsync(org.Admin, "RT", ["Look"], new() { ["qualificationIds"] = new[] { fork } });
        var own = await TemplateAsync(org.Admin, "OWN", ["Enter the tank"], new() { ["qualificationIds"] = new[] { cse, fork } });
        var (a, b) = (await AssetAsync(org.Admin, org.Site, "Tank A"), await AssetAsync(org.Admin, org.Site, "Tank B"));

        // A round: the PM template's list, then the covered assets' own templates' lists, each id once.
        var round = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, routine, Today, assets: [a, b],
            extra: new() { ["assetTemplates"] = new[] { new { assetId = b, pmTaskId = own } } })));
        var wo = (await GenerateAsync(org.Admin, Today, round)).EnumerateArray().Single().GetProperty("workOrderId").GetGuid();
        Assert.Equal([fork, cse], await ListAsync(wo));

        // A group PM: each child has its own template's list.
        var group = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, routine, Today, assets: [a, b],
            extra: new() { ["multiAssetMode"] = "Group", ["name"] = "Tanks", ["assetTemplates"] = new[] { new { assetId = b, pmTaskId = own } } })));
        var groupId = (await GenerateAsync(org.Admin, Today, group)).EnumerateArray().Single().GetProperty("groupId").GetGuid();
        var children = await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.GroupId == groupId).Select(w => new { w.AssetId, w.QualificationIds }).ToListAsync());
        Assert.Equal([fork], children.Single(c => c.AssetId == a).QualificationIds);
        Assert.Equal([cse, fork], children.Single(c => c.AssetId == b).QualificationIds);

        // A template without a list gives none (stored as null, not an empty list).
        var bare = await TemplateAsync(org.Admin, "BARE", ["Look"]);
        var single = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, bare, Today, asset: a)));
        var plain = (await GenerateAsync(org.Admin, Today, single)).EnumerateArray().Single().GetProperty("workOrderId").GetGuid();
        Assert.Null(await ListAsync(plain));
    }

    [SkippableFact]
    public async Task The_check_route_answers_before_saving()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence", "رخصة كهربائية");
        var fork = await QualificationAsync(org.Admin, "FORK", "Forklift licence");
        var elec = await ElecNeedsAsync(org, elic);
        var template = await TemplateAsync(org.Admin, "CHK", ["Open the panel"]);
        await Ok(await PlanAsync(org.Admin, $"/api/pm-tasks/{template}/safety-items", elec));
        var ali = await PersonAsync(org.Admin, "ALI", "Ali Hassan");
        var sara = await PersonAsync(org.Admin, "SARA", "Sara Adel");
        await RecordAsync(org.Admin, ali, elic, EndedOn.AddYears(-3).AddDays(1), EndedOn);
        await RecordAsync(org.Admin, sara, elic, Today.AddYears(-1), null);

        var answer = await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications/check", new { pmTaskId = template, siteId = org.Site, employeeIds = new[] { ali, sara } }));
        Assert.Equal(Iso(Today), answer.GetProperty("day").GetString());
        var people = answer.GetProperty("people").EnumerateArray().ToList();
        Assert.Equal([ali, sara], people.Select(p => p.GetProperty("employeeId").GetGuid()));
        Assert.Equal("block", people[0].GetProperty("level").GetString());
        Assert.Equal([Ended3Dec], people[0].GetProperty("messages").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(JsonValueKind.Null, people[1].GetProperty("level").ValueKind);
        Assert.Empty(people[1].GetProperty("messages").EnumerateArray());

        // The unsaved own list warns; a block and a warn for the same person come block first.
        var both = await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications/check",
            new { pmTaskId = template, siteId = org.Site, qualificationIds = new[] { fork }, employeeIds = new[] { ali, sara } }));
        var withWarn = both.GetProperty("people").EnumerateArray().ToList();
        Assert.Equal([Ended3Dec, "Ali Hassan has no valid Forklift licence for this job: none recorded."], withWarn[0].GetProperty("messages").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(("warn", "Sara Adel has no valid Forklift licence for this job: none recorded."),
            (withWarn[1].GetProperty("level").GetString(), withWarn[1].GetProperty("messages").EnumerateArray().Single().GetString()));

        // In Arabic: the sentence and its state words, the date in Arabic.
        using var arabic = new HttpRequestMessage(HttpMethod.Post, "/api/qualifications/check")
        {
            Content = JsonContent.Create(new { pmTaskId = template, employeeIds = new[] { ali } }),
        };
        arabic.Headers.Add("Accept-Language", "ar");
        var ar = (await Ok(await org.Admin.SendAsync(arabic))).GetProperty("people").EnumerateArray().Single().GetProperty("messages").EnumerateArray().Single().GetString();
        Assert.Equal("لا يمكن إضافة Ali Hassan إلى هذا العمل. يلزم لـأعمال كهربائية وجود صلاحية سارية لـرخصة كهربائية: انتهت الصلاحية في 3 ديسمبر 2026.", ar);

        // A saved work order: its own requirements; a day given counts (never before today).
        var wo = await WorkAsync(org.Admin, org, template);
        var saved = await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications/check", new { workOrderId = wo, employeeIds = new[] { ali }, day = Iso(Today.AddDays(5)) }));
        Assert.Equal(Iso(Today.AddDays(5)), saved.GetProperty("day").GetString());
        Assert.Equal("block", saved.GetProperty("people").EnumerateArray().Single().GetProperty("level").GetString());
        var past = await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications/check", new { workOrderId = wo, employeeIds = new[] { ali }, day = Iso(Today.AddDays(-5)) }));
        Assert.Equal(Iso(Today), past.GetProperty("day").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PostAsJsonAsync("/api/qualifications/check", new { workOrderId = Guid.NewGuid(), employeeIds = new[] { ali } })).StatusCode);
    }

    [SkippableFact]
    public async Task The_lifted_load()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence");
        var elec = await ElecNeedsAsync(org, elic);
        var other = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/locations",
            new { siteId = org.Site, code = "L2", name = "Yard", type = "Building", criticality = "Medium", isActive = true })));
        var inBranch = await WorkAsync(org.Admin, org);
        var outside = await WorkAsync(org.Admin, org, location: other);
        // Required by someone else (the rig writes the rows as another person would).
        await RequireAsync(fx, inBranch, "ELEC");
        await RequireAsync(fx, outside, "ELEC");
        var branch = await DbAsync(fx, db => db.Locations.IgnoreQueryFilters().Where(l => l.Id == org.Location).Select(l => l.Path).SingleAsync());

        using var scope = fx.Factory!.Services.CreateScope();
        await using var planner = Context(scope, org.Tenant, [org.Site], [branch]);
        var w = await planner.WorkOrders.SingleAsync(x => x.Id == inBranch);
        Assert.Equal([new QualificationNeed(elic, QualificationLevel.Block, elec)], await QualificationCheck.NeedsAsync(planner, w, CancellationToken.None));

        // Work outside the branch: the planner's own filter hides its requirements, the check's lifted load still reads them.
        await using var admin = Context(scope, org.Tenant);
        var hidden = await admin.WorkOrders.AsNoTracking().SingleAsync(x => x.Id == outside);
        Assert.False(await planner.WorkOrderPermitRequirements.AnyAsync(r => r.WorkOrderId == outside));
        Assert.Equal([new QualificationNeed(elic, QualificationLevel.Block, elec)], await QualificationCheck.NeedsAsync(planner, hidden, CancellationToken.None));
        var rows = await QualificationRows.LoadManyAsync(planner, org.Tenant, [inBranch, outside], CancellationToken.None);
        Assert.All(new[] { inBranch, outside }, id => Assert.Equal([elec], rows[id].PermitTypes.Select(t => t.PermitTypeId)));

        // Another organization's work order is never read.
        var stranger = await OrgAsync(fx, emailOn: false);
        await using var theirs = Context(scope, stranger.Tenant);
        Assert.Empty((await QualificationRows.LoadAsync(theirs, stranger.Tenant, inBranch, CancellationToken.None)).PermitTypes);
    }

    [SkippableFact]
    public async Task Today_is_the_organizations_date()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = "Africa/Cairo");
        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence");
        var elec = await ElecNeedsAsync(org, elic);
        var ali = await PersonAsync(org.Admin, "ALI", "Ali Hassan");
        await RecordAsync(org.Admin, ali, elic, new DateOnly(2025, 12, 6), new DateOnly(2026, 12, 5));
        IReadOnlyList<QualificationNeed> needs = [new QualificationNeed(elic, QualificationLevel.Block, elec)];

        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = Context(scope, org.Tenant);
        var w = new WorkOrder { Number = "TODAY", Title = "No day", SiteId = org.Site }; // no planned or due day

        // 21:30 UTC is 23:30 in Cairo: still 5 Dec, the last valid day.
        var late = new DateTimeOffset(2026, 12, 5, 21, 30, 0, TimeSpan.Zero);
        Assert.Equal(new DateOnly(2026, 12, 5), await QualificationCheck.TodayAsync(db, late, CancellationToken.None));
        Assert.Empty((await QualificationCheck.CheckAsync(db, needs, [ali], await QualificationCheck.JobDayAsync(db, w, late, CancellationToken.None), CancellationToken.None)).Problems);

        // 22:30 UTC is 00:30 on 6 Dec in Cairo: the licence ended on 5 Dec.
        var midnight = new DateTimeOffset(2026, 12, 5, 22, 30, 0, TimeSpan.Zero);
        Assert.Equal(new DateOnly(2026, 12, 6), await QualificationCheck.TodayAsync(db, midnight, CancellationToken.None));
        var gap = Assert.Single((await QualificationCheck.CheckAsync(db, needs, [ali], await QualificationCheck.JobDayAsync(db, w, midnight, CancellationToken.None),
            CancellationToken.None)).Problems);
        Assert.Equal((QualificationStatus.Ended, new DateOnly(2026, 12, 5)), (gap.State.Status, gap.State.On!.Value));
        Assert.Equal("ended on 5 Dec 2026", gap.StateText());
        Assert.Equal("Ali Hassan can't be put on this job. Electrical work needs a valid Electrical licence: ended on 5 Dec 2026.", gap.BlockText());

        // A planned day is the job day; one before today counts as today.
        w.PlannedStart = new DateOnly(2026, 12, 9);
        Assert.Equal(new DateOnly(2026, 12, 9), await QualificationCheck.JobDayAsync(db, w, late, CancellationToken.None));
        w.PlannedStart = new DateOnly(2026, 12, 1);
        Assert.Equal(new DateOnly(2026, 12, 5), await QualificationCheck.JobDayAsync(db, w, late, CancellationToken.None));
    }

    [SkippableFact]
    public async Task Inactive_and_deleted_qualifications_are_not_checked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var kept = await QualificationAsync(org.Admin, "KEPT", "Kept licence");
        var paused = await QualificationAsync(org.Admin, "PAUSE", "Paused licence");
        var gone = await QualificationAsync(org.Admin, "GONE", "Gone licence");
        var ali = await PersonAsync(org.Admin, "ALI", "Ali Hassan");
        var wo = await WorkAsync(org.Admin, org, assignees: [ali]);
        await Ok(await EditListAsync(org.Admin, wo, kept, paused, gone));
        await ElecNeedsAsync(org, paused);
        await RequireAsync(fx, wo, "ELEC");
        Assert.Equal([paused, kept, gone], (await NeedsAsync(org, wo)).Select(n => n.QualificationId));

        await DbAsync(fx, db => db.Qualifications.IgnoreQueryFilters().Where(q => q.Id == paused).ExecuteUpdateAsync(s => s.SetProperty(q => q.IsActive, false)));
        await DbAsync(fx, db => db.Qualifications.IgnoreQueryFilters().Where(q => q.Id == gone).ExecuteUpdateAsync(s => s.SetProperty(q => q.IsDeleted, true)));

        // Only the active one is needed; the lists keep the ids.
        Assert.Equal([new QualificationNeed(kept, QualificationLevel.Warn, null)], await NeedsAsync(org, wo));
        Assert.Equal([kept, paused, gone], await ListAsync(wo));
        var detail = await DetailAsync(org.Admin, wo);
        Assert.Equal([kept], detail.GetProperty("needed").EnumerateArray().Select(n => n.GetProperty("id").GetGuid()));
        Assert.Equal([kept], detail.GetProperty("gaps").EnumerateArray().Select(g => g.GetProperty("qualificationId").GetGuid()));
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("banner").ValueKind);
    }

    [SkippableFact]
    public async Task The_work_order_list_is_edited_with_workorders_edit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var fork = await QualificationAsync(org.Admin, "FORK", "Forklift licence");
        var ali = await PersonAsync(org.Admin, "ALI", "Ali Hassan");
        var sara = await PersonAsync(org.Admin, "SARA", "Sara Adel");
        await RecordAsync(org.Admin, sara, fork, Today.AddYears(-1), null);
        var wo = await WorkAsync(org.Admin, org, assignees: [ali, sara]);

        // Adding FORK warns about the person on the job without it; it is saved anyway.
        var answer = await Ok(await EditListAsync(org.Admin, wo, fork));
        Assert.Equal(["Ali Hassan has no valid Forklift licence for this job: none recorded."], answer.GetProperty("qualificationWarnings").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal([fork], answer.GetProperty("qualificationIds").EnumerateArray().Select(x => x.GetGuid()));
        Assert.Equal([fork], await ListAsync(wo));
        Assert.Equal("added", (await DetailAsync(org.Admin, wo)).GetProperty("needed").EnumerateArray().Single().GetProperty("source").GetString());
        // Saving the same list again checks nobody again.
        Assert.Empty((await Ok(await EditListAsync(org.Admin, wo, fork))).GetProperty("qualificationWarnings").EnumerateArray());

        // The limits, and an empty list stored as none.
        Assert.Contains(QualificationRules.TooManyListed, await Bad(await EditListAsync(org.Admin, wo, Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).ToArray())));
        Assert.Contains("Unknown qualification.", await Bad(await EditListAsync(org.Admin, wo, Guid.NewGuid())));
        Assert.Equal([fork], await ListAsync(wo));
        await Ok(await EditListAsync(org.Admin, wo));
        Assert.Null(await ListAsync(wo));

        // Someone without workorders.edit can't.
        var tech = await UserAsync(fx, org.Admin, "Technician");
        Assert.Equal(HttpStatusCode.Forbidden, (await EditListAsync(tech.Client, wo, fork)).StatusCode);
    }

    [SkippableFact]
    public async Task Planned_types_mirror_the_missing_list()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (hot, cse, elec, hgt, exc) = (await TypeIdAsync(org, "HOT"), await TypeIdAsync(org, "CSE"), await TypeIdAsync(org, "ELEC"), await TypeIdAsync(org, "HGT"),
            await TypeIdAsync(org, "EXC"));
        var (x1, x2) = (await NewTypeAsync(org.Admin, "X1"), await NewTypeAsync(org.Admin, "X2"));
        var template = await TemplateAsync(org.Admin, "PLN", ["Look"]);
        var asset = await AssetAsync(org.Admin, org.Site, "Press");
        await Ok(await PlanAsync(org.Admin, $"/api/pm-tasks/{template}/safety-items", hot, cse, elec));
        await Ok(await PlanAsync(org.Admin, $"/api/assets/{asset}/safety-items", x2, hgt, exc, x1));
        await Ok(await SaveTypeAsync(org.Admin, x2, null, isActive: false));

        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = Context(scope, org.Tenant);
        async Task<List<Guid>> MissingAsync(WorkOrder w)
        {
            var sources = await SafetyPlans.SourcesAsync(db, w, CancellationToken.None);
            return (await SafetyPlans.MissingAsync(db, w, sources, new SafetyPlans.Present([], [], [], 1, 1), CancellationToken.None)).Types.Select(t => t.TypeId).ToList();
        }

        // Six active planned types (the inactive one left out) give five, in plan order: the template's first.
        var single = new WorkOrder { Number = "PLAN-1", Title = "New", SiteId = org.Site, PmTaskId = template, AssetId = asset };
        List<Guid> five = [hot, cse, elec, hgt, exc];
        Assert.Equal(five, await SafetyPlans.PlannedTypeIdsAsync(db, template, asset, CancellationToken.None));
        Assert.Equal(five, await SafetyPlans.PlannedTypeIdsAsync(db, single, CancellationToken.None));
        Assert.Equal(five, await MissingAsync(single));

        // With round assets the asset's plan isn't read.
        var round = new WorkOrder { Number = "PLAN-2", Title = "Round", SiteId = org.Site, PmTaskId = template, AssetId = asset };
        round.Assets.Add(new WorkOrderAsset { WorkOrderId = round.Id, AssetId = asset, Sequence = 1 });
        Assert.Equal([hot, cse, elec], await SafetyPlans.PlannedTypeIdsAsync(db, round, CancellationToken.None));
        Assert.Equal([hot, cse, elec], await MissingAsync(round));

        // The asset's plan alone: the inactive type is left out; nothing planned gives nothing.
        var onAsset = new WorkOrder { Number = "PLAN-3", Title = "Asset", SiteId = org.Site, AssetId = asset };
        Assert.Equal([hgt, exc, x1], await SafetyPlans.PlannedTypeIdsAsync(db, null, asset, CancellationToken.None));
        Assert.Equal([hgt, exc, x1], await MissingAsync(onAsset));
        Assert.Empty(await SafetyPlans.PlannedTypeIdsAsync(db, null, null, CancellationToken.None));
    }

    [SkippableFact]
    public async Task The_list_of_closed_work_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var fork = await QualificationAsync(org.Admin, "FORK", "Forklift licence");
        var wo = await WorkAsync(org.Admin, org);
        await Ok(await EditListAsync(org.Admin, wo, fork));
        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, WorkOrderStatus.Closed)));

        Assert.Contains(NotOpen, await Bad(await EditListAsync(org.Admin, wo)));
        Assert.Equal([fork], await ListAsync(wo));
    }

    [SkippableFact]
    public async Task The_detail_shows_needs_gaps_and_banner()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence", "رخصة كهربائية");
        var elec = await ElecNeedsAsync(org, elic);
        var ali = await PersonAsync(org.Admin, "ALI", "Ali Hassan");
        await RecordAsync(org.Admin, ali, elic, EndedOn.AddYears(-3).AddDays(1), EndedOn);
        var wo = await WorkAsync(org.Admin, org, assignees: [ali]);
        await RequireAsync(fx, wo, "ELEC");

        var detail = await DetailAsync(org.Admin, wo);
        var needed = detail.GetProperty("needed").EnumerateArray().Single();
        Assert.Equal((elic, "Electrical licence", "block", "permitType", elec, "Electrical work"),
            (needed.GetProperty("id").GetGuid(), needed.GetProperty("name").GetString(), needed.GetProperty("level").GetString(), needed.GetProperty("source").GetString(),
                needed.GetProperty("permitType").GetProperty("id").GetGuid(), needed.GetProperty("permitType").GetProperty("name").GetString()));
        var gap = detail.GetProperty("gaps").EnumerateArray().Single();
        Assert.Equal((ali, elic, "block", Ended3Dec),
            (gap.GetProperty("employeeId").GetGuid(), gap.GetProperty("qualificationId").GetGuid(), gap.GetProperty("level").GetString(), gap.GetProperty("text").GetString()));
        Assert.Equal(Banner, detail.GetProperty("banner").GetString());

        // In Arabic: names in Arabic where they have one, the sentence translated.
        Assert.Equal(BannerAr, (await DetailAsync(org.Admin, wo, "ar")).GetProperty("banner").GetString());

        // Finished work lists its needs but checks nobody.
        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, WorkOrderStatus.Closed)));
        var closed = await DetailAsync(org.Admin, wo);
        Assert.Single(closed.GetProperty("needed").EnumerateArray());
        Assert.Empty(closed.GetProperty("gaps").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, closed.GetProperty("banner").ValueKind);
    }

    /// <summary>
    /// Per-record cost (global constraint, lesson of 0.40.0): creation and PM generation run once per work order on one long-lived context. In an
    /// organization with no qualification they cost no DetectChanges pass more than before 0.41.0: 4 per work order, measured at 07918ec on the same
    /// three paths (a single-asset PM, a round with an asset's own template, a work order from a template). The check's own entry points make none.
    /// </summary>
    [SkippableFact]
    public async Task Creation_and_generation_add_no_change_tracker_scans()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        // The count before 0.41.0 (07918ec), on these same three paths. It must never be raised to make this test pass: a higher count means
        // something added a scan of everything the context tracks, once per work order.
        const int Baseline = 4;
        var org = await OrgAsync(fx, emailOn: false);
        var template = await TemplateAsync(org.Admin, "RUN1", ["Look", "Grease"]);
        var own = await TemplateAsync(org.Admin, "RUN2", ["Own look"]);
        var (a, b) = (await AssetAsync(org.Admin, org.Site, "Run A"), await AssetAsync(org.Admin, org.Site, "Run B"));
        var single = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, template, Today, asset: a)));
        var round = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, template, Today, assets: [a, b],
            extra: new() { ["assetTemplates"] = new[] { new { assetId = b, pmTaskId = own } } })));

        using var scope = fx.Factory!.Services.CreateScope();
        var ctx = new FixedTenantContext(org.Tenant, null, "PM scheduler");
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        await using var db = new CmmsDbContext(options, ctx);
        async Task<PmSchedule> ScheduleAsync(Guid id) => await db.PmSchedules.Include(s => s.ExtraTasks).Include(s => s.Asset).Include(s => s.Assets)
            .Include(s => s.Calendars).Include(s => s.ExtraMeters).AsSplitQuery().FirstAsync(s => s.Id == id);
        var task = await db.PmTasks.AsNoTracking().Include(t => t.Steps).FirstAsync(t => t.Id == template);
        var (s1, s2) = (await ScheduleAsync(single), await ScheduleAsync(round));
        for (var i = 0; i < 5; i++) await PmGenerator.CreateWorkOrderAsync(db, ctx, s1, task, Today.AddDays(-i - 1), null, CancellationToken.None); // the run's earlier work
        var detections = 0;
        db.ChangeTracker.DetectingAllChanges += (_, _) => detections++;

        await PmGenerator.CreateWorkOrderAsync(db, ctx, s1, task, Today, null, CancellationToken.None);
        Assert.Equal(Baseline, detections);
        detections = 0;
        await PmGenerator.CreateWorkOrderAsync(db, ctx, s2, task, Today, null, CancellationToken.None);
        Assert.Equal(Baseline, detections);
        detections = 0;
        var input = new WorkOrderEndpoints.WorkOrderInput("From a template", null, WorkType.Corrective, WorkPriority.Medium, org.Site, null, a, null, null, null, null, null, null,
            TemplateId: template);
        await WorkOrderEndpoints.CreateAsync(db, ctx, input, null, CancellationToken.None);
        Assert.Equal(Baseline, detections);

        // The check on a work order being made: none, with nothing set up and with a qualification nothing needs.
        detections = 0;
        var w = new WorkOrder { Number = "RUN-NEW", Title = "Being made", SiteId = org.Site, PmTaskId = template };
        db.WorkOrders.Add(w);
        Assert.Empty(await QualificationCheck.NeedsAsync(db, w, CancellationToken.None, unsavedTypeIds: []));
        Assert.False(await QualificationCheck.AnySetUpAsync(db, CancellationToken.None));
        Assert.Equal(0, detections);
        Assert.True(db.ChangeTracker.AutoDetectChangesEnabled);

        // Set up, with a qualification nothing needs. It is made through another request, so a context remembers "not set up" (Task 5); the next
        // context (the next request, or the next organization's PM run) asks and sees it. A creation with someone on it then goes through the whole
        // check and still costs no pass more than before; the check's own entry points make none.
        await QualificationAsync(org.Admin, "IDLE", "Idle licence");
        var ali = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "ALI", fullName = "Ali Hassan" })));
        await using var next = new CmmsDbContext(options, ctx);
        Assert.True(await QualificationCheck.AnySetUpAsync(next, CancellationToken.None));
        var nextDetections = 0;
        next.ChangeTracker.DetectingAllChanges += (_, _) => nextDetections++;
        var staffed = await WorkOrderEndpoints.CreateAsync(next, ctx, input with { AssigneeIds = [ali] }, null, CancellationToken.None);
        Assert.Equal(Baseline, nextDetections);
        Assert.Equal([ali], staffed.Assignees.Select(x => x.EmployeeId));
        nextDetections = 0;
        var made = new WorkOrder { Number = "RUN-NEXT", Title = "Being made", SiteId = org.Site, PmTaskId = template };
        next.WorkOrders.Add(made);
        Assert.Empty(await QualificationCheck.NeedsAsync(next, made, CancellationToken.None, unsavedTypeIds: []));
        Assert.Empty((await QualificationCheck.ForWorkOrderAsync(next, made, [ali], Today, CancellationToken.None, unsavedTypeIds: [])).Problems);
        Assert.Equal(0, nextDetections);
        Assert.True(next.ChangeTracker.AutoDetectChangesEnabled);
    }

    /// <summary>
    /// Fix round 1, Important 1: a work order being made is checked from what the caller passes (at creation, the safety copy's permit types), never
    /// from the change tracker. A requirement that is only tracked and not passed is not seen; passed, it is.
    /// </summary>
    [SkippableFact]
    public async Task The_check_reads_no_change_tracker()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence");
        var elec = await ElecNeedsAsync(org, elic);
        var template = await TemplateAsync(org.Admin, "TRK", ["Open the panel"]);
        await Ok(await PlanAsync(org.Admin, $"/api/pm-tasks/{template}/safety-items", elec));
        var ali = await PersonAsync(org.Admin, "ALI", "Ali Hassan");
        var ct = CancellationToken.None;

        using var scope = fx.Factory!.Services.CreateScope();
        var ctx = new FixedTenantContext(org.Tenant, null, "Test");
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), ctx);

        // The copy at creation says which permit types it required.
        SafetyCopyResult? copy = null;
        var input = new WorkOrderEndpoints.WorkOrderInput("Panel", null, WorkType.Corrective, WorkPriority.Medium, org.Site, null, null, null, null, null, null, null, null,
            TemplateId: template);
        await WorkOrderEndpoints.CreateAsync(db, ctx, input, null, ct, onSafetyCopy: r => copy = r);
        Assert.Equal([elec], copy!.TypeIds);

        // A work order being made whose requirement is only in the change tracker: not passed, so not seen.
        var w = new WorkOrder { Number = "TRK-1", Title = "Being made", SiteId = org.Site };
        db.WorkOrders.Add(w);
        db.WorkOrderPermitRequirements.Add(new WorkOrderPermitRequirement { WorkOrderId = w.Id, PermitTypeId = elec, Source = SafetySource.Added });
        Assert.Empty(await QualificationCheck.NeedsAsync(db, w, ct, unsavedTypeIds: []));
        Assert.Empty((await QualificationCheck.ForWorkOrderAsync(db, w, [ali], Today, ct, unsavedTypeIds: [])).Problems);

        // Passed, it is: the Block need and the person who lacks it.
        Assert.Equal([new QualificationNeed(elic, QualificationLevel.Block, elec)], await QualificationCheck.NeedsAsync(db, w, ct, unsavedTypeIds: [elec]));
        var gap = Assert.Single((await QualificationCheck.ForWorkOrderAsync(db, w, [ali], Today, ct, unsavedTypeIds: copy.TypeIds)).Problems);
        Assert.Equal((ali, elic, QualificationLevel.Block), (gap.EmployeeId, gap.QualificationId, gap.Level));
    }

    /// <summary>Fix round 1, Minor 1: a round's copy may hold more than 10; removing from it is never refused, adding to it is.</summary>
    [SkippableFact]
    public async Task A_longer_copied_list_can_still_be_trimmed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var ids = new List<Guid>();
        for (var n = 1; n <= 12; n++) ids.Add(await QualificationAsync(org.Admin, $"Q{n}", $"Licence {n}"));
        var (eleven, twelfth) = (ids.Take(11).ToArray(), ids[11]);
        var wo = await WorkAsync(org.Admin, org);
        await DbAsync(fx, async db =>
        {
            var w = await db.WorkOrders.IgnoreQueryFilters().SingleAsync(x => x.Id == wo);
            w.QualificationIds = [.. eleven]; // as a round's union of template lists can be
            return await db.SaveChangesAsync();
        });

        // The check route: the saved 11 are fine, one more is not.
        await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications/check", new { workOrderId = wo, qualificationIds = eleven, employeeIds = Array.Empty<Guid>() }));
        Assert.Contains(QualificationRules.TooManyListed, await Bad(await org.Admin.PostAsJsonAsync("/api/qualifications/check",
            new { workOrderId = wo, qualificationIds = eleven.Append(twelfth).ToArray(), employeeIds = Array.Empty<Guid>() })));

        // The edit: adding (or swapping one in) over 10 is refused and changes nothing; saving the same 11 is fine.
        Assert.Contains(QualificationRules.TooManyListed, await Bad(await EditListAsync(org.Admin, wo, [.. eleven, twelfth])));
        Assert.Contains(QualificationRules.TooManyListed, await Bad(await EditListAsync(org.Admin, wo, [.. eleven.Skip(1), twelfth])));
        Assert.Equal([.. eleven], await ListAsync(wo));
        await Ok(await EditListAsync(org.Admin, wo, eleven));

        // Removing works, even with an id of the copy deleted since (it isn't looked up again; the list keeps it).
        await DbAsync(fx, db => db.Qualifications.IgnoreQueryFilters().Where(q => q.Id == eleven[0]).ExecuteUpdateAsync(x => x.SetProperty(q => q.IsDeleted, true)));
        var ten = eleven.Where(id => id != eleven[5]).ToArray();
        Assert.Equal(ten, (await Ok(await EditListAsync(org.Admin, wo, ten))).GetProperty("qualificationIds").EnumerateArray().Select(x => x.GetGuid()));
        Assert.Equal([.. ten], await ListAsync(wo));
    }

    /// <summary>Fix round 1, Minor 2 and 5: the check route reads the plan only of an asset the person sees (on the site given), and at most 100 people.</summary>
    [SkippableFact]
    public async Task The_check_route_reads_only_what_the_person_sees()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence");
        var elec = await ElecNeedsAsync(org, elic);
        var away = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Away", isActive = true })));
        var hidden = await AssetAsync(org.Admin, away, "Away press");
        await Ok(await PlanAsync(org.Admin, $"/api/assets/{hidden}/safety-items", elec));
        var ali = await PersonAsync(org.Admin, "ALI", "Ali Hassan");
        var local = await UserAsync(fx, org.Admin, "Technician", siteIds: [org.Site]);

        // Someone who sees the asset: its plan blocks Ali.
        var seen = await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications/check", new { assetId = hidden, siteId = away, employeeIds = new[] { ali } }));
        Assert.Equal("block", seen.GetProperty("people").EnumerateArray().Single().GetProperty("level").GetString());

        // Someone limited to the first site: not found, with or without the site, so the plan isn't read.
        Assert.Equal(HttpStatusCode.NotFound, (await local.Client.PostAsJsonAsync("/api/qualifications/check", new { assetId = hidden, employeeIds = new[] { ali } })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await local.Client.PostAsJsonAsync("/api/qualifications/check", new { assetId = hidden, siteId = away, employeeIds = new[] { ali } })).StatusCode);
        // The asset must be on the site given.
        Assert.Equal(HttpStatusCode.NotFound,
            (await org.Admin.PostAsJsonAsync("/api/qualifications/check", new { assetId = hidden, siteId = org.Site, employeeIds = new[] { ali } })).StatusCode);

        // At most 100 people a check.
        Assert.Contains("Choose at most 100 people.", await Bad(await org.Admin.PostAsJsonAsync("/api/qualifications/check",
            new { employeeIds = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToArray() })));
        Assert.Equal(100, (await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications/check",
            new { employeeIds = Enumerable.Range(0, 100).Select(_ => Guid.NewGuid()).ToArray() }))).GetProperty("people").GetArrayLength());
    }
}
