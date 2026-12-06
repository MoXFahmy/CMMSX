using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Safety;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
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
/// 0.40.0 Task 6: safety plans on work templates and assets, their copy onto a work order at creation (every creation path) and by "Add from
/// the plan", and the work order's own rows: added by hand (holding running work, B2), removed with <c>permits.manage</c> (B4), and points of
/// another site skipped and counted (B6).
/// </summary>
public class SafetyPlanTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Skipped2 = "2 isolation points of the plan are on another site and were left out.";
    private const string Skipped2Ar = "2 من نقاط العزل في الخطة في موقع آخر ولم تُضَف.";
    private const string Held = "Put on hold: a permit or lock was added while the work was in progress.";
    private const string LivePermit = "This permit type has a live permit on this work order. Close or cancel the permit first.";

    private static DateTimeOffset Ago(int minutes)
    {
        var t = DateTimeOffset.UtcNow.AddMinutes(-minutes);
        return new DateTimeOffset(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
    }

    private Task<Guid> HazardAsync(Loop.Org org, string code) =>
        DbAsync(fx, db => db.Hazards.IgnoreQueryFilters().Where(h => h.TenantId == org.Tenant && h.Code == code && !h.IsDeleted).Select(h => h.Id).SingleAsync());

    private Task<Guid> TypeAsync(Loop.Org org, string code) =>
        DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == org.Tenant && t.Code == code && !t.IsDeleted).Select(t => t.Id).SingleAsync());

    private static object Hazard(Guid id, bool ai = false) => new { hazardId = id, fromAi = ai };
    private static object Type(Guid id, bool ai = false) => new { permitTypeId = id, fromAi = ai };
    private static object Point(Guid id) => new { isolationPointId = id };

    private static Task<HttpResponseMessage> AddAsync(HttpClient c, string path, params object[] items) => c.PostAsJsonAsync(path, new { items });
    private static string AssetPlan(Guid asset) => $"/api/assets/{asset}/safety-items";
    private static string TemplatePlan(Guid template) => $"/api/pm-tasks/{template}/safety-items";
    private static string WorkOrderPlan(Guid wo) => $"/api/work-orders/{wo}/safety-items";

    private static async Task<JsonElement> NewWorkAsync(HttpClient c, Guid site, Guid? asset = null, Guid? template = null, string title = "Fix the press") =>
        await Ok(await c.PostAsJsonAsync("/api/work-orders", new { title, siteId = site, assetId = asset, templateId = template, priority = "Medium", type = "Corrective" }));

    /// <summary>A work order started with nothing on its safety plan.</summary>
    private static async Task<Guid> RunningAsync(Loop.Org org, Guid? asset = null)
    {
        var wo = Id(await NewWorkAsync(org.Admin, org.Site, asset, title: "Running job"));
        await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/status", new { status = "InProgress" }));
        return wo;
    }

    private static async Task<(string? Status, string? HoldReason)> StateAsync(HttpClient c, Guid wo)
    {
        var d = await Ok(await c.GetAsync($"/api/work-orders/{wo}"));
        return (d.GetProperty("status").GetString(), d.GetProperty("holdReason").ValueKind == JsonValueKind.String ? d.GetProperty("holdReason").GetString() : null);
    }

    private static async Task<bool> NotedAsync(HttpClient c, Guid wo, string note) =>
        (await Ok(await c.GetAsync($"/api/work-orders/{wo}/activity"))).EnumerateArray().Any(a => a.TryGetProperty("body", out var b) && b.GetString() == note);

    private static async Task<JsonElement> SafetyAsync(HttpClient c, Guid wo) => await Ok(await c.GetAsync($"/api/work-orders/{wo}/safety"));

    /// <summary>The message of a refusal: the first validation error, else the problem's title.</summary>
    private static async Task<string?> RefusalAsync(HttpResponseMessage r)
    {
        var body = JsonDocument.Parse(await Bad(r)).RootElement;
        return body.TryGetProperty("errors", out var errors)
            ? errors.EnumerateObject().SelectMany(p => p.Value.EnumerateArray()).Select(m => m.GetString()).First()
            : body.GetProperty("title").GetString();
    }

    private sealed record Step(int Sequence, Guid? HazardId, string Description, string? DescriptionAr, StepType Type, bool BeforeStart);

    private sealed record Copy(List<Step> Steps, List<(string Code, SafetySource Source)> Requirements, List<(string Code, SafetySource Source)> Rows)
    {
        public List<Step> Hazards => Steps.Where(s => s.HazardId is not null).ToList();
    }

    /// <summary>What the work order's safety plan holds, read from the database: its steps, its permit types (by code) and its isolation rows.</summary>
    private Task<Copy> CopyAsync(Guid wo) => DbAsync(fx, async db =>
    {
        var steps = await db.WorkOrderTasks.IgnoreQueryFilters().Where(t => t.WorkOrderId == wo).OrderBy(t => t.Sequence)
            .Select(t => new Step(t.Sequence, t.HazardId, t.Description, t.DescriptionAr, t.Type, t.BeforeStart)).ToListAsync();
        var requirements = await (from r in db.WorkOrderPermitRequirements.IgnoreQueryFilters()
                                  join t in db.PermitTypes.IgnoreQueryFilters() on r.PermitTypeId equals t.Id
                                  where r.WorkOrderId == wo
                                  orderby t.Code
                                  select new { t.Code, r.Source }).ToListAsync();
        var rows = await db.WorkOrderIsolations.IgnoreQueryFilters().Where(i => i.WorkOrderId == wo).OrderBy(i => i.Sequence).Select(i => new { i.Code, i.Source }).ToListAsync();
        return new Copy(steps, requirements.Select(r => (r.Code, r.Source)).ToList(), rows.Select(r => (r.Code, r.Source)).ToList());
    });

    /// <summary>A hazard step's texts as the copy writes them: "{name}: {precautions joined with '; '}", in English and in Arabic.</summary>
    private Task<(string En, string Ar)> StepTextAsync(Guid hazard) => DbAsync(fx, async db =>
    {
        var h = await db.Hazards.IgnoreQueryFilters().SingleAsync(x => x.Id == hazard);
        static string Lines(string? s) => string.Join("; ", (s ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        return ($"{h.Name}: {Lines(h.Precautions)}", $"{h.NameAr}: {Lines(h.PrecautionsAr)}");
    });

    private Task<string?> CreationNoteAsync(Guid wo) =>
        DbAsync(fx, db => db.WorkOrderStatusChanges.IgnoreQueryFilters().Where(c => c.WorkOrderId == wo).OrderBy(c => c.ChangedAt).Select(c => c.Note).FirstAsync());

    private Task<Guid> WorkOrderTitledAsync(Loop.Org org, string title) =>
        DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.TenantId == org.Tenant && w.Title == title).Select(w => w.Id).SingleAsync());

    private async Task<HttpClient> RoleUserAsync(HttpClient admin, string[] permissions)
    {
        var role = Id(await Ok(await admin.PostAsJsonAsync("/api/roles", new { name = $"Role {Guid.NewGuid():N}"[..20], description = (string?)null, permissions })));
        var email = Addr("planner");
        await Ok(await admin.PostAsJsonAsync("/api/users", new { fullName = "Planner", email, isActive = true, roleIds = new[] { role }, password = Password }));
        var c = fx.Client();
        await Ok(await c.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false }));
        return c;
    }

    private static async Task<Guid> SiteAsync(HttpClient c, string code) => Id(await Ok(await c.PostAsJsonAsync("/api/sites", new { code, name = $"Site {code}", isActive = true })));

    [SkippableFact]
    public async Task Creation_copies_the_plan()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (elecHazard, hotHazard) = (await HazardAsync(org, "ELEC"), await HazardAsync(org, "HOT"));
        var (elecType, hotType) = (await TypeAsync(org, "ELEC"), await TypeAsync(org, "HOT"));
        var template = await TemplateAsync(org.Admin, "SAFE1", ["Open the panel"]);
        Assert.Equal(2, (await Ok(await AddAsync(org.Admin, TemplatePlan(template), Type(elecType), Hazard(hotHazard)))).GetProperty("added").GetInt32());
        var asset = await AssetAsync(org.Admin, org.Site, "Press 1");
        var (p1, p2) = (await PointAsync(fx, org.Site, "MCC-1"), await PointAsync(fx, org.Site, "MCC-2"));
        Assert.Equal(4, (await Ok(await AddAsync(org.Admin, AssetPlan(asset), Hazard(elecHazard), Point(p1), Point(p2), Type(hotType)))).GetProperty("added").GetInt32());
        var templatePlan = await Ok(await org.Admin.GetAsync($"/api/pm-tasks/{template}/safety"));
        Assert.Equal(["permitType", "hazard"], templatePlan.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("kind").GetString()));
        var elec = await StepTextAsync(elecHazard);
        var hot = await StepTextAsync(hotHazard);
        Assert.StartsWith("Electricity: ", elec.En);

        // From the template on the asset, by hand and by PM: the whole plan, the template's items first.
        var manualAnswer = await NewWorkAsync(org.Admin, org.Site, asset, template);
        Assert.Equal(0, manualAnswer.GetProperty("skippedIsolationPoints").GetInt32());
        var pm = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, template, Today, asset: asset)));
        var generated = (await GenerateAsync(org.Admin, Today, pm)).EnumerateArray().Single().GetProperty("workOrderId").GetGuid();
        foreach (var wo in new[] { Id(manualAnswer), generated })
        {
            var copy = await CopyAsync(wo);
            Assert.Equal([(hotHazard, hot.En, hot.Ar), (elecHazard, elec.En, elec.Ar)], copy.Hazards.Select(s => (s.HazardId!.Value, s.Description, s.DescriptionAr!)).ToArray());
            Assert.All(copy.Hazards, s => Assert.Equal((StepType.Check, true), (s.Type, s.BeforeStart)));
            Assert.True(copy.Hazards.Min(s => s.Sequence) > copy.Steps.Where(s => s.HazardId is null).Max(s => s.Sequence), "hazard steps come after the steps already there");
            Assert.Equal([("ELEC", SafetySource.Template), ("HOT", SafetySource.Asset)], copy.Requirements.ToArray());
            Assert.Equal([("MCC-1", SafetySource.Asset), ("MCC-2", SafetySource.Asset)], copy.Rows.ToArray());
        }

        // The work order's Safety tab.
        var view = await SafetyAsync(org.Admin, Id(manualAnswer));
        Assert.Equal([hotHazard, elecHazard], view.GetProperty("hazards").EnumerateArray().Select(h => h.GetProperty("hazardId").GetGuid()));
        Assert.Equal(["ELEC", "HOT"], view.GetProperty("requirements").EnumerateArray().Select(r => r.GetProperty("code").GetString()).Order());
        Assert.Equal(["MCC-1", "MCC-2"], view.GetProperty("isolations").EnumerateArray().Select(r => r.GetProperty("code").GetString()));
        Assert.False(view.GetProperty("planHasMore").GetBoolean());
        Assert.Equal(2, view.GetProperty("gate").GetProperty("reasons").GetArrayLength());

        // A request's approval and the phone: no template, so the asset's part only.
        var request = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-requests", new { title = "Noise", siteId = org.Site, assetId = asset, priority = "Low", type = "Corrective" })));
        var approved = (await Ok(await org.Admin.PostAsJsonAsync($"/api/work-requests/{request}/approve", new { }))).GetProperty("workOrderId").GetGuid();
        var phoned = await Phone.ActAsync(org.Admin, "workorder.create", new { title = "Leak on the press", assetId = asset, priority = "High" });
        Assert.Equal(("done", (string?)null), (Phone.Status(phoned), Phone.Message(phoned)));
        foreach (var wo in new[] { approved, await WorkOrderTitledAsync(org, "Leak on the press") })
        {
            var copy = await CopyAsync(wo);
            Assert.Equal([(elecHazard, elec.En, elec.Ar)], copy.Hazards.Select(s => (s.HazardId!.Value, s.Description, s.DescriptionAr!)).ToArray());
            Assert.Equal([("HOT", SafetySource.Asset)], copy.Requirements.ToArray());
            Assert.Equal([("MCC-1", SafetySource.Asset), ("MCC-2", SafetySource.Asset)], copy.Rows.ToArray());
        }
    }

    [SkippableFact]
    public async Task A_round_copies_the_template_plan_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (elecHazard, hotHazard) = (await HazardAsync(org, "ELEC"), await HazardAsync(org, "HOT"));
        var (elecType, hotType) = (await TypeAsync(org, "ELEC"), await TypeAsync(org, "HOT"));
        var template = await TemplateAsync(org.Admin, "RND1", ["Look"]);
        await Ok(await AddAsync(org.Admin, TemplatePlan(template), Hazard(hotHazard), Type(elecType)));
        var (a, b) = (await AssetAsync(org.Admin, org.Site, "Feeder A"), await AssetAsync(org.Admin, org.Site, "Feeder B"));
        foreach (var (asset, code) in new[] { (a, "FA-1"), (b, "FB-1") })
            await Ok(await AddAsync(org.Admin, AssetPlan(asset), Hazard(elecHazard), Point(await PointAsync(fx, org.Site, code)), Type(hotType)));

        var pm = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, template, Today, assets: [a, b])));
        var wo = (await GenerateAsync(org.Admin, Today, pm)).EnumerateArray().Single().GetProperty("workOrderId").GetGuid();

        var copy = await CopyAsync(wo);
        Assert.Equal([hotHazard], copy.Hazards.Select(s => s.HazardId!.Value));
        Assert.True(copy.Hazards.Single().Sequence > copy.Steps.Where(s => s.HazardId is null).Max(s => s.Sequence));
        Assert.Equal([("ELEC", SafetySource.Template)], copy.Requirements.ToArray());
        Assert.Empty(copy.Rows);
        // The round's assets' plans aren't "the plan" of the round either.
        Assert.False((await SafetyAsync(org.Admin, wo)).GetProperty("planHasMore").GetBoolean());
    }

    [SkippableFact]
    public async Task Copies_skip_off_site_points_and_say_how_many()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var other = await SiteAsync(org.Admin, "S2");
        var elecHazard = await HazardAsync(org, "ELEC");
        var asset = await AssetAsync(org.Admin, org.Site, "Mixer");
        await Ok(await AddAsync(org.Admin, AssetPlan(asset), Hazard(elecHazard), Point(await PointAsync(fx, org.Site, "MX-1")), Point(await PointAsync(fx, org.Site, "MX-2"))));
        await Ok(await org.Admin.PostAsJsonAsync($"/api/assets/{asset}/transfer", new { siteId = other, reason = "moved" }));

        // The plan stays as it was; its points are marked "On another site".
        var plan = (await Ok(await org.Admin.GetAsync($"/api/assets/{asset}/safety"))).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([("hazard", false), ("isolationPoint", true), ("isolationPoint", true)],
            plan.Select(i => (i.GetProperty("kind").GetString(), i.GetProperty("onAnotherSite").GetBoolean())).ToArray());

        // By hand: the answer says how many; the note doesn't.
        var manual = await NewWorkAsync(org.Admin, other, asset, title: "Mix");
        Assert.Equal(2, manual.GetProperty("skippedIsolationPoints").GetInt32());
        var manualCopy = await CopyAsync(Id(manual));
        Assert.Equal([elecHazard], manualCopy.Hazards.Select(s => s.HazardId!.Value));
        Assert.Empty(manualCopy.Rows);
        Assert.Null(await CreationNoteAsync(Id(manual)));
        // "Add from the plan" says it again.
        var again = await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{Id(manual)}/safety/from-plan", new { }));
        Assert.Equal((0, 2, false), (again.GetProperty("added").GetInt32(), again.GetProperty("skippedIsolationPoints").GetInt32(), again.GetProperty("held").GetBoolean()));

        // Made in the background: the creation note ends with the sentence, stored in English and shown in Arabic.
        var pm = Id(await SaveScheduleAsync(org.Admin, Schedule(other, await TemplateAsync(org.Admin, "MIX1"), Today, asset: asset)));
        var code = await DbAsync(fx, db => db.PmSchedules.IgnoreQueryFilters().Where(s => s.Id == pm).Select(s => s.Code).SingleAsync());
        var generated = (await GenerateAsync(org.Admin, Today, pm)).EnumerateArray().Single().GetProperty("workOrderId").GetGuid();
        var pmNote = await CreationNoteAsync(generated);
        Assert.Equal($"Generated from PM {code} {Skipped2}", pmNote);
        Assert.Equal($"أُنشئ من الصيانة الوقائية {code} {Skipped2Ar}", StoredText.Show(pmNote, "ar"));
        var request = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-requests", new { title = "Jammed", siteId = other, assetId = asset, priority = "Low", type = "Corrective" })));
        var approved = (await Ok(await org.Admin.PostAsJsonAsync($"/api/work-requests/{request}/approve", new { }))).GetProperty("workOrderId").GetGuid();
        var requestNote = await CreationNoteAsync(approved);
        Assert.Equal($"Created from work request {Skipped2}", requestNote);
        Assert.Equal($"أُنشئ من طلب عمل {Skipped2Ar}", StoredText.Show(requestNote, "ar"));
        Assert.Equal(Skipped2Ar, StoredText.Show(Skipped2, "ar"));

        // The phone: the answer is the sentence; its note stays as it was.
        var phoned = await Phone.ActAsync(org.Admin, "workorder.create", new { title = "Mixer jam", assetId = asset, priority = "High" });
        Assert.Equal(("done", Skipped2), (Phone.Status(phoned), Phone.Message(phoned)));
        Assert.Equal("Created on the phone", await CreationNoteAsync(await WorkOrderTitledAsync(org, "Mixer jam")));
    }

    [SkippableFact]
    public async Task Copies_skip_inactive_items()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (elecHazard, hotHazard) = (await HazardAsync(org, "ELEC"), await HazardAsync(org, "HOT"));
        var (elecType, hotType) = (await TypeAsync(org, "ELEC"), await TypeAsync(org, "HOT"));
        var (a1, a2) = (await PointAsync(fx, org.Site, "IN-1"), await PointAsync(fx, org.Site, "IN-2"));
        var asset = await AssetAsync(org.Admin, org.Site, "Oven");
        Assert.Equal(6, (await Ok(await AddAsync(org.Admin, AssetPlan(asset), Hazard(elecHazard), Hazard(hotHazard), Type(elecType), Type(hotType), Point(a1), Point(a2))))
            .GetProperty("added").GetInt32());
        // Made inactive after they went on the plan: the plan keeps them, the copies leave them out.
        await DbAsync(fx, async db =>
        {
            (await db.Hazards.IgnoreQueryFilters().SingleAsync(h => h.Id == hotHazard)).IsActive = false;
            (await db.PermitTypes.IgnoreQueryFilters().SingleAsync(t => t.Id == hotType)).IsActive = false;
            (await db.IsolationPoints.IgnoreQueryFilters().SingleAsync(p => p.Id == a2)).IsActive = false;
            return await db.SaveChangesAsync();
        });
        Assert.Equal(3, (await Ok(await org.Admin.GetAsync($"/api/assets/{asset}/safety"))).GetProperty("items").EnumerateArray().Count(i => !i.GetProperty("isActive").GetBoolean()));

        var wo = Id(await NewWorkAsync(org.Admin, org.Site, asset));
        var copy = await CopyAsync(wo);
        Assert.Equal([elecHazard], copy.Hazards.Select(s => s.HazardId!.Value));
        Assert.Equal([("ELEC", SafetySource.Asset)], copy.Requirements.ToArray());
        Assert.Equal([("IN-1", SafetySource.Asset)], copy.Rows.ToArray());
        Assert.False((await SafetyAsync(org.Admin, wo)).GetProperty("planHasMore").GetBoolean());
        Assert.Equal(0, (await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/safety/from-plan", new { }))).GetProperty("added").GetInt32());
    }

    [SkippableFact]
    public async Task Inactive_items_are_refused_when_newly_chosen()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (hotHazard, hotType, point) = (await HazardAsync(org, "HOT"), await TypeAsync(org, "HOT"), await PointAsync(fx, org.Site, "OFF-1"));
        var (kept, other) = (await AssetAsync(org.Admin, org.Site, "Boiler"), await AssetAsync(org.Admin, org.Site, "Dryer"));
        await Ok(await AddAsync(org.Admin, AssetPlan(kept), Hazard(hotHazard), Type(hotType), Point(point)));
        await DbAsync(fx, async db =>
        {
            (await db.Hazards.IgnoreQueryFilters().SingleAsync(h => h.Id == hotHazard)).IsActive = false;
            (await db.PermitTypes.IgnoreQueryFilters().SingleAsync(t => t.Id == hotType)).IsActive = false;
            (await db.IsolationPoints.IgnoreQueryFilters().SingleAsync(p => p.Id == point)).IsActive = false;
            return await db.SaveChangesAsync();
        });

        // Already on a plan: they stay, and sending them again changes nothing.
        Assert.Equal(0, (await Ok(await AddAsync(org.Admin, AssetPlan(kept), Hazard(hotHazard), Type(hotType), Point(point)))).GetProperty("added").GetInt32());
        Assert.Equal(3, (await Ok(await org.Admin.GetAsync($"/api/assets/{kept}/safety"))).GetProperty("items").GetArrayLength());

        // Newly chosen on an asset's, a template's or a work order's plan: refused as unknown, as an inactive code is, and nothing is added.
        Assert.Equal("Unknown hazard.", await RefusalAsync(await AddAsync(org.Admin, AssetPlan(other), Hazard(hotHazard))));
        Assert.Equal("Unknown permit type.", await RefusalAsync(await AddAsync(org.Admin, AssetPlan(other), Type(hotType))));
        Assert.Equal("Unknown isolation point.", await RefusalAsync(await AddAsync(org.Admin, AssetPlan(other), Point(point))));
        Assert.Equal(0, (await Ok(await org.Admin.GetAsync($"/api/assets/{other}/safety"))).GetProperty("items").GetArrayLength());
        Assert.Equal("Unknown permit type.", await RefusalAsync(await AddAsync(org.Admin, TemplatePlan(await TemplateAsync(org.Admin, "DRY1")), Type(hotType))));
        var wo = await RunningAsync(org);
        Assert.Equal("Unknown permit type.", await RefusalAsync(await AddAsync(org.Admin, WorkOrderPlan(wo), Hazard(await HazardAsync(org, "ELEC")), Type(hotType))));
        Assert.Equal("Unknown hazard.", await RefusalAsync(await AddAsync(org.Admin, WorkOrderPlan(wo), Hazard(hotHazard))));
        Assert.Equal("Unknown isolation point.", await RefusalAsync(await AddAsync(org.Admin, WorkOrderPlan(wo), Point(point))));
        var copy = await CopyAsync(wo);
        Assert.Equal((0, 0, 0), (copy.Hazards.Count, copy.Requirements.Count, copy.Rows.Count));
        Assert.Equal(("InProgress", (string?)null), await StateAsync(org.Admin, wo));
    }

    [SkippableFact]
    public async Task Plan_changes_leave_existing_work_orders_alone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var elecHazard = await HazardAsync(org, "ELEC");
        var asset = await AssetAsync(org.Admin, org.Site, "Lathe");
        await Ok(await AddAsync(org.Admin, AssetPlan(asset), Hazard(elecHazard)));
        var wo = Id(await NewWorkAsync(org.Admin, org.Site, asset));
        Assert.False((await SafetyAsync(org.Admin, wo)).GetProperty("planHasMore").GetBoolean());

        await Ok(await AddAsync(org.Admin, AssetPlan(asset), Type(await TypeAsync(org, "HOT"))));
        var copy = await CopyAsync(wo);
        Assert.Single(copy.Hazards);
        Assert.Empty(copy.Requirements);
        Assert.True((await SafetyAsync(org.Admin, wo)).GetProperty("planHasMore").GetBoolean());

        // "Add from the plan" adds only what's missing, once.
        var added = await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/safety/from-plan", new { }));
        Assert.Equal((1, 0, false), (added.GetProperty("added").GetInt32(), added.GetProperty("skippedIsolationPoints").GetInt32(), added.GetProperty("held").GetBoolean()));
        copy = await CopyAsync(wo);
        Assert.Single(copy.Hazards);
        Assert.Equal([("HOT", SafetySource.Asset)], copy.Requirements.ToArray());
        Assert.False((await SafetyAsync(org.Admin, wo)).GetProperty("planHasMore").GetBoolean());
        Assert.Equal(0, (await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/safety/from-plan", new { }))).GetProperty("added").GetInt32());
    }

    [SkippableFact]
    public async Task Adding_a_permit_type_or_lock_to_running_work_holds_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var hotType = await TypeAsync(org, "HOT");

        // By hand: a permit type (ticked from an AI suggestion), then a lock on another job.
        var typed = await RunningAsync(org);
        var answer = await Ok(await AddAsync(org.Admin, WorkOrderPlan(typed), Type(hotType, ai: true)));
        Assert.Equal((1, true), (answer.GetProperty("added").GetInt32(), answer.GetProperty("held").GetBoolean()));
        Assert.Equal(("OnHold", "WaitingForPermit"), await StateAsync(org.Admin, typed));
        Assert.True(await NotedAsync(org.Admin, typed, Held));
        Assert.Equal([("HOT", SafetySource.Ai)], (await CopyAsync(typed)).Requirements.ToArray());
        var locked = await RunningAsync(org);
        answer = await Ok(await AddAsync(org.Admin, WorkOrderPlan(locked), Point(await PointAsync(fx, org.Site, "RUN-1"))));
        Assert.Equal((1, true), (answer.GetProperty("added").GetInt32(), answer.GetProperty("held").GetBoolean()));
        Assert.Equal(("OnHold", "WaitingForPermit"), await StateAsync(org.Admin, locked));
        Assert.Equal([("RUN-1", SafetySource.Added)], (await CopyAsync(locked)).Rows.ToArray());

        // Through "Add from the plan": the asset's plan gained a point after the work started.
        var asset = await AssetAsync(org.Admin, org.Site, "Crusher");
        var fromPlan = await RunningAsync(org, asset);
        await Ok(await AddAsync(org.Admin, AssetPlan(asset), Point(await PointAsync(fx, org.Site, "RUN-2"))));
        answer = await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{fromPlan}/safety/from-plan", new { }));
        Assert.Equal((1, true), (answer.GetProperty("added").GetInt32(), answer.GetProperty("held").GetBoolean()));
        Assert.Equal(("OnHold", "WaitingForPermit"), await StateAsync(org.Admin, fromPlan));
        Assert.True(await NotedAsync(org.Admin, fromPlan, Held));

        // A hazard is a safety step for the next start: the work runs on.
        var hazarded = await RunningAsync(org);
        answer = await Ok(await AddAsync(org.Admin, WorkOrderPlan(hazarded), Hazard(await HazardAsync(org, "ELEC"))));
        Assert.Equal((1, false), (answer.GetProperty("added").GetInt32(), answer.GetProperty("held").GetBoolean()));
        Assert.Equal(("InProgress", (string?)null), await StateAsync(org.Admin, hazarded));
        Assert.Equal((StepType.Check, true), (await CopyAsync(hazarded)).Hazards.Select(s => (s.Type, s.BeforeStart)).Single());
    }

    [SkippableFact]
    public async Task Removing_rows_needs_permits_manage()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var planner = await RoleUserAsync(org.Admin, ["workorders.view", "workorders.edit"]);
        var wo = await RunningAsync(org);
        var spare = await IsolationAsync(fx, wo, "SPARE-1");
        var used = await IsolationAsync(fx, wo, "MCC-9", applied: Ago(50), verified: Ago(45), removed: Ago(10), signedOff: Ago(5));
        await RequireAsync(fx, wo, "HOT");
        var requirement = await DbAsync(fx, db => db.WorkOrderPermitRequirements.IgnoreQueryFilters().Where(r => r.WorkOrderId == wo).Select(r => r.Id).SingleAsync());

        // workorders.edit adds to a work order's plan but doesn't remove from it.
        Assert.Equal(HttpStatusCode.Forbidden, (await planner.DeleteAsync($"/api/work-orders/{wo}/isolations/{spare}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await planner.DeleteAsync($"/api/work-orders/{wo}/permit-requirements/{requirement}")).StatusCode);
        // A lock that went on stays on the record.
        Assert.Equal("This lock was used on this work order, so it stays on its record.", await RefusalAsync(await org.Admin.DeleteAsync($"/api/work-orders/{wo}/isolations/{used}")));

        // A permit type stays required while it has a live permit on the work order (the permit is listed under its requirement).
        var permit = await PermitAsync(fx, wo, "HOT", PermitStatus.Requested);
        var conflict = await org.Admin.DeleteAsync($"/api/work-orders/{wo}/permit-requirements/{requirement}");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(LivePermit, JsonDocument.Parse(await conflict.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
        Assert.Equal([("HOT", SafetySource.Added)], (await CopyAsync(wo)).Requirements.ToArray());
        await DbAsync(fx, async db =>
        {
            (await db.Permits.IgnoreQueryFilters().SingleAsync(p => p.Id == permit)).Status = PermitStatus.Cancelled;
            return await db.SaveChangesAsync();
        });

        // The planned point that wasn't needed blocks completion until it is removed (B4).
        await Ok(await org.Admin.DeleteAsync($"/api/work-orders/{wo}/permit-requirements/{requirement}"));
        var refused = await Bad(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/status", new { status = "Completed", completionNotes = "Done" }));
        Assert.Contains("SPARE-1: never applied", refused);
        await Ok(await org.Admin.DeleteAsync($"/api/work-orders/{wo}/isolations/{spare}"));
        await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/status", new { status = "Completed", completionNotes = "Done" }));
        Assert.Equal([("MCC-9", SafetySource.Added)], (await CopyAsync(wo)).Rows.ToArray());
    }

    [SkippableFact]
    public async Task Plan_limits_and_sites()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var asset = await AssetAsync(org.Admin, org.Site, "Kiln");

        // The five standard permit types fit on a plan; a sixth doesn't, and repeats are ignored.
        var types = await DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == org.Tenant && !t.IsDeleted).Select(t => t.Id).ToListAsync());
        Assert.Equal(5, types.Count);
        Assert.Equal(5, (await Ok(await AddAsync(org.Admin, AssetPlan(asset), types.Select(t => Type(t)).ToArray()))).GetProperty("added").GetInt32());
        var sixth = await DbAsync(fx, async db =>
        {
            var t = new PermitType { TenantId = org.Tenant, Code = "PAINT", Name = "Spray painting", MaxValidityHours = 8, Sequence = 6 };
            db.PermitTypes.Add(t);
            await db.SaveChangesAsync();
            return t.Id;
        });
        Assert.Equal("A plan can have at most 5 permit types.", await RefusalAsync(await AddAsync(org.Admin, AssetPlan(asset), Type(sixth))));
        Assert.Equal(0, (await Ok(await AddAsync(org.Admin, AssetPlan(asset), Type(types[0]), Type(types[1])))).GetProperty("added").GetInt32());

        // A point must be on the asset's site, and on the work order's; a template's plan holds no points.
        var far = await PointAsync(fx, await SiteAsync(org.Admin, "S2"), "FAR-1");
        Assert.Equal("The isolation point must be on the asset's site.", await RefusalAsync(await AddAsync(org.Admin, AssetPlan(asset), Point(far))));
        var wo = Id(await NewWorkAsync(org.Admin, org.Site));
        Assert.Equal("The isolation point must be on the work order's site.", await RefusalAsync(await AddAsync(org.Admin, WorkOrderPlan(wo), Point(far))));
        var template = await TemplateAsync(org.Admin, "KILN1");
        Assert.Equal("A work template's safety plan holds hazards and permit types only.",
            await RefusalAsync(await AddAsync(org.Admin, TemplatePlan(template), Point(await PointAsync(fx, org.Site, "NEAR-1")))));
        Assert.Empty((await CopyAsync(wo)).Rows);
    }

    /// <summary>
    /// A context of the organization as the PM generator holds one (no person, every site): one context for the whole run, tracking every work
    /// order and step it has made so far.
    /// </summary>
    private static CmmsDbContext RunContext(IServiceScope scope, Guid tenant) =>
        new(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant, null, "PM scheduler"));

    /// <summary>A new work order in <paramref name="db"/> (not saved) with its typed steps numbered from 1, as <c>CreateAsync</c> has it before the copy.</summary>
    private static WorkOrder Made(CmmsDbContext db, Loop.Org org, Guid? asset, Guid? template, params string[] steps)
    {
        var w = new WorkOrder { Number = $"RUN-{Guid.NewGuid():N}"[..16], Title = "Made in a run", SiteId = org.Site, AssetId = asset, PmTaskId = template };
        db.WorkOrders.Add(w);
        var sequence = 0;
        foreach (var step in steps) db.WorkOrderTasks.Add(new WorkOrderTask { WorkOrderId = w.Id, Sequence = ++sequence, Description = step });
        return w;
    }

    [SkippableFact]
    public async Task A_copy_with_no_plan_leaves_the_change_tracker_alone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var template = await TemplateAsync(org.Admin, "BARE1", ["Look"]);
        var asset = await AssetAsync(org.Admin, org.Site, "Bare pump");
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = RunContext(scope, org.Tenant);
        for (var i = 0; i < 50; i++) Made(db, org, asset, template, "Look", "Grease", "Check the belt"); // the run's earlier work
        var detections = 0;
        db.ChangeTracker.DetectingAllChanges += (_, _) => detections++;

        // With a template and an asset that have no plan, and with neither: nothing to copy, and the tracker (which grows with the run) isn't scanned.
        foreach (var (onAsset, fromTemplate) in new (Guid?, Guid?)[] { (asset, template), (null, null) })
        {
            var w = Made(db, org, onAsset, fromTemplate, "Look");
            var copy = await SafetyPlans.CopyAsync(db, w, onlyMissing: false, CancellationToken.None);
            Assert.Equal((0, 0), (copy.Added, copy.SkippedOffSite));
            Assert.False(await SafetyPlans.HasMoreAsync(db, w, CancellationToken.None));
        }
        Assert.Equal(0, detections);
        Assert.True(db.ChangeTracker.AutoDetectChangesEnabled);
    }

    [SkippableFact]
    public async Task A_copy_with_a_plan_numbers_after_the_steps_and_counts_the_rows_just_added()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (elecHazard, hotHazard) = (await HazardAsync(org, "ELEC"), await HazardAsync(org, "HOT"));
        var (elecType, hotType) = (await TypeAsync(org, "ELEC"), await TypeAsync(org, "HOT"));
        var template = await TemplateAsync(org.Admin, "PLAN1", ["Open the panel"]);
        await Ok(await AddAsync(org.Admin, TemplatePlan(template), Type(elecType), Hazard(hotHazard)));
        var asset = await AssetAsync(org.Admin, org.Site, "Press 2");
        var (p1, p2) = (await PointAsync(fx, org.Site, "MCC-1"), await PointAsync(fx, org.Site, "MCC-2"));
        await Ok(await AddAsync(org.Admin, AssetPlan(asset), Hazard(elecHazard), Point(p1), Point(p2), Type(hotType)));
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = RunContext(scope, org.Tenant);
        // The run's earlier work, each with its own copy: its rows are another work order's and don't number this one's.
        for (var i = 0; i < 20; i++) await SafetyPlans.CopyAsync(db, Made(db, org, asset, template, "Look", "Grease", "Check the belt"), onlyMissing: false, CancellationToken.None);
        var detections = 0;
        db.ChangeTracker.DetectingAllChanges += (_, _) => detections++;

        var w = Made(db, org, asset, template, "Open the panel", "Close the panel");
        var copy = await SafetyPlans.CopyAsync(db, w, onlyMissing: false, CancellationToken.None);
        Assert.Equal((2, 2, 2, 0), (copy.Hazards, copy.Requirements, copy.Isolations, copy.SkippedOffSite));
        // Copied again in the same context: the rows just added count as there (read without a scan), so nothing more is added.
        Assert.Equal(0, (await SafetyPlans.CopyAsync(db, w, onlyMissing: false, CancellationToken.None)).Added);
        Assert.Equal(0, detections);
        Assert.True(db.ChangeTracker.AutoDetectChangesEnabled);

        // Numbered as before: the hazard steps after the typed ones, the template's items first; the rows from 1.
        Assert.Equal([(1, Guid.Empty), (2, Guid.Empty), (3, hotHazard), (4, elecHazard)],
            db.ChangeTracker.Entries<WorkOrderTask>().Where(e => e.Entity.WorkOrderId == w.Id).Select(e => (e.Entity.Sequence, HazardId: e.Entity.HazardId ?? Guid.Empty))
                .OrderBy(x => x.Sequence).ToArray());
        Assert.Equal([(elecType, SafetySource.Template), (hotType, SafetySource.Asset)],
            db.ChangeTracker.Entries<WorkOrderPermitRequirement>().Where(e => e.Entity.WorkOrderId == w.Id).Select(e => (e.Entity.PermitTypeId, e.Entity.Source))
                .OrderBy(x => x.Source).ToArray());
        Assert.Equal([(1, "MCC-1", SafetySource.Asset), (2, "MCC-2", SafetySource.Asset)],
            db.ChangeTracker.Entries<WorkOrderIsolation>().Where(e => e.Entity.WorkOrderId == w.Id).Select(e => (e.Entity.Sequence, e.Entity.Code, e.Entity.Source))
                .OrderBy(x => x.Sequence).ToArray());
    }
}
