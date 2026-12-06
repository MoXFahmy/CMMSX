using System.Globalization;
using System.Runtime.CompilerServices;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Tools;

/// <summary>A template's tool line as the template form sends it (0.41.0): a tool part, 1–10 units, planned hours per unit (0–1,000).</summary>
public sealed record TaskToolInput(Guid PartId, int Quantity, decimal? PlannedHours);

/// <summary>A work order's tool line (0.41.0); no store = the default store for the work's site on a new line, the line's own on a change.</summary>
public sealed record WorkOrderToolInput(Guid PartId, Guid? StoreId, int Quantity, decimal? PlannedHours, string? Notes);

/// <summary>
/// A planned tool line as the work order page shows it: the part's name in the reader's language, the part's hourly rate, the planned cost
/// (hours × quantity × rate) and the shortage warning on the job day, if any (never a refusal).
/// </summary>
public sealed record PlannedToolView(Guid Id, Guid PartId, string PartNumber, string PartName, Guid? StoreId, string? StoreCode, int Quantity, decimal? PlannedHours,
    decimal Rate, decimal PlannedCost, string? Shortage, string? Notes = null);

/// <summary>A tool line of a template, as copied to work.</summary>
public sealed record TemplateTool(Guid PartId, int Quantity, decimal? PlannedHours);

/// <summary>A job's planned tool on the phone.</summary>
public sealed record PhoneTool(Guid PartId, string PartName, int Quantity, decimal? PlannedHours, Guid? StoreId);

/// <summary>
/// Planned tools (0.41.0): their lines on templates and work orders, what they cost, the copies made at creation and the shortage warning.
/// The endpoints stay thin; everything about a line is here.
/// </summary>
public static class ToolPlan
{
    public const int MaxLines = 30;
    public const int MaxQuantity = 10;
    public const decimal MaxHours = 1000m;
    public const int MaxNotes = 300;

    private static readonly WorkOrderStatus[] Active = [WorkOrderStatus.Open, WorkOrderStatus.InProgress, WorkOrderStatus.OnHold];

    // ---------------- Checks ----------------

    /// <summary>The checks of a template's tool list that need no database (shared with the import through PmTaskRules).</summary>
    public static Validator CheckTemplateTools(Validator v, IReadOnlyCollection<TaskToolInput>? tools)
    {
        if (tools is null) return v;
        return v.When(tools.Count > MaxLines, "tools", ToolRules.TooManyTools)
            .When(tools.Any(t => t.Quantity is < 1 or > MaxQuantity), "tools", ToolRules.QuantityRange)
            .When(tools.Any(t => t.PlannedHours is < 0 or > MaxHours), "tools", ToolRules.PlannedHoursRange)
            .When(tools.GroupBy(t => t.PartId).Any(g => g.Count() > 1), "tools", "List each part once.");
    }

    /// <summary>The database checks of a template's tool list: every part exists and is a tool. One query.</summary>
    public static async Task CheckTemplatePartsAsync(CmmsDbContext db, Validator v, IReadOnlyCollection<TaskToolInput>? tools, CancellationToken ct)
    {
        var ids = (tools ?? []).Select(t => t.PartId).Distinct().ToList();
        if (ids.Count == 0 || ids.Count > MaxLines) return;
        var found = await db.Parts.AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.IsTool }).ToListAsync(ct);
        if (found.Count != ids.Count) v.Add("tools", "Unknown part.");
        else if (found.Any(p => !p.IsTool)) v.Add("tools", ToolRules.NotATool);
    }

    /// <summary>The checks of a work order's tool line that need no database.</summary>
    public static Validator CheckLine(WorkOrderToolInput i) => new Validator()
        .When(i.PartId == Guid.Empty, "partId", "Choose a part.")
        .When(i.Quantity is < 1 or > MaxQuantity, "quantity", ToolRules.QuantityRange)
        .When(i.PlannedHours is < 0 or > MaxHours, "plannedHours", ToolRules.PlannedHoursRange)
        .MaxLength("notes", i.Notes?.Trim(), "Notes", MaxNotes);

    // ---------------- Template lines ----------------

    /// <summary>Puts a new template's tool lines on it, in the order given.</summary>
    public static void SetTemplateTools(PmTask x, IReadOnlyList<TaskToolInput>? tools)
    {
        var seq = 0;
        foreach (var t in tools ?? [])
            x.Tools.Add(new PmTaskTool { PmTaskId = x.Id, PartId = t.PartId, Quantity = t.Quantity, PlannedHours = Hours(t.PlannedHours), Sequence = ++seq });
    }

    /// <summary>
    /// Brings a saved template's tool lines (loaded with it) in line with the list: changed in place, removed or added, in the list's order.
    /// (Removing every line and adding the same parts again collides with the one-line-per-part rule.)
    /// </summary>
    public static void UpdateTemplateTools(CmmsDbContext db, PmTask x, IReadOnlyList<TaskToolInput> tools)
    {
        var order = tools.Select((t, n) => (t, n)).ToDictionary(p => p.t.PartId, p => (Input: p.t, Sequence: p.n + 1));
        foreach (var line in x.Tools.ToList())
        {
            if (order.Remove(line.PartId, out var wanted))
            {
                line.Quantity = wanted.Input.Quantity;
                line.PlannedHours = Hours(wanted.Input.PlannedHours);
                line.Sequence = wanted.Sequence;
            }
            else { x.Tools.Remove(line); db.PmTaskTools.Remove(line); }
        }
        foreach (var (partId, wanted) in order)
        {
            // A new line already has its id, so EF would take it for an existing row and update nothing (a 409): it is new.
            var line = new PmTaskTool { PmTaskId = x.Id, PartId = partId, Quantity = wanted.Input.Quantity, PlannedHours = Hours(wanted.Input.PlannedHours), Sequence = wanted.Sequence };
            x.Tools.Add(line);
            db.Entry(line).State = EntityState.Added;
        }
    }

    /// <summary>A template's tool lines with the part, its rate and the planned cost, for the template page.</summary>
    public static async Task<List<PlannedToolView>> TemplateViewAsync(CmmsDbContext db, Guid templateId, CancellationToken ct)
    {
        var rows = await (from l in db.PmTaskTools.AsNoTracking()
                          where l.PmTaskId == templateId
                          join p in db.Parts.AsNoTracking() on l.PartId equals p.Id
                          orderby l.Sequence
                          select new { l.Id, l.PartId, p.PartNumber, p.Name, p.NameAr, p.ToolRate, l.Quantity, l.PlannedHours }).ToListAsync(ct);
        return rows.Select(r => new PlannedToolView(r.Id, r.PartId, r.PartNumber, Bilingual.Pick(r.Name, r.NameAr), null, null, r.Quantity, r.PlannedHours,
            r.ToolRate ?? 0, Cost(r.PlannedHours, r.Quantity, r.ToolRate), null)).ToList();
    }

    /// <summary>
    /// The tool lines of these templates, each template read once for the life of the context. "Any template tool lines at all" is asked first,
    /// once a context (<see cref="TemplateMemo"/>): an organization without any pays one query for a whole PM run and nothing per work order.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<TemplateTool>>> TemplateLinesAsync(CmmsDbContext db, IReadOnlyCollection<Guid> templateIds,
        CancellationToken ct)
    {
        var memo = Memo.GetValue(db, TemplateMemo.Watching);
        var tenant = db.CurrentTenantId;
        if (memo.Tenant != tenant) { memo.Tenant = tenant; memo.Any = null; memo.Lines.Clear(); }
        if (templateIds.Count == 0) return NoLines;
        memo.Any ??= await db.PmTaskTools.AnyAsync(ct);
        if (memo.Any == false) return NoLines;
        var missing = templateIds.Where(id => !memo.Lines.ContainsKey(id)).Distinct().ToList();
        if (missing.Count > 0)
        {
            var read = (await db.PmTaskTools.AsNoTracking().Where(l => missing.Contains(l.PmTaskId)).OrderBy(l => l.Sequence)
                .Select(l => new { l.PmTaskId, l.PartId, l.Quantity, l.PlannedHours }).ToListAsync(ct)).ToLookup(l => l.PmTaskId);
            foreach (var id in missing) memo.Lines[id] = read[id].Select(l => new TemplateTool(l.PartId, l.Quantity, l.PlannedHours)).ToList();
        }
        return templateIds.Distinct().ToDictionary(id => id, id => memo.Lines[id]);
    }

    private static readonly IReadOnlyDictionary<Guid, IReadOnlyList<TemplateTool>> NoLines = new Dictionary<Guid, IReadOnlyList<TemplateTool>>();

    private static readonly ConditionalWeakTable<CmmsDbContext, TemplateMemo> Memo = new();

    /// <summary>
    /// What <see cref="TemplateLinesAsync"/> remembers for one context: whether the organization has any template tool line, and each template's lines.
    /// Forgotten whenever the context tracks a <see cref="PmTaskTool"/> or one changes state (a line this context adds, changes or saves is seen on the
    /// next work order). The change tracker is never read. The context is scoped, so this lives no longer than one request or one PM run.
    /// </summary>
    private sealed class TemplateMemo
    {
        public Guid? Tenant;
        public bool? Any;
        public readonly Dictionary<Guid, IReadOnlyList<TemplateTool>> Lines = [];

        public static TemplateMemo Watching(CmmsDbContext db)
        {
            var memo = new TemplateMemo();
            db.ChangeTracker.Tracked += (_, e) => { if (e.Entry.Entity is PmTaskTool) memo.Forget(); };
            db.ChangeTracker.StateChanged += (_, e) => { if (e.Entry.Entity is PmTaskTool) memo.Forget(); };
            return memo;
        }

        private void Forget() { Any = null; Lines.Clear(); }
    }

    /// <summary>
    /// The lines of several templates as one work order plans them: one line per part in the order first met, the units added up (at most 10) and
    /// the hours the units' average (2 places), so the planned cost is the sum of the templates'. At most 30 lines.
    /// </summary>
    public static IReadOnlyList<TemplateTool> Summed(IEnumerable<TemplateTool> lines) =>
        lines.GroupBy(l => l.PartId).Select(g =>
        {
            var units = g.Sum(l => l.Quantity);
            var hours = g.All(l => l.PlannedHours is null) ? (decimal?)null : Math.Min(MaxHours, Math.Round(g.Sum(l => l.Quantity * (l.PlannedHours ?? 0)) / units, 2));
            return new TemplateTool(g.Key, Math.Min(MaxQuantity, units), hours);
        }).Take(MaxLines).ToList();

    /// <summary>
    /// Work order tool lines for <paramref name="lines"/> (not yet added): each in the default store for the site (<see cref="Planning.DefaultStoreAsync"/>,
    /// asked once a part when <paramref name="stores"/> is shared), the whole quantity, the hours divided by <paramref name="share"/> (a group's split).
    /// </summary>
    public static async Task<List<WorkOrderTool>> ToWorkAsync(CmmsDbContext db, IEnumerable<TemplateTool> lines, Guid siteId, CancellationToken ct, int share = 1,
        Dictionary<Guid, Guid?>? stores = null)
    {
        var made = new List<WorkOrderTool>();
        stores ??= [];
        foreach (var l in lines.Take(MaxLines))
        {
            if (!stores.TryGetValue(l.PartId, out var store)) stores[l.PartId] = store = await Planning.DefaultStoreAsync(db, l.PartId, siteId, ct);
            made.Add(new WorkOrderTool
            {
                PartId = l.PartId, StoreId = store, Quantity = l.Quantity, Sequence = made.Count + 1,
                PlannedHours = l.PlannedHours is { } h ? Math.Round(h / Math.Max(1, share), 2) : null,
            });
        }
        return made;
    }

    /// <summary>The tool lines a work order made from these templates plans (summed, stores picked); none, after one question a context, when no template has any.</summary>
    public static async Task<List<WorkOrderTool>> FromTemplatesAsync(CmmsDbContext db, IReadOnlyList<Guid> templateIds, Guid siteId, CancellationToken ct)
    {
        var lines = await TemplateLinesAsync(db, templateIds, ct);
        var all = templateIds.Distinct().SelectMany(id => lines.TryGetValue(id, out var l) ? l : []).ToList();
        return all.Count == 0 ? [] : await ToWorkAsync(db, Summed(all), siteId, ct);
    }

    /// <summary>Copies another work order's tool lines (Duplicate): stores picked again for the new site, quantities, hours and notes kept.</summary>
    public static async Task CopyAsync(CmmsDbContext db, Guid fromWorkOrderId, WorkOrder to, CancellationToken ct)
    {
        var lines = await db.WorkOrderTools.AsNoTracking().Where(l => l.WorkOrderId == fromWorkOrderId).OrderBy(l => l.Sequence).ToListAsync(ct);
        var stores = new Dictionary<Guid, Guid?>();
        foreach (var l in lines)
        {
            if (!stores.TryGetValue(l.PartId, out var store)) stores[l.PartId] = store = await Planning.DefaultStoreAsync(db, l.PartId, to.SiteId, ct);
            db.WorkOrderTools.Add(new WorkOrderTool
            {
                WorkOrderId = to.Id, PartId = l.PartId, StoreId = store, Quantity = l.Quantity, PlannedHours = l.PlannedHours, Notes = l.Notes, Sequence = l.Sequence,
            });
        }
    }

    // ---------------- Work order lines ----------------

    /// <summary>
    /// A work order's tool lines with their part, store, rate, planned cost and, while the work is active, the shortage warning on its job day
    /// (in the reader's language). One query, and the shortage's when a line has a store.
    /// </summary>
    public static async Task<List<PlannedToolView>> LinesAsync(CmmsDbContext db, WorkOrder w, CancellationToken ct)
    {
        var rows = await (from l in db.WorkOrderTools.AsNoTracking()
                          where l.WorkOrderId == w.Id
                          join p in db.Parts.AsNoTracking() on l.PartId equals p.Id
                          orderby l.Sequence
                          select new
                          {
                              l.Id, l.PartId, p.PartNumber, p.Name, p.NameAr, p.ToolRate, l.StoreId, l.Quantity, l.PlannedHours, l.Notes,
                              StoreCode = db.Stores.Where(s => s.Id == l.StoreId).Select(s => s.Code).FirstOrDefault(),
                          }).ToListAsync(ct);
        if (rows.Count == 0) return [];
        var shortages = new Dictionary<(Guid PartId, Guid StoreId), string>();
        if (WorkOrderWorkflow.IsActive(w.Status) && rows.Any(r => r.StoreId is not null))
        {
            var day = QualificationRules.JobDay(w.PlannedStart, w.DueDate, await TodayAsync(db, ct));
            foreach (var s in await ShortListAsync(db, [(w.Id, day)], ct)) shortages.TryAdd((s.PartId, s.StoreId), s.Text);
        }
        return rows.Select(r => new PlannedToolView(r.Id, r.PartId, r.PartNumber, Bilingual.Pick(r.Name, r.NameAr), r.StoreId, r.StoreCode, r.Quantity, r.PlannedHours,
            r.ToolRate ?? 0, Cost(r.PlannedHours, r.Quantity, r.ToolRate), r.StoreId is { } st ? shortages.GetValueOrDefault((r.PartId, st)) : null, r.Notes)).ToList();
    }

    /// <summary>The planned tools of these jobs for the phone, by job, in their order (one query).</summary>
    public static async Task<ILookup<Guid, PhoneTool>> JobLinesAsync(CmmsDbContext db, IReadOnlyCollection<Guid> workOrderIds, CancellationToken ct)
    {
        if (workOrderIds.Count == 0) return Array.Empty<(Guid, PhoneTool)>().ToLookup(x => x.Item1, x => x.Item2);
        var rows = await (from l in db.WorkOrderTools.AsNoTracking()
                          where workOrderIds.Contains(l.WorkOrderId)
                          join p in db.Parts.AsNoTracking() on l.PartId equals p.Id
                          orderby l.Sequence
                          select new { l.WorkOrderId, l.PartId, p.Name, p.NameAr, l.Quantity, l.PlannedHours, l.StoreId }).ToListAsync(ct);
        return rows.ToLookup(r => r.WorkOrderId, r => new PhoneTool(r.PartId, Bilingual.Pick(r.Name, r.NameAr), r.Quantity, r.PlannedHours, r.StoreId));
    }

    /// <summary>
    /// The shortage warnings of these jobs, each judged on the day given (its job day): "Short of {0} on {1}: {2} planned, {3} in {4}." in the reader's
    /// language, by job. Demand on a day is every active work order's lines of that tool at that store whose job day it is; supply is the store's units of
    /// the part that are in store (out or not). Never a refusal. A fixed number of queries whatever the number of jobs.
    /// <para>Spec §5: a store's demand and supply don't depend on who reads them, so the two counting queries lift the site filter (the organization
    /// filter stays): the other work orders' lines at every site, and the store's units whatever their site. The jobs asked about, their lines and the
    /// names in the text stay under the reader's filter, and the text names only the reader's own line's part, day, counts and store.</para>
    /// </summary>
    public static async Task<ILookup<Guid, string>> ShortagesAsync(CmmsDbContext db, IReadOnlyCollection<(Guid WorkOrderId, DateOnly Day)> jobs, CancellationToken ct) =>
        (await ShortListAsync(db, jobs, ct)).DistinctBy(s => (s.WorkOrderId, s.Text)).ToLookup(s => s.WorkOrderId, s => s.Text);

    private sealed record Short(Guid WorkOrderId, Guid PartId, Guid StoreId, string Text);

    private static async Task<List<Short>> ShortListAsync(CmmsDbContext db, IReadOnlyCollection<(Guid WorkOrderId, DateOnly Day)> jobs, CancellationToken ct)
    {
        if (jobs.Count == 0) return [];
        var days = jobs.GroupBy(j => j.WorkOrderId).ToDictionary(g => g.Key, g => g.First().Day);
        var ids = days.Keys.ToList();
        var mine = await db.WorkOrderTools.AsNoTracking().Where(l => ids.Contains(l.WorkOrderId) && l.StoreId != null)
            .Select(l => new { l.WorkOrderId, l.PartId, StoreId = l.StoreId!.Value, l.Quantity }).ToListAsync(ct);
        if (mine.Count == 0) return [];
        var partIds = mine.Select(l => l.PartId).Distinct().ToList();
        var storeIds = mine.Select(l => l.StoreId).Distinct().ToList();
        var (today, asked) = (await TodayAsync(db, ct), days.Values.Distinct().Select(d => (DateOnly?)d).ToList());
        var withToday = asked.Contains(today);
        // The other active work planning these tools at these stores at whatever site (spec §5; one lift for the whole query, so the joined work orders are
        // read at every site too), on the days asked: a job day is its planned start or due day when later than today, else today (QualificationRules.JobDay).
        var others = await (from l in db.WorkOrderTools.AllSites().AsNoTracking()
                            where partIds.Contains(l.PartId) && l.StoreId != null && storeIds.Contains(l.StoreId.Value) && !ids.Contains(l.WorkOrderId)
                            join w in db.WorkOrders.AsNoTracking().Where(w => Active.Contains(w.Status)) on l.WorkOrderId equals w.Id
                            where (withToday && ((w.PlannedStart ?? w.DueDate) == null || (w.PlannedStart ?? w.DueDate) <= today))
                                  || ((w.PlannedStart ?? w.DueDate) > today && asked.Contains(w.PlannedStart ?? w.DueDate))
                            select new { l.WorkOrderId, l.PartId, StoreId = l.StoreId!.Value, l.Quantity, w.PlannedStart, w.DueDate }).ToListAsync(ct);
        // The store's units in store, whatever their site (spec §5): counted only.
        var supply = (await db.Assets.AllSites().AsNoTracking()
                .Where(a => a.PartId != null && partIds.Contains(a.PartId.Value) && a.StoreId != null && storeIds.Contains(a.StoreId.Value)
                            && a.Status != AssetStatus.Disposed && a.Status != AssetStatus.UnderRepair && a.ParentAssetId == null)
                .GroupBy(a => new { PartId = a.PartId!.Value, StoreId = a.StoreId!.Value }).Select(g => new { g.Key.PartId, g.Key.StoreId, Units = g.Count() }).ToListAsync(ct))
            .ToDictionary(x => (x.PartId, x.StoreId), x => x.Units);
        var demand = mine.Select(l => new ToolDemand(l.WorkOrderId, l.PartId, l.StoreId, days[l.WorkOrderId], l.Quantity))
            .Concat(others.Select(l => new ToolDemand(l.WorkOrderId, l.PartId, l.StoreId, QualificationRules.JobDay(l.PlannedStart, l.DueDate, today), l.Quantity)));
        var shortages = ToolRules.Shortages(demand, supply).ToDictionary(s => (s.PartId, s.StoreId, s.Day));
        if (shortages.Count == 0) return [];

        var shortParts = shortages.Keys.Select(k => k.PartId).Distinct().ToList();
        var shortStores = shortages.Keys.Select(k => k.StoreId).Distinct().ToList();
        var partNames = (await db.Parts.AsNoTracking().Where(p => shortParts.Contains(p.Id)).Select(p => new { p.Id, p.Name, p.NameAr }).ToListAsync(ct))
            .ToDictionary(p => p.Id, p => Bilingual.Pick(p.Name, p.NameAr));
        var storeNames = await db.Stores.AsNoTracking().Where(s => shortStores.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var found = new List<Short>();
        foreach (var l in mine)
        {
            if (!shortages.TryGetValue((l.PartId, l.StoreId, days[l.WorkOrderId]), out var s)) continue;
            var text = string.Format(CultureInfo.InvariantCulture, ToolRules.Short, partNames.GetValueOrDefault(s.PartId, ""), Translator.Date(s.Day), s.Planned, s.Supply,
                storeNames.GetValueOrDefault(s.StoreId, ""));
            found.Add(new Short(l.WorkOrderId, l.PartId, l.StoreId, Translator.T(text)));
        }
        return found;
    }

    // ---------------- Helpers ----------------

    /// <summary>Planned cost: hours × quantity × the part's rate, to two places (no hours or no rate: 0).</summary>
    public static decimal Cost(decimal? hours, int quantity, decimal? rate) => ToolRules.Charge((hours ?? 0) * quantity, rate ?? 0);

    private static decimal? Hours(decimal? hours) => hours is { } h ? Math.Round(h, 2) : null;

    private static async Task<DateOnly> TodayAsync(CmmsDbContext db, CancellationToken ct) =>
        OrganizationTime.Today(DateTimeOffset.UtcNow, await OrganizationTime.ZoneOfAsync(db, ct));

    // ---------------- Set up ----------------

    /// <summary>
    /// "The organization has a tool part": the gate of the work order's Tools tab and the web's Tools button. One query, asked once for the life of a
    /// context and remembered as <see cref="FourC.Cmms.Api.Features.Qualifications.QualificationCheck.AnySetUpAsync"/> is, so a request that shows many
    /// work orders pays one query in all; a part this context adds or changes is seen (the answer is asked again).
    /// </summary>
    public static async Task<bool> AnyToolPartsAsync(CmmsDbContext db, CancellationToken ct)
    {
        var memo = SetUpOf(db);
        return memo.Parts ??= await db.Parts.AnyAsync(p => p.IsTool, ct);
    }

    /// <summary>
    /// "Some work has a tool line or a checkout" (planned, out or returned), in the reader's sites: asked only when no part is a tool any more, so a job
    /// planned before its part stopped being a tool keeps its tab. Remembered for the context like <see cref="AnyToolPartsAsync"/>.
    /// </summary>
    public static async Task<bool> AnyToolLinesAsync(CmmsDbContext db, CancellationToken ct)
    {
        var memo = SetUpOf(db);
        return memo.Lines ??= await db.WorkOrderTools.AnyAsync(ct) || await db.ToolCheckouts.AnyAsync(c => c.WorkOrderId != null, ct);
    }

    private static SetUpMemo SetUpOf(CmmsDbContext db)
    {
        var memo = SetUp.GetValue(db, SetUpMemo.Watching);
        if (memo.Tenant != db.CurrentTenantId) (memo.Tenant, memo.Parts, memo.Lines) = (db.CurrentTenantId, null, null);
        return memo;
    }

    private static readonly ConditionalWeakTable<CmmsDbContext, SetUpMemo> SetUp = new();

    /// <summary>
    /// The remembered answers for one context, each forgotten whenever the context tracks an entity of its kind or one changes state (a part; a tool line
    /// or a checkout). The change tracker is never read. The context is scoped, so an answer lives no longer than one request.
    /// </summary>
    private sealed class SetUpMemo
    {
        public Guid? Tenant;
        public bool? Parts;
        public bool? Lines;

        public static SetUpMemo Watching(CmmsDbContext db)
        {
            var memo = new SetUpMemo();
            void Seen(object entity)
            {
                if (entity is Part) memo.Parts = null;
                else if (entity is WorkOrderTool or ToolCheckout) memo.Lines = null;
            }
            db.ChangeTracker.Tracked += (_, e) => Seen(e.Entry.Entity);
            db.ChangeTracker.StateChanged += (_, e) => Seen(e.Entry.Entity);
            return memo;
        }
    }
}
