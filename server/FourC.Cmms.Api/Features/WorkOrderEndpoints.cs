using System.Linq.Expressions;
using System.Security.Claims;
using FourC.Cmms.Api.Features.Maps;
using FourC.Cmms.Api.Features.Qualifications;
using FourC.Cmms.Api.Features.Safety;
using FourC.Cmms.Api.Features.Tools;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Maps;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FourC.Cmms.Api.Features;

public static class WorkOrderEndpoints
{
    /// <summary>Ticking "asset down" on a completed work order (0.29.1).</summary>
    public const string StopOnCompleted = "This work order is completed, so ticking \"The asset is down\" starts no stop. Report a stop in the asset's Downtime tab instead.";
    /// <summary>Area give (0.42.0): a job given to a crew none of whose members works at its site (the job still gets the team).</summary>
    public const string NoCrewMemberHere = "No team member works at this site.";

    public sealed record WorkOrderInput(string Title, string? Description, WorkType Type, WorkPriority Priority, Guid SiteId, Guid? LocationId, Guid? AssetId,
        Guid? TradeId, List<Guid>? AssigneeIds, DateOnly? PlannedStart, DateOnly? DueDate, decimal? EstimatedHours, List<string>? Tasks, string? RowVersion = null,
        string? RequestedBy = null, Guid? CopyPlanFromId = null, DateTimeOffset? DueAt = null, bool? AssetIsDown = null, Guid? TeamId = null,
        bool? ManagesTeam = null, List<AccessWindow>? AccessWindows = null, bool? OnlyWhenStopped = null, Guid? TemplateId = null,
        Guid? SymptomId = null, bool? ManagesSymptom = null, Guid? ContractId = null, bool? ManagesContract = null, Guid? CostCentreId = null, bool? ManagesCostCentre = null,
        // 0.28.0: the Arabic title and the safety notes (copied from a template when left out); left out on an update = kept, blank = cleared.
        string? TitleAr = null, string? SafetyNotes = null, string? SafetyNotesAr = null,
        // 0.42.0 maps: the tapped spot and, on a linear asset, the chainage (km). Only a page that manages them (ManagesSpot) sets them; left out
        // (older pages and apps, PM work, the import), they stay as they are, and a create stores none.
        double? Latitude = null, double? Longitude = null, decimal? ChainageFromKm = null, decimal? ChainageToKm = null, bool? ManagesSpot = null);
    /// <summary>A job's stored spot, chainage and asset (0.42.0), so that only what changes is checked.</summary>
    public sealed record WorkSpot(double? Latitude, double? Longitude, decimal? FromKm, decimal? ToKm, Guid? AssetId);
    public sealed record StatusInput(WorkOrderStatus Status, HoldReason? HoldReason, string? Note, string? CompletionNotes, string? CauseNotes,
        Guid? FailureCodeId, bool? AssetWasDown, decimal? DowntimeHours, string? PreventionNotes = null, DateTimeOffset? ActualStart = null, DateTimeOffset? ActualEnd = null,
        DateTimeOffset? At = null, Guid? CancelReasonId = null, Guid? RemedyId = null, Guid? SymptomId = null,
        bool? ClearSymptom = null);
    public sealed record AllOkInput(Guid? AssetId = null);
    /// <summary>
    /// A bulk change: exactly one of <paramref name="Status"/>, <paramref name="Priority"/>, <paramref name="AddAssigneeIds"/> or (0.42.0, area give)
    /// <paramref name="AddTeamId"/>, the crew each job is given, its members added under 0.41.0's rules.
    /// </summary>
    public sealed record BulkInput(Guid[]? Ids, StatusInput? Status, WorkPriority? Priority, Guid[]? AddAssigneeIds, Guid? AddTeamId = null);

    /// <summary>
    /// Area give (0.42.0): one bulk request giving its jobs to the crew <paramref name="teamId"/>. Whether the team may go on a job (by its site, and
    /// whether it is the job's team already) and the team's members at a site are read once per request, not per job (the members serve both the
    /// adding and the "nobody works here" warning). <see cref="PrepareAsync"/>, called with every row first, makes the qualification check of all
    /// the jobs at once (<see cref="QualificationCheck.ForManyAsync"/>, a fixed number of queries); a row given without it is checked on its own.
    /// </summary>
    internal sealed class CrewGive(CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, Guid teamId)
    {
        private readonly Dictionary<(Guid Site, bool Current), bool> fits = [];
        private readonly Dictionary<Guid, IReadOnlyList<Guid>> membersAt = [];
        private IReadOnlyDictionary<Guid, CheckResult>? checks;

        private async Task<bool> FitsAsync(WorkOrder w, CancellationToken ct)
        {
            var key = (w.SiteId, w.TeamId == teamId);
            if (!fits.TryGetValue(key, out var fit))
            {
                var check = new Validator();
                await TeamEndpoints.CheckForWorkAsync(db, check, teamId, w.SiteId, w.TeamId, ct);
                fits[key] = fit = check.IsValid;
            }
            return fit;
        }

        private async Task<IReadOnlyList<Guid>> MembersAsync(Guid siteId, CancellationToken ct)
        {
            if (!membersAt.TryGetValue(siteId, out var members))
                membersAt[siteId] = members = await Qualifications.Crews.MembersAtSiteAsync(db, teamId, siteId, ct);
            return members;
        }

        /// <summary>
        /// Reads, for the open rows the team may go on, the members once per site, and checks the qualifications of the people each would gain in
        /// one batch. Nothing changes on the rows.
        /// </summary>
        public async Task PrepareAsync(IReadOnlyList<WorkOrder> rows, CancellationToken ct)
        {
            var jobs = new List<CheckJob>();
            foreach (var w in rows.Where(w => w.Status is not (WorkOrderStatus.Closed or WorkOrderStatus.Cancelled)))
            {
                if (!await FitsAsync(w, ct)) continue;
                var candidates = Qualifications.Crews.CandidatesOf(w, await MembersAsync(w.SiteId, ct));
                if (candidates.Count > 0) jobs.Add(new CheckJob(w, candidates));
            }
            checks = await QualificationCheck.ForManyAsync(db, jobs, DateTimeOffset.UtcNow, ct);
        }

        /// <summary>
        /// Gives one open job (loaded with its assignees) the crew: its members who work at the job's site and aren't on it join under 0.41.0's
        /// team-members rules, and only they are told; people already on it stay. Answers why the job was skipped (left as it was: a team of another
        /// site, or every member blocked), or null when it was updated, with its warnings added to <paramref name="warnings"/>. Nothing is saved.
        /// </summary>
        public async Task<string?> RowAsync(WorkOrder w, List<BulkSkip> warnings, CancellationToken ct)
        {
            if (!await FitsAsync(w, ct)) return Translator.T("Choose an active team of this site.");
            var teamBefore = w.TeamId;
            var members = await MembersAsync(w.SiteId, ct);
            var (crew, added) = checks is null
                ? await Qualifications.Crews.AddMembersAsync(db, w, teamId, null, members, ct)
                : Qualifications.Crews.AddChecked(w, teamId, Qualifications.Crews.CandidatesOf(w, members), checks.GetValueOrDefault(w.Id) ?? CheckResult.None);
            if (crew.Added == 0 && crew.LeftOff.Count > 0)
            {
                w.TeamId = teamBefore;
                return crew.Message!;
            }
            if (added.Count > 0) await mail.AssigneesAddedAsync(db, ctx, w, added, ct);
            // Nobody eligible also means everyone at the site is on the job already: only a team with nobody here is worth a word.
            if (crew.Eligible == 0 && members.Count == 0) warnings.Add(new BulkSkip(w.Id, w.Number, Translator.T(NoCrewMemberHere)));
            if (crew.Message is { } leftOff) warnings.Add(new BulkSkip(w.Id, w.Number, leftOff));
            warnings.AddRange(crew.Warnings.Select(text => new BulkSkip(w.Id, w.Number, text)));
            return null;
        }
    }

    /// <summary>A cost-centre correction (0.20.0) on one or many work orders, in any status.</summary>
    public sealed record CostCentreChangeInput(Guid[]? Ids, Guid? CostCentreId);
    public sealed record TaskInput(string? Description, bool? IsDone, string? Reading = null, string? Remarks = null, StepAnswer? Answer = null, decimal? Value = null,
        string? Text = null, Guid? MeterId = null, bool Confirm = false, string? DescriptionAr = null);
    public sealed record LaborInput(Guid EmployeeId, DateOnly WorkDate, decimal Hours, decimal OvertimeHours, string? Notes);
    public sealed record CostInput(string Description, decimal Quantity, decimal UnitCost, string? Vendor, string? Reference = null);
    public sealed record CommentInput(string Body);

    public sealed class WorkOrderFilter
    {
        public string? Search { get; set; }
        /// <summary>0.21.0: work on an asset of the group, or a round covering one.</summary>
        public Guid? AssetGroupId { get; set; }
        public string? Status { get; set; }
        public string? Priority { get; set; }
        public string? Type { get; set; }
        public Guid? SiteId { get; set; }
        public Guid? LocationId { get; set; }
        public Guid? AssetId { get; set; }
        public Guid? TradeId { get; set; }
        public Guid? TeamId { get; set; }
        public Guid? AssigneeId { get; set; }
        public Guid? CancelReasonId { get; set; }
        /// <summary>The work orders of one group (0.12.0).</summary>
        public Guid? GroupId { get; set; }
        /// <summary>Only work that can be done while the asset is stopped (planners book shutdowns).</summary>
        public bool? OnlyWhenStopped { get; set; }
        /// <summary>Completed on or after this day (the dashboard's "completed in 30 days").</summary>
        public DateOnly? CompletedFrom { get; set; }
        /// <summary>Completed on or before this day (0.14.0, reports' drill-down).</summary>
        public DateOnly? CompletedTo { get; set; }
        /// <summary>Codes (0.14.0): an id, or "none" for work with no such code.</summary>
        public string? SymptomId { get; set; }
        public string? CauseId { get; set; }
        public string? RemedyId { get; set; }
        /// <summary>The code check (0.31.0): "flagged", "reviewed" (confirmed or changed) or "any" (flagged or reviewed). Nothing while the check is off.</summary>
        public string? CodeCheck { get; set; }
        /// <summary>The failure tree's work (0.14.0): a code recorded, or a breakdown — so a report line opens the same work orders.</summary>
        public bool? InFailureTree { get; set; }
        public bool? Mine { get; set; }
        /// <summary>No person assigned (a team may be set): the home page's "Unassigned work" (0.22.0).</summary>
        public bool? Unassigned { get; set; }
        /// <summary>Old name of <see cref="Late"/> (phones and bookmarks).</summary>
        public bool? Overdue { get; set; }
        /// <summary>Past the due time, or past the start-by with nobody having acted on it.</summary>
        public bool? Late { get; set; }
        /// <summary>Past the start-by with nobody having acted on it.</summary>
        public bool? ResponseLate { get; set; }
        /// <summary>Open and due soon (less than a quarter of the target, or 2 hours, left).</summary>
        public bool? DueSoon { get; set; }
        public bool? ActiveOnly { get; set; }
        public DateOnly? CreatedFrom { get; set; }
        public DateOnly? CreatedTo { get; set; }
        public DateOnly? DueFrom { get; set; }
        public DateOnly? DueTo { get; set; }
        /// <summary>"pm", "request" or "direct" (raised without a PM or request); anything else is ignored.</summary>
        public string? Source { get; set; }
        public string? Sort { get; set; }
        public string? Dir { get; set; }
        public int? Page { get; set; }
        public int? PageSize { get; set; }
    }

    private static readonly Dictionary<string, Expression<Func<WorkOrder, object?>>> SortMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["number"] = w => w.Number, ["title"] = w => w.Title, ["status"] = w => w.Status, ["priority"] = w => w.Priority, ["type"] = w => w.Type,
        ["dueDate"] = w => w.DueDate,
        // Earliest due first with undated work last (the home page's My work and Late work, 0.22.0).
        ["dueSoonest"] = w => w.DueDate ?? DateOnly.MaxValue,
        ["createdAt"] = w => w.CreatedAt, ["site"] = w => w.Site!.Name, ["asset"] = w => w.Asset!.AssetNumber,
        ["completedAt"] = w => w.CompletedAt,
    };

    /// <summary>The same sorts for Arabic readers: the title sorts by the text they see (0.28.0).</summary>
    private static readonly Dictionary<string, Expression<Func<WorkOrder, object?>>> SortMapAr = new(SortMap, StringComparer.OrdinalIgnoreCase) { ["title"] = w => w.TitleAr ?? w.Title };

    public sealed record WorkOrderListItem(Guid Id, string Number, string Title, WorkType Type, WorkPriority Priority, WorkOrderStatus Status, HoldReason? HoldReason,
        Guid SiteId, string SiteName, Guid? LocationId, string? LocationPath, Guid? AssetId, string? AssetNumber, string? AssetName, string? TradeName,
        List<string> Assignees, DateOnly? DueDate, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, bool IsOverdue,
        DateTimeOffset? DueAt, DateTimeOffset? StartBy, DateTimeOffset? RespondedAt, SlaState ResponseState, SlaState CompletionState, string? TeamName = null,
        string? CancelReasonName = null, bool OnlyWhenStopped = false, Guid? GroupId = null, string? GroupNumber = null,
        string? SymptomName = null, string? CauseName = null, string? RemedyName = null,
        CodeCheckStatus? CodeCheckStatus = null, List<CodeCheckReason>? CodeCheckReasons = null,
        // 0.42.0: "7.250" or "3.100–3.400" (km, no unit), null without chainage. In the export's default columns only while maps are on (D9).
        string? Chainage = null);

    /// <summary>The default export columns left out while maps are off (D9).</summary>
    private static readonly IReadOnlySet<string> MapColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "chainage" };

    public static void MapWorkOrderEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/work-orders").WithTags("Work orders");

        g.MapGet("/", ([AsParameters] WorkOrderFilter f, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
            ListAsync(db, f, ctx, f.Page ?? 1, f.PageSize ?? 25, ct)).RequirePermission(Permissions.WorkOrdersView);

        g.MapGet("/export", async ([AsParameters] WorkOrderFilter f, HttpContext http, CmmsDbContext db, ITenantContext ctx, IOptions<MapOptions> maps,
            CancellationToken ct) =>
        {
            var hidden = await MapSwitch.IsOnAsync(db, maps.Value, ct) ? null : MapColumns;
            return await ListExport.FileAsync(http, db, "work-orders", (page, size) => ListAsync(db, f, ctx, page, size, ct, ListExport.MaxRows), ct, hidden);
        }).RequirePermission(Permissions.WorkOrdersView);

        // Counts per status for the list tabs (same filters, ignoring status).
        g.MapGet("/summary", async ([AsParameters] WorkOrderFilter f, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var q = await FilterAsync(db, f, ctx, includeStatus: false, ct);
            var byStatus = await q.GroupBy(w => w.Status).Select(x => new { Status = x.Key, Count = x.Count() }).ToListAsync(ct);
            var overdue = await SlaQueries.LateWork(q, DateTimeOffset.UtcNow).CountAsync(ct);
            return new { byStatus, overdue };
        }).RequirePermission(Permissions.WorkOrdersView);

        g.MapGet("/{id:guid}", async (Guid id, CmmsDbContext db, HttpContext http, PermissionService perms, CancellationToken ct) =>
        {
            var w = await db.WorkOrders.AsNoTracking().Include(x => x.Site).Include(x => x.Location).Include(x => x.Asset).Include(x => x.Trade).Include(x => x.Team).Include(x => x.FailureCode).Include(x => x.Symptom).Include(x => x.Remedy)
                .Include(x => x.CancelReason).Include(x => x.Assignees).ThenInclude(a => a.Employee).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (w is null) return Results.NotFound();
            var trail = new List<object>();
            if (w.Location is not null)
            {
                var ids = LocationEndpoints.PathIds(w.Location.Path).ToList();
                trail.AddRange((await db.Locations.AsNoTracking().Where(l => ids.Contains(l.Id)).Select(l => new { l.Id, l.Name, l.NameAr, l.Depth }).ToListAsync(ct))
                    .OrderBy(l => l.Depth).Select(l => new { l.Id, Name = Bilingual.Pick(l.Name, l.NameAr) }));
            }
            var tasks = await db.WorkOrderTasks.AsNoTracking().Where(t => t.WorkOrderId == id).OrderBy(t => t.Sequence).ToListAsync(ct);
            var followIds = tasks.SelectMany(t => new[] { t.FollowUpWorkOrderId, t.FollowUpRequestId }).OfType<Guid>().ToList();
            var followUpNumbers = followIds.Count == 0 ? [] : (await db.WorkOrders.AllSites().AsNoTracking().Where(x => followIds.Contains(x.Id)).Select(x => new { x.Id, x.Number }).ToListAsync(ct))
                .Concat(await db.WorkRequests.AllSites().AsNoTracking().Where(x => followIds.Contains(x.Id)).Select(x => new { x.Id, x.Number }).ToListAsync(ct))
                .ToDictionary(x => x.Id, x => x.Number);
            // Smart checklists (0.13.0): the points steps use, the meters they read and the photos taken on them.
            var stepPoints = await Checklists.PointsAsync(db, tasks.Select(t => t.MeasurementPointId), ct);
            var meterIds = tasks.Select(t => t.MeterId).OfType<Guid>().Distinct().ToList();
            var meterNames = meterIds.Count == 0 ? [] : await db.Meters.AllSites().AsNoTracking().Where(m => meterIds.Contains(m.Id))
                .ToDictionaryAsync(m => m.Id, m => $"{m.Code} · {m.Name} ({m.Unit})", ct);
            var stepPhotos = (await db.Attachments.AsNoTracking().Where(a => a.EntityType == "WorkOrder" && a.EntityId == id && a.WorkOrderTaskId != null).OrderBy(a => a.CreatedAt)
                .Select(a => new { TaskId = a.WorkOrderTaskId!.Value, a.Id, a.FileName, a.ContentType }).ToListAsync(ct)).ToLookup(a => a.TaskId, a => new { a.Id, a.FileName, a.ContentType });
            var roundAssets = await db.WorkOrderAssets.AsNoTracking().Where(a => a.WorkOrderId == id && a.Asset != null).OrderBy(a => a.Sequence)
                .Select(a => new { a.Asset!.Id, a.Asset.AssetNumber, Name = Bilingual.Arabic && a.Asset.NameAr != null ? a.Asset.NameAr : a.Asset.Name }).ToListAsync(ct);
            var labor = await db.WorkOrderLabor.AsNoTracking().Where(l => l.WorkOrderId == id).OrderByDescending(l => l.WorkDate).ThenByDescending(l => l.CreatedAt)
                .Select(l => new { l.Id, l.EmployeeId, EmployeeName = l.Employee!.FullName, l.WorkDate, l.CreatedAt, l.Hours, l.OvertimeHours, l.Rate, l.OvertimeRate, l.Notes,
                    Cost = l.Hours * l.Rate + l.OvertimeHours * l.OvertimeRate, CompanyName = l.Employee.CompanyRecord == null ? null : l.Employee.CompanyRecord.Name }).ToListAsync(ct);
            // Contractor lines (0.17.0); labour of employees linked to a company counts as contractor cost, not labour.
            var contractors = await db.WorkOrderContractors.AsNoTracking().Where(l => l.WorkOrderId == id).OrderBy(l => l.CreatedAt)
                .Select(l => new
                {
                    l.Id, l.SupplierId, CompanyName = l.Supplier!.Name, CategoryId = l.ContractorCategoryId, CategoryName = l.Category == null ? null : l.Category.Name, l.ContactId,
                    PersonName = l.ContactId == null ? l.PersonName : db.SupplierContacts.Where(c => c.Id == l.ContactId).Select(c => c.Name).FirstOrDefault(),
                    l.PlannedHours, l.HoursDone, l.DoneOn, l.Rate, Cost = l.HoursDone * l.Rate, PlannedCost = l.PlannedHours * l.Rate, l.Notes, l.PlannedOn,
                }).ToListAsync(ct);
            var linkedLabour = labor.Where(l => l.CompanyName is not null).Sum(l => l.Cost);
            // The contract the work is done under, and the active contract covering its asset (0.17.0).
            var contract = w.ContractId is { } kid ? await db.Contracts.AllSites().AsNoTracking().Where(k => k.Id == kid)
                .Select(k => new { k.Id, k.Number, k.Title, CompanyName = k.Supplier!.Name }).FirstOrDefaultAsync(ct) : null;
            var coveredBy = await ContractEndpoints.CoveredByAsync(db, w.AssetId, w.ContractId, ct);
            var costs = (await db.WorkOrderCosts.AsNoTracking().Where(c => c.WorkOrderId == id).OrderBy(c => c.CreatedAt)
                .Select(c => new { c.Id, c.Description, c.Quantity, c.UnitCost, c.Vendor, c.Reference, Total = c.Quantity * c.UnitCost, c.CreatedAt, c.ToolCheckoutId }).ToListAsync(ct))
                // A tool's charge (0.41.0) is CMX's own line: said in the reader's language.
                .Select(c => c.ToolCheckoutId is null ? c : c with { Description = Translator.T(c.Description) }).ToList();
            var parts = await db.StockTransactions.AsNoTracking().Where(t => t.WorkOrderId == id && (t.Type == FourC.Cmms.Core.Inventory.StockTransactionType.Issue || t.Type == FourC.Cmms.Core.Inventory.StockTransactionType.Return))
                .OrderByDescending(t => t.Date).ThenByDescending(t => t.CreatedAt)
                .Select(t => new { t.Id, t.Type, t.Date, t.PartId, t.Part!.PartNumber, PartName = Bilingual.Arabic && t.Part.NameAr != null ? t.Part.NameAr : t.Part.Name, t.Part.UnitOfMeasure, t.StoreId, StoreCode = t.Store!.Code,
                    Quantity = -t.Quantity, t.UnitCost, Total = Math.Round(-t.Quantity * t.UnitCost, 2), t.BatchNumber, Notes = StoredText.Show(t.Notes), t.CreatedByName }).ToListAsync(ct);
            var request = w.WorkRequestId is { } rid ? await db.WorkRequests.AsNoTracking().Where(r => r.Id == rid)
                .Select(r => new { r.Id, r.Number, r.RequesterName, r.RespondBy, r.DecidedAt, r.Status, AwaitingFeedback = r.AwaitingFeedbackSince != null }).FirstOrDefaultAsync(ct) : null;
            // The requester's latest answer to the finished work.
            var feedback = request is null ? null : await db.RequestFeedback.AsNoTracking().Where(f => f.WorkRequestId == request.Id).OrderByDescending(f => f.AnsweredAt)
                .Select(f => new { f.Accepted, f.Rating, f.Comment, f.ByName, f.AnsweredAt }).FirstOrDefaultAsync(ct);
            // The request's thread, shown read-only (not copied).
            var requestComments = request is null ? [] : await WorkRequestEndpoints.CommentsAsync(db, request.Id, ct);
            var downtime = w.DowntimeEventId is { } did ? await db.DowntimeEvents.AsNoTracking().Where(e => e.Id == did)
                .Select(e => new { e.Id, e.StartedAt, e.EndedAt, e.Source, e.SourceNumber }).FirstOrDefaultAsync(ct) : null;
            var assetDownSince = w.AssetId is { } aid ? await db.DowntimeEvents.AsNoTracking().Where(e => e.AssetId == aid && e.EndedAt == null)
                .Select(e => (DateTimeOffset?)e.StartedAt).FirstOrDefaultAsync(ct) : null;
            var settings = await SlaQueries.SettingsAsync(db, ct);
            var now = DateTimeOffset.UtcNow;
            var sla = SlaQueries.Work(settings, w.Priority, w.Status, w.StartBy, w.RespondedAt, w.DueAt, w.DueFromTarget, w.CompletedAt, now);
            // Raised as a request: its response was the request's decision.
            if (request is not null) sla = sla with
            {
                Response = Sla.State(request.RespondBy, request.DecidedAt, now, Sla.For(settings, w.Priority)?.RespondMinutes is { } m ? TimeSpan.FromMinutes(m) : null),
                RespondBy = request.RespondBy, RespondedAt = request.DecidedAt,
            };
            var mine = await perms.GetAsync(UserId(http));
            var transitions = WorkOrderWorkflow.NextStatuses(w.Status)
                .Where(s => mine.Contains(Permissions.WorkOrdersExecute) && (!WorkOrderWorkflow.RequiresClosePermission(w.Status, s) || mine.Contains(Permissions.WorkOrdersClose)));
            var locationNotes = Bilingual.PickNote(w.Location?.NotesToTechnician, w.Location?.NotesToTechnicianAr);
            // Signatures captured on completion (technician view), for the work order page and the job card.
            var signatures = await db.Attachments.AsNoTracking().Where(a => a.EntityType == "WorkOrder" && a.EntityId == id && a.IsSignature).OrderBy(a => a.CreatedAt)
                .Select(a => new { a.Id, a.SignedBy, a.CreatedAt }).ToListAsync(ct);
            var planned = await Planning.LinesAsync(db, w, ct);
            var labour = Planning.Labour(w.Assignees.Select(a => (a.PlannedHours, a.Employee?.HourlyRate)).ToList(), w.EstimatedHours);
            var plannedParts = planned.Sum(p => p.PlannedCost);
            // Tools (0.41.0): the planned lines (with the shortage warning on the job day), those out on the job now and those back from it with their charge.
            // Read only when the organization has a tool part or some work has a tool line (each asked once a context), so an organization with nothing set
            // up pays no read per work order; it gets tools: null (no Tools tab), as does a job with no line while no part is a tool.
            var toolParts = await ToolPlan.AnyToolPartsAsync(db, ct);
            var toolsRead = toolParts || await ToolPlan.AnyToolLinesAsync(db, ct);
            List<PlannedToolView> toolLines = toolsRead ? await ToolPlan.LinesAsync(db, w, ct) : [];
            var toolHours = toolLines.Sum(l => (l.PlannedHours ?? 0) * l.Quantity);
            var toolCost = toolLines.Sum(l => l.PlannedCost);
            List<JobTool> toolsOut = toolsRead ? (await ToolDesk.OutOnJobsAsync(db, [id], ct))[id].ToList() : [];
            var toolCharges = costs.Where(c => c.ToolCheckoutId != null).GroupBy(c => c.ToolCheckoutId!.Value).ToDictionary(g => g.Key, g => g.Sum(c => c.Total));
            List<ReturnedTool> toolsBack = toolsRead ? await ToolDesk.BackFromJobAsync(db, id, toolCharges, ct) : [];
            var tools = toolParts || toolLines.Count > 0 || toolsOut.Count > 0 || toolsBack.Count > 0
                ? new { Planned = toolLines, Out = toolsOut, Returned = toolsBack } : null;
            var pm = w.PmScheduleId is { } pmId ? await db.PmSchedules.AsNoTracking().Where(p => p.Id == pmId).Select(p => new { p.Id, p.Code, Name = Bilingual.Arabic && p.NameAr != null ? p.NameAr : p.Name }).FirstOrDefaultAsync(ct) : null;
            // The work template it was made from (0.12.0): its documents are shown, not copied, so they follow changes.
            var template = w.PmTaskId is { } tplId ? await db.PmTasks.AsNoTracking().Where(t => t.Id == tplId)
                .Select(t => new { t.Id, t.Code, Name = Bilingual.Arabic && t.NameAr != null ? t.NameAr : t.Name, t.ExpectedStopHours }).FirstOrDefaultAsync(ct) : null;
            // ...only for people who may view PMs, as the templates' own files are (the same gate as their download).
            var templateDocuments = template is null || !mine.Contains(Permissions.PmView) ? [] : await db.Attachments.AsNoTracking().Where(a => a.EntityType == "PmTask" && a.EntityId == template.Id)
                .OrderBy(a => a.FileName).Select(a => new { a.Id, a.FileName, a.ContentType, a.Size }).ToListAsync(ct);
            // Its group (0.12.0): the group's comments are shown here, not copied.
            var group = w.GroupId is { } gid ? await db.WorkOrderGroups.AsNoTracking().Where(g => g.Id == gid).Select(g => new { g.Id, g.Number, g.Title }).FirstOrDefaultAsync(ct) : null;
            var groupComments = group is null ? [] : await WorkGroups.CommentsAsync(db, group.Id, ct);
            // The permit and lock gate as it stands now (0.40.0): why the work can't start or be completed, and what is still open on its safety plan.
            var safetyRows = await SafetyRows.LoadAsync(db, w, ct);
            var startBlock = PermitGate.StartBlock(safetyRows.Requirements, safetyRows.Permits, safetyRows.Isolations, now);
            var completeBlock = PermitGate.CompleteBlock(safetyRows.Requirements, safetyRows.Permits, safetyRows.Isolations);
            var safety = new
            {
                Gate = new
                {
                    Reasons = (startBlock?.Messages ?? []).Select(m => Translator.T(m)).ToList(),
                    CompleteReasons = (completeBlock?.Messages ?? []).Select(m => Translator.T(m)).ToList(),
                },
                // What is still open: the start items only while the work can still start (finished work's permit is properly closed, not missing).
                OpenItems = (w.Status is WorkOrderStatus.Open or WorkOrderStatus.InProgress or WorkOrderStatus.OnHold
                        ? (startBlock?.PermitItems.Count ?? 0) + safetyRows.Steps.Count(t => t.HazardId is not null && !StepRules.Answered(t))
                        : 0)
                    + (completeBlock?.LockItems.Count ?? 0),
                SiteLocked = PermitGate.SiteLocks(safetyRows.Permits, safetyRows.Isolations),
            };
            var recipients = w.RecipientIds.Count == 0 ? [] : await db.Users.AsNoTracking().Where(u => w.RecipientIds.Contains(u.Id) && u.TenantId == db.CurrentTenantId)
                .OrderBy(u => u.FullName).Select(u => new { u.Id, u.FullName }).ToListAsync(ct);
            return Results.Ok(new
            {
                w.Id, w.Number, w.Title, w.TitleAr, w.SafetyNotes, w.SafetyNotesAr, w.Description, w.Type, w.Priority, w.Status, w.HoldReason,
                w.SiteId, Site = new { w.Site!.Id, w.Site.Name }, w.LocationId, LocationTrail = trail,
                w.AssetId, Asset = w.Asset is null ? null : new { w.Asset.Id, w.Asset.AssetNumber, Name = Bilingual.Pick(w.Asset.Name, w.Asset.NameAr), w.Asset.SerialNumber, w.Asset.Status, w.Asset.Criticality,
                    NotesToTechnician = Bilingual.PickNote(w.Asset.NotesToTechnician, w.Asset.NotesToTechnicianAr),
                    w.Asset.WarrantyType, w.Asset.WarrantyExpiresOn, UnderWarranty = w.Asset.WarrantyType != FourC.Cmms.Core.Assets.WarrantyType.None && w.Asset.WarrantyExpiresOn >= Today },
                w.RequestedBy, w.PreventionNotes, w.Latitude, w.Longitude, w.ChainageFromKm, w.ChainageToKm,
                w.TradeId, TradeName = w.Trade?.Name, w.TeamId, Team = w.Team is null ? null : new { w.Team.Id, w.Team.Code, w.Team.Name, w.Team.Color }, w.FailureCodeId, FailureCode = w.FailureCode is null ? null : new { w.FailureCode.Id, w.FailureCode.Code, Name = Bilingual.Pick(w.FailureCode.Name, w.FailureCode.NameAr) },
                w.SymptomId, Symptom = w.Symptom is null ? null : new { w.Symptom.Id, w.Symptom.Code, Name = Bilingual.Pick(w.Symptom.Name, w.Symptom.NameAr) },
                w.RemedyId, Remedy = w.Remedy is null ? null : new { w.Remedy.Id, w.Remedy.Code, Name = Bilingual.Pick(w.Remedy.Name, w.Remedy.NameAr) },
                Assignees = w.Assignees.Select(a => new { a.EmployeeId, a.Employee!.FullName, a.Employee.Code, a.PlannedHours, a.Employee.HourlyRate }),
                w.PlannedStart, w.DueDate, w.PartsReadyAt, w.DueAt, w.DueFromTarget, w.StartBy, w.RespondedAt, w.EstimatedHours, w.StartedAt, w.CompletedAt, w.ClosedAt, w.CompletionNotes, w.CauseNotes, w.AssetWasDown, w.DowntimeHours,
                Downtime = downtime, AssetDownSince = assetDownSince,
                LocationNotesToTechnician = locationNotes,
                // Planned on a day none of its access windows touches.
                OutsideWindows = w.PlannedStart is { } plannedDay && !AccessWindows.Covers(w.AccessWindows, plannedDay, Sla.Zone(settings.TimeZone)),
                CancelReason = w.CancelReason is null ? null : new { w.CancelReason.Id, w.CancelReason.Code, Name = Bilingual.Pick(w.CancelReason.Name, w.CancelReason.NameAr) },
                Request = request is null ? null : new
                {
                    request.Id, request.Number, request.RequesterName, request.RespondBy, request.DecidedAt, request.Status, request.AwaitingFeedback,
                    Feedback = feedback, Comments = requestComments,
                },
                Pm = pm, w.PmDueDate, w.AccessWindows, w.OnlyWhenStopped,
                Template = template is null ? null : new { template.Id, template.Code, template.Name, template.ExpectedStopHours, Documents = templateDocuments },
                Recipients = recipients, Safety = safety,
                Qualifications = await QualificationCheck.DetailAsync(db, w, now, ct),
                Group = group is null ? null : new { group.Id, group.Number, group.Title, Comments = groupComments },
                Assets = roundAssets,
                Tasks = tasks.Select(t => new
                {
                    t.Id, t.Sequence, t.Description, t.DescriptionAr, t.IsDone, t.DoneAt, t.DoneBy, t.AssetId, t.Reading, t.Remarks, t.UpdatedAt, t.UpdatedByName,
                    t.Type, Unit = t.Unit ?? stepPoints.FirstOrDefault(p => p.Id == t.MeasurementPointId)?.Unit, Decimals = t.Decimals ?? stepPoints.FirstOrDefault(p => p.Id == t.MeasurementPointId)?.Decimals,
                    t.MeasurementPointId, t.MeterId, MeterName = t.MeterId is { } mid ? meterNames.GetValueOrDefault(mid) : null, t.PhotoRequired, t.BeforeStart, t.HazardId,
                    FollowUpKind = t.FollowUp, Answer = StepRules.ShownAnswer(t), t.Value, t.TextValue, t.Level, Photos = stepPhotos[t.Id],
                    FollowUp = t.FollowUpWorkOrderId is { } fw ? new { Kind = "workOrder", Id = fw, Number = followUpNumbers.GetValueOrDefault(fw) }
                        : t.FollowUpRequestId is { } fr ? new { Kind = "request", Id = fr, Number = followUpNumbers.GetValueOrDefault(fr) } : null,
                }),
                Source = await Checklists.SourceAsync(db, w.SourceWorkOrderId, w.SourceTaskId, ct), Points = stepPoints,
                Labor = labor, Costs = costs, Parts = parts, PlannedParts = planned, Signatures = signatures, Contractors = contractors,
                Tools = tools,
                w.ContractId, Contract = contract, CoveredBy = coveredBy,
                CodeCheck = settings.CodeCheckEnabled ? CodeQuality.CodeCheckDto.From(await db.WorkOrderCodeChecks.AsNoTracking().FirstOrDefaultAsync(c => c.WorkOrderId == id, ct)) : null,
                w.CostCentreId, CostCentrePath = w.CostCentreId is { } cc ? (await CostCentreEndpoints.PathsAsync(db, ct)).GetValueOrDefault(cc) : null,
                Planned = new
                {
                    LaborHours = labour.Hours, LaborCost = labour.Cost, PartsCost = plannedParts, ContractorHours = contractors.Sum(l => l.PlannedHours),
                    ContractorCost = contractors.Sum(l => l.PlannedCost), ToolHours = toolHours, ToolCost = toolCost,
                    TotalCost = labour.Cost + plannedParts + contractors.Sum(l => l.PlannedCost) + toolCost,
                },
                Totals = new
                {
                    LaborHours = labor.Sum(l => l.Hours + l.OvertimeHours), LaborCost = labor.Sum(l => l.Cost) - linkedLabour, PartsCost = parts.Sum(p => p.Total), OtherCost = costs.Sum(c => c.Total),
                    ContractorHours = contractors.Sum(l => l.HoursDone), ContractorCost = contractors.Sum(l => l.Cost) + linkedLabour,
                    TotalCost = labor.Sum(l => l.Cost) + parts.Sum(p => p.Total) + costs.Sum(c => c.Total) + contractors.Sum(l => l.Cost),
                },
                AllowedTransitions = transitions, IsOverdue = sla.Completion == SlaState.Late || sla.Response == SlaState.Late, Sla = sla,
                w.CreatedAt, w.UpdatedAt, w.LegacyRef, RowVersion = Convert.ToBase64String(w.RowVersion),
            });
        }).RequirePermission(Permissions.WorkOrdersView);

        g.MapPost("/", async (WorkOrderInput input, CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, CancellationToken ct) =>
        {
            var v = await ValidateAsync(input, db, ct);
            if (input.CopyPlanFromId is { } from && !await db.WorkOrders.AnyAsync(x => x.Id == from, ct)) v.Add("copyPlanFromId", "The work order to copy was not found.");
            if (await Codes.CheckAsync(db.Symptoms, input.SymptomId, null, Codes.UnknownSymptom, ct) is { } symptom) v.Add("symptomId", symptom);
            if (input.ManagesContract == true && input.ContractId is { } contract && await ContractEndpoints.ChoiceProblemAsync(db, contract, input.SiteId, ct) is { } problem)
                v.Add("contractId", problem);
            if (!v.IsValid) return v.Problem();
            // The work order, its stop and its copied plan are saved together, or none (0.29.1).
            var skipped = 0; // isolation points of the safety plans left out for being on another site (0.40.0, B6)
            var qualifications = QualificationOutcome.None; // the warnings of the qualifications check (0.41.0)
            WorkOrder w;
            // Made in person: someone without a qualification a permit type of the job needs refuses the create (B1). The catch sits outside the
            // transaction, which has rolled back and dropped what the create had tracked: no work order, no e-mail, no phone message.
            try
            {
                w = await Atomic.RunAsync(db, async tk =>
                {
                    var made = await CreateAsync(db, ctx, input, requestId: null, tk, mail: mail, onSafetyCopy: r => skipped = r.SkippedOffSite,
                        check: CheckMode.Person, onQualifications: o => qualifications = o);
                    if (input.AssetIsDown == true && made.AssetId is { } downAsset)
                    {
                        // "The asset is down": a stop from when the work order was raised, or the asset's open stop.
                        made.DowntimeEventId = (await Downtime.StartOrJoinAsync(db, downAsset, made.CreatedAt, made.Title, FourC.Cmms.Core.Assets.DowntimeSource.WorkOrder, made.Number, tk)).Id;
                        await db.SaveChangesAsync(tk);
                    }
                    if (input.CopyPlanFromId is { } source)
                    {
                        // Duplicate: the plan comes along (planned parts with stores re-picked, planned hours of technicians on both).
                        await Planning.CopyPlanAsync(db, source, made, tk);
                        await db.SaveChangesAsync(tk);
                    }
                    return made;
                }, ct);
            }
            catch (QualificationBlockedException blocked) { return blocked.ToValidator().Problem(); }
            return Results.Created($"/api/work-orders/{w.Id}", new
            {
                w.Id, w.Number, SkippedIsolationPoints = skipped, QualificationWarnings = qualifications.Warnings.Select(m => Translator.T(m)).ToList(),
            });
        }).RequirePermission(Permissions.WorkOrdersCreate);

        g.MapPut("/{id:guid}", async (Guid id, WorkOrderInput input, CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, CancellationToken ct) =>
        {
            var w = await db.WorkOrders.Include(x => x.Assignees).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (w is null) return Results.NotFound();
            if (w.Status is WorkOrderStatus.Closed or WorkOrderStatus.Cancelled) throw new DomainException("Reopen the work order before editing it.");
            // People limited to a branch: work with only an asset takes the asset's location (as when created), so it stays in the branch.
            if (db.CurrentBranchPaths is not null && input.LocationId is null && input.AssetId is { } onlyAsset)
                input = input with { LocationId = await db.Assets.Where(a => a.Id == onlyAsset).Select(a => a.LocationId).FirstOrDefaultAsync(ct) };
            // Pages from before teams (0.9.0) don't send the team: an edit from them keeps it where it still fits; a team they do
            // send is a choice.
            if (input.ManagesTeam != true && input.TeamId is null && w.TeamId is { } keep)
                input = input with { TeamId = await db.Teams.AllSites().AnyAsync(t => t.Id == keep && (t.SiteId == null || t.SiteId == input.SiteId), ct) ? keep : null };
            var v = await ValidateAsync(input, db, ct, w.TeamId, new Places.Place(w.SiteId, w.LocationId, w.AssetId),
                new WorkSpot(w.Latitude, w.Longitude, w.ChainageFromKm, w.ChainageToKm, w.AssetId));
            var teamBefore = w.TeamId;
            // The symptom (0.14.0): pages from before it don't send it, so it changes only when the page says it manages it.
            if (input.ManagesSymptom == true && await Codes.CheckAsync(db.Symptoms, input.SymptomId, w.SymptomId, Codes.UnknownSymptom, ct) is { } symptom) v.Add("symptomId", symptom);
            // The contract (0.17.0): a newly named one must be usable here; one already named stays even after it ends.
            if (input.ManagesContract == true && input.ContractId is { } contract && contract != w.ContractId
                && await ContractEndpoints.ChoiceProblemAsync(db, contract, input.SiteId, ct) is { } problem) v.Add("contractId", problem);
            // The site can't change under isolation rows or permits that are still live (0.40.0, B6); an asset change within the site touches no safety row.
            if (input.SiteId != w.SiteId && await SafetyRows.LoadAsync(db, w, ct) is var safety && PermitGate.SiteLocks(safety.Permits, safety.Isolations))
                v.Add("siteId", PermitGate.SiteLocked);
            var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
            var raisedAt = w.WorkRequestId is { } rid ? await db.WorkRequests.Where(r => r.Id == rid).Select(r => (DateTimeOffset?)r.CreatedAt).FirstOrDefaultAsync(ct) ?? w.CreatedAt : w.CreatedAt;
            // Qualifications (0.41.0): a person added whom a permit type of the work blocks is refused, as is everyone when the edit moves the job day.
            var qualifications = await EditCheckAsync(db, w, input, settings, raisedAt, ct);
            foreach (var block in qualifications.Blocks) v.Add("assigneeIds", block.BlockText());
            if (!v.IsValid) return v.Problem();
            var checkedBefore = (w.Type, w.SymptomId); // the code check follows code and type edits on completed work (0.31.0)
            if (input.ManagesSymptom == true) w.SymptomId = input.SymptomId;
            if (input.RowVersion is not null) db.Entry(w).Property(x => x.RowVersion).OriginalValue = input.RowVersion.ToVersion();
            // A group's work order takes its due date from the group (0.12.0).
            if (w.GroupId is { } inGroup && DueChanges(w, input))
                throw new DomainException(string.Format(WorkGroups.DueFromGroup,
                    await db.WorkOrderGroups.AllSites().Where(g => g.Id == inGroup).Select(g => g.Number).FirstOrDefaultAsync(ct)));
            var priorityBefore = w.Priority;
            var assetBefore = w.AssetId;
            Apply(w, input);
            if (w.AssetId != assetBefore) await Downtime.FollowAssetAsync(db, w, ct); // its own stop goes with it; any other stays behind
            if (input.AssetIsDown == false) await Downtime.UntickAsync(db, w, ct);
            if (input.AssetIsDown == true && w.DowntimeEventId is null && w.AssetId is { } downAsset)
            {
                // Finished work: a stop started now has no completion left to end it (0.29.1).
                if (w.Status == WorkOrderStatus.Completed) throw new DomainException(StopOnCompleted);
                w.DowntimeEventId = (await Downtime.StartOrJoinAsync(db, downAsset, DateTimeOffset.UtcNow, w.Title, FourC.Cmms.Core.Assets.DowntimeSource.WorkOrder, w.Number, ct)).Id;
            }
            Deadlines.OnUpdate(w, input.DueAt, input.DueDate, priorityBefore, settings, raisedAt);
            var before = w.Assignees.Select(a => a.EmployeeId).ToHashSet();
            SyncAssignees(w, input.AssigneeIds);
            await mail.AssigneesAddedAsync(db, ctx, w, w.Assignees.Select(a => a.EmployeeId).Where(e => !before.Contains(e)).ToList(), ct);
            if (w.TeamId != teamBefore) await mail.TeamGivenAsync(db, ctx, w, ct);
            if (w.Status == WorkOrderStatus.Completed && (w.Type, w.SymptomId) != checkedBefore)
                await CodeQuality.CodeCheckService.EvaluateAsync(db, settings, w, CodeCheckSource.Completion, DateTimeOffset.UtcNow, ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { w.Id, QualificationWarnings = qualifications.Warns.Select(p => Translator.T(p.WarnText())).ToList() });
        }).RequirePermission(Permissions.WorkOrdersEdit);

        g.MapDelete("/{id:guid}", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var w = await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (w is null) return Results.NotFound();
            if (await db.WorkOrderLabor.AnyAsync(l => l.WorkOrderId == id, ct)) throw new DomainException("Work with logged labour cannot be deleted. Cancel it instead.");
            if (await db.WorkOrderParts.AnyAsync(l => l.WorkOrderId == id && l.StagedQuantity > 0, ct)) throw new DomainException("Put the staged parts back first.");
            // A lock that was ever applied or a permit that was ever issued stays on the record (0.40.0, B3); the rest goes or follows the work order.
            var safety = await SafetyRows.LoadAsync(db, w, ct);
            if (PermitGate.DeleteBlocks(safety.Permits, safety.Isolations)) throw new DomainException(PermitGate.DeleteBlocked);
            // Its never-issued permits are deleted with it (soft); its never-applied rows and requirements stay, hidden with the work order.
            db.Permits.RemoveRange(await db.Permits.Where(p => p.WorkOrderId == id).ToListAsync(ct));
            db.WorkOrders.Remove(w);
            // Its request waits again for a decision (an accepted one stays closed); nothing waits for the requester any more, and their link stops working.
            var unlinked = await db.WorkRequests.Where(r => r.WorkOrderId == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.WorkOrderId, (Guid?)null)
                .SetProperty(r => r.Status, r => r.Status == WorkRequestStatus.Closed ? WorkRequestStatus.Closed : WorkRequestStatus.New)
                .SetProperty(r => r.AwaitingFeedbackSince, (DateTimeOffset?)null).SetProperty(r => r.FeedbackTokenHash, (string?)null)
                .SetProperty(r => r.FeedbackTokenExpiresAt, (DateTimeOffset?)null), ct);
            if (unlinked > 0) FourC.Cmms.Core.Auditing.AuditLog.Summary(db, "WorkOrder", id, "Deleted", $"{FourC.Cmms.Core.Auditing.AuditLog.Count(unlinked, "request", "requests")} unlinked");
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.WorkOrdersDelete);

        g.MapPost("/{id:guid}/status", async (Guid id, StatusInput input, CmmsDbContext db, ITenantContext ctx, HttpContext http, PermissionService perms, EmailOutbox mail,
            CancellationToken ct) =>
        {
            var w = await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (w is null) return Results.NotFound();
            if (!WorkOrderWorkflow.CanTransition(w.Status, input.Status)) throw new DomainException($"A work order cannot go from {w.Status} to {input.Status}.");
            if (WorkOrderWorkflow.RequiresClosePermission(w.Status, input.Status) && !(await perms.GetAsync(UserId(http))).Contains(Permissions.WorkOrdersClose))
                return Results.Forbid();
            var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
            var v = await ChangeStatusAsync(db, ctx, mail, settings, w, input, ct);
            if (!v.IsValid) return v.Problem();
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { w.Id, w.Status });
        }).RequirePermission(Permissions.WorkOrdersExecute);

        // Correcting the cost centre (0.20.0): any status, closed and cancelled included, without reopening; logged in each work
        // order's history. Its labour, parts, contractors, other costs and purchase commitments move with it.
        g.MapPost("/cost-centre", async (CostCentreChangeInput input, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var ids = Bulk.Ids(input.Ids, "work orders");
            if (input.CostCentreId is { } cc && !await db.CostCentres.AnyAsync(c => c.Id == cc && c.IsActive, ct)) throw new DomainException("Choose an active cost centre.");
            var orders = await db.WorkOrders.Where(w => ids.Contains(w.Id)).ToListAsync(ct);
            var paths = await CostCentreEndpoints.PathsAsync(db, ct);
            string Name(Guid? id) => id is { } x ? paths.GetValueOrDefault(x) ?? "No cost centre" : "No cost centre";
            var changed = 0;
            var now = DateTimeOffset.UtcNow;
            foreach (var w in orders.Where(w => w.CostCentreId != input.CostCentreId))
            {
                // A note in the work order's activity says who moved it and from where (the audit keeps the field change too).
                AddComment(db, ctx, w.Id, $"Cost centre: {Name(w.CostCentreId)} → {Name(input.CostCentreId)}", now);
                w.CostCentreId = input.CostCentreId;
                changed++;
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { Changed = changed });
        }).RequirePermission(Permissions.WorkOrdersEdit);

        // Many work orders at once: one change (status, priority, more technicians or, 0.42.0, a crew), the same rules as one at a time.
        // Rows that can't change are skipped with the reason; the rest are saved together.
        g.MapPost("/bulk", async (BulkInput input, CmmsDbContext db, ITenantContext ctx, HttpContext http, PermissionService perms, EmailOutbox mail,
            CancellationToken ct) =>
        {
            var ids = Bulk.Ids(input.Ids, "work orders");
            var add = (input.AddAssigneeIds ?? []).Distinct().ToList();
            if ((input.Status is null ? 0 : 1) + (input.Priority is null ? 0 : 1) + (add.Count > 0 ? 1 : 0) + (input.AddTeamId is null ? 0 : 1) != 1)
                throw new DomainException("Choose one change to make.");
            var mine = await perms.GetAsync(UserId(http));
            if (!mine.Contains(input.Status is null ? Permissions.WorkOrdersEdit : Permissions.WorkOrdersExecute)) return Results.Forbid();
            if (input.Priority is { } wanted && !Enum.IsDefined(wanted)) throw new DomainException("Unknown priority.");
            if (input.Status is { Status: WorkOrderStatus.OnHold, HoldReason: null })
                return new Validator().When(true, "holdReason", "Choose why the work is on hold.").Problem();
            if (add.Count > 0 && await db.Employees.CountAsync(e => add.Contains(e.Id), ct) != add.Count) throw new DomainException("A chosen technician wasn't found.");

            var rows = await db.WorkOrders.Include(x => x.Assignees).Where(w => ids.Contains(w.Id)).OrderBy(w => w.Number).ToListAsync(ct);
            // A priority change recomputes target deadlines from when the work was raised (as on the edit page).
            var requestIds = rows.Where(r => r.WorkRequestId != null).Select(r => r.WorkRequestId!.Value).ToList();
            var raised = await db.WorkRequests.Where(r => requestIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.CreatedAt, ct);
            var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
            var canClose = mine.Contains(Permissions.WorkOrdersClose);
            // Qualifications (0.41.0): the people each open row gains, checked for all rows together (a fixed number of queries, one when the
            // organization has set nothing up, none for a status or priority change). A row a permit type blocks is skipped with the sentences.
            var qualifications = await QualificationCheck.ForManyAsync(db, rows.Where(w => w.Status is not (WorkOrderStatus.Closed or WorkOrderStatus.Cancelled))
                .Select(w => new CheckJob(w, add.Where(e => w.Assignees.All(a => a.EmployeeId != e)).ToList())).ToList(), DateTimeOffset.UtcNow, ct);
            var skipped = new List<BulkSkip>();
            var held = new List<BulkSkip>();
            var warnings = new List<BulkSkip>();
            var updated = 0;
            var give = input.AddTeamId is { } crewId ? new CrewGive(db, ctx, mail, crewId) : null;
            if (give is not null) await give.PrepareAsync(rows, ct);
            foreach (var w in rows)
            {
                string? reason = null;
                string? heldNote = null;
                if (input.Status is { } st)
                {
                    // Every refusal in the reader's language, each message on its own (as the group and the phone do); the held note stays English, the web reads it.
                    if (!WorkOrderWorkflow.CanTransition(w.Status, st.Status))
                        reason = Translator.T($"It can't go from {TableExport.Words(w.Status.ToString()).ToLowerInvariant()} to {TableExport.Words(st.Status.ToString()).ToLowerInvariant()}.");
                    else if (WorkOrderWorkflow.RequiresClosePermission(w.Status, st.Status) && !canClose) reason = Translator.T("You can't close, cancel or reopen closed work orders.");
                    else if (await ChangeStatusAsync(db, ctx, mail, settings, w, st, ct) is { IsValid: false } v) reason = string.Join(" ", v.Messages.Select(m => Translator.T(m)));
                    else heldNote = HeldNote(db, w, st.Status);
                }
                else if (w.Status is WorkOrderStatus.Closed or WorkOrderStatus.Cancelled) reason = Translator.T("Reopen it first.");
                else if (input.Priority is { } priority)
                {
                    var before = w.Priority;
                    w.Priority = priority;
                    Deadlines.OnUpdate(w, w.DueAt, w.DueDate, before, settings,
                        w.WorkRequestId is { } rid && raised.TryGetValue(rid, out var at) ? at : w.CreatedAt);
                }
                else if (give is not null) reason = await give.RowAsync(w, warnings, ct);
                else if (qualifications.GetValueOrDefault(w.Id) is { } blocked && blocked.Blocks.Any())
                    reason = string.Join(" ", blocked.Blocks.Select(p => Translator.T(p.BlockText())));
                else
                {
                    var before = w.Assignees.Select(a => a.EmployeeId).ToHashSet();
                    SyncAssignees(w, [.. before, .. add]);
                    await mail.AssigneesAddedAsync(db, ctx, w, add.Where(e => !before.Contains(e)).ToList(), ct);
                    if (qualifications.GetValueOrDefault(w.Id) is { } gaps && gaps.Warns.Any())
                        warnings.Add(new BulkSkip(w.Id, w.Number, string.Join(" ", gaps.Warns.Select(p => Translator.T(p.WarnText())))));
                }
                if (reason is not null) skipped.Add(new BulkSkip(w.Id, w.Number, reason));
                else if (heldNote is not null) held.Add(new BulkSkip(w.Id, w.Number, heldNote));
                else updated++;
            }
            skipped.AddRange(ids.Except(rows.Select(r => r.Id)).Select(missing => new BulkSkip(missing, "", Translator.T("Not found."))));
            await db.SaveChangesAsync(ct);
            return Results.Ok(new WorkOrderBulkResult(updated, skipped, held, warnings));
        }).RequirePermission(Permissions.WorkOrdersView);

        // "Check Warranty/WO" (4CSQL): warranty status plus open requests and work on an asset, to avoid duplicate jobs.
        api.MapGet("/assets/{assetId:guid}/open-work", async (Guid assetId, CmmsDbContext db, CancellationToken ct) =>
        {
            var a = await db.Assets.AsNoTracking().Where(x => x.Id == assetId).Select(x => new { x.Id, x.Status, x.WarrantyType, x.WarrantyExpiresOn }).FirstOrDefaultAsync(ct);
            if (a is null) return Results.NotFound();
            var orders = await db.WorkOrders.AsNoTracking().Where(w => (w.AssetId == assetId || w.Assets.Any(a => a.AssetId == assetId)) && (w.Status == WorkOrderStatus.Open || w.Status == WorkOrderStatus.InProgress || w.Status == WorkOrderStatus.OnHold))
                .OrderByDescending(w => w.CreatedAt).Take(10).Select(w => new { w.Id, w.Number, Title = Bilingual.Arabic && w.TitleAr != null ? w.TitleAr : w.Title, w.Status, w.Priority }).ToListAsync(ct);
            var requests = await db.WorkRequests.AsNoTracking().Where(r => r.AssetId == assetId && r.Status == WorkRequestStatus.New)
                .OrderByDescending(r => r.CreatedAt).Take(10).Select(r => new { r.Id, r.Number, r.Title }).ToListAsync(ct);
            return Results.Ok(new
            {
                a.Status, a.WarrantyType, a.WarrantyExpiresOn,
                UnderWarranty = a.WarrantyType != FourC.Cmms.Core.Assets.WarrantyType.None && a.WarrantyExpiresOn >= Today, OpenWorkOrders = orders, OpenRequests = requests,
            });
        }).WithTags("Work orders").RequireAuthorization();

        // ---- Tasks ----
        g.MapPost("/{id:guid}/tasks", async (Guid id, TaskInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            await RequireOpenAsync(db, id, ct);
            var v = new Validator().Required("description", input.Description, "Task", 1000);
            if (!v.IsValid) return v.Problem();
            var seq = (await db.WorkOrderTasks.Where(t => t.WorkOrderId == id).MaxAsync(t => (int?)t.Sequence, ct) ?? 0) + 1;
            var task = new WorkOrderTask { WorkOrderId = id, Sequence = seq, Description = input.Description!.Trim(), DescriptionAr = Cut(input.DescriptionAr.Clean(), 1000) };
            db.WorkOrderTasks.Add(task);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { task.Id });
        }).RequirePermission(Permissions.WorkOrdersExecute);

        g.MapPut("/{id:guid}/tasks/{taskId:guid}", async (Guid id, Guid taskId, TaskInput input, CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, CancellationToken ct) =>
        {
            await RequireOpenAsync(db, id, ct);
            var w = await db.WorkOrders.FirstAsync(x => x.Id == id, ct);
            var t = await db.WorkOrderTasks.FirstOrDefaultAsync(x => x.Id == taskId && x.WorkOrderId == id, ct);
            if (t is null) return Results.NotFound();
            var v = new Validator().When(input.Reading is { Length: > 100 }, "reading", "Reading can be at most 100 characters.")
                .When(input.Remarks is { Length: > 2000 }, "remarks", "Remarks can be at most 2000 characters.");
            if (!v.IsValid) return v.Problem();
            if (input.Description.Clean() is { } d) t.Description = d.Length > 1000 ? d[..1000] : d;
            if (input.DescriptionAr is not null) t.DescriptionAr = Cut(input.DescriptionAr.Clean(), 1000);
            var settings = (await db.Tenants.AsNoTracking().FirstAsync(x => x.Id == db.CurrentTenantId, ct)).Settings;
            // One transaction: the answer, its follow-up and an automatic start are saved together or not at all.
            return await db.InTransactionAsync(async tk =>
            {
                var answered = await Checklists.AnswerAsync(db, ctx, mail, settings, w, t,
                    new Checklists.StepChange(input.IsDone, input.Answer, input.Value, input.Text, input.MeterId, input.Reading, input.Remarks, input.Confirm), DateTimeOffset.UtcNow, tk);
                if (!answered.IsValid) return answered.Problem();
                await db.SaveChangesAsync(tk);
                var followUp = t.FollowUpWorkOrderId is { } fw ? new { Kind = "workOrder", Id = fw, Number = await db.WorkOrders.AllSites().Where(x => x.Id == fw).Select(x => x.Number).FirstAsync(tk) }
                    : t.FollowUpRequestId is { } fr ? new { Kind = "request", Id = fr, Number = await db.WorkRequests.AllSites().Where(x => x.Id == fr).Select(x => x.Number).FirstAsync(tk) } : null;
                return Results.Ok(new { t.Id, t.IsDone, t.Level, FollowUp = followUp });
            }, ct);
        }).RequirePermission(Permissions.WorkOrdersExecute);

        // All OK (0.13.0): every unanswered plain Check step of the work order (or of one round asset) answered OK; never safety or photo steps.
        g.MapPost("/{id:guid}/tasks/all-ok", async (Guid id, AllOkInput input, CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, CancellationToken ct) =>
        {
            await RequireOpenAsync(db, id, ct);
            var w = await db.WorkOrders.FirstAsync(x => x.Id == id, ct);
            var steps = await db.WorkOrderTasks.Where(t => t.WorkOrderId == id).OrderBy(t => t.Sequence).ToListAsync(ct);
            var open = steps.Where(t => t.Type == StepType.Check && !t.BeforeStart && !t.PhotoRequired && t.Answer is null
                && (input.AssetId is null || t.AssetId == input.AssetId)).ToList();
            foreach (var asset in open.Select(t => t.AssetId).Distinct())
                if (StepRules.SafetyBlock(steps, asset, forStart: false) is { } safety) throw new DomainException(safety);
            var settings = (await db.Tenants.AsNoTracking().FirstAsync(x => x.Id == db.CurrentTenantId, ct)).Settings;
            var now = DateTimeOffset.UtcNow;
            return await db.InTransactionAsync(async tk =>
            {
                foreach (var t in open)
                {
                    var v = await Checklists.AnswerAsync(db, ctx, mail, settings, w, t, new Checklists.StepChange(null, StepAnswer.Ok), now, tk);
                    if (!v.IsValid) return v.Problem();
                }
                await db.SaveChangesAsync(tk);
                return Results.Ok(new { Answered = open.Count });
            }, ct);
        }).RequirePermission(Permissions.WorkOrdersExecute);

        g.MapDelete("/{id:guid}/tasks/{taskId:guid}", async (Guid id, Guid taskId, CmmsDbContext db, ITenantContext ctx, PermissionService perms, CancellationToken ct) =>
        {
            await RequireOpenAsync(db, id, ct);
            var steps = await db.WorkOrderTasks.Where(x => x.Id == taskId && x.WorkOrderId == id).ToListAsync(ct);
            // The safety gate (0.29.1): "before starting" and photo-required steps go only with the right to edit work orders; carrying out
            // work is enough for any other step, and for adding and answering steps. Checked here because the permission depends on the step.
            if (steps.Any(x => x.BeforeStart || x.PhotoRequired) && !(await perms.GetAsync(ctx.UserId!.Value)).Contains(Permissions.WorkOrdersEdit))
                throw new DomainException(Checklists.GateRemoval);
            db.WorkOrderTasks.RemoveRange(steps); // each line logged (0.25.0)
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.WorkOrdersExecute);

        // ---- Labour ----
        g.MapPost("/{id:guid}/labor", async (Guid id, LaborInput input, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            await RequireOpenAsync(db, id, ct);
            var (v, l) = await AddLaborAsync(db, ctx, id, input, ct);
            if (!v.IsValid) return v.Problem();
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { l!.Id });
        }).RequirePermission(Permissions.WorkOrdersExecute);

        // Hours for several people of the job's crew at once (0.41.0): each row at its person's own rates; a bad row saves nothing.
        g.MapPost("/{id:guid}/labor/crew", async (Guid id, Qualifications.CrewHoursInput input, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            await RequireOpenAsync(db, id, ct);
            var v = await Qualifications.Crews.LogAsync(db, ctx, id, input, ct);
            if (!v.IsValid) return v.Problem();
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { Logged = input.Rows!.Count });
        }).RequirePermission(Permissions.WorkOrdersExecute);

        // A team's members added to the work (0.41.0): the team goes on the work order, the members who work at its site and aren't on it join, and anyone
        // a permit type's qualification blocks is left off and named.
        g.MapPost("/{id:guid}/team-members", async (Guid id, Qualifications.TeamMembersInput input, CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, CancellationToken ct) =>
        {
            await RequireOpenAsync(db, id, ct);
            var w = await db.WorkOrders.Include(x => x.Assignees).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (w is null) return Results.NotFound();
            var v = new Validator();
            if (input.TeamId is null) v.Add("teamId", Qualifications.Crews.ChooseTeam);
            else await TeamEndpoints.CheckForWorkAsync(db, v, input.TeamId, w.SiteId, w.TeamId, ct);
            if (!v.IsValid) return v.Problem();
            var (result, added) = await Qualifications.Crews.AddMembersAsync(db, w, input.TeamId!.Value, null, ct);
            await mail.AssigneesAddedAsync(db, ctx, w, added, ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(result);
        }).RequirePermission(Permissions.WorkOrdersEdit);

        g.MapPut("/{id:guid}/labor/{laborId:guid}", async (Guid id, Guid laborId, LaborInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            await RequireOpenAsync(db, id, ct);
            var l = await db.WorkOrderLabor.FirstOrDefaultAsync(x => x.Id == laborId && x.WorkOrderId == id, ct);
            if (l is null) return Results.NotFound();
            var (v, emp) = await ValidateLaborAsync(input, db, ct);
            if (!v.IsValid) return v.Problem();
            if (l.EmployeeId != emp!.Id) { l.EmployeeId = emp.Id; l.Rate = emp.HourlyRate ?? 0; l.OvertimeRate = emp.OvertimeRate ?? emp.HourlyRate ?? 0; }
            l.WorkDate = input.WorkDate; l.Hours = input.Hours; l.OvertimeHours = input.OvertimeHours; l.Notes = input.Notes.Clean();
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { l.Id });
        }).RequirePermission(Permissions.WorkOrdersExecute);

        g.MapDelete("/{id:guid}/labor/{laborId:guid}", async (Guid id, Guid laborId, CmmsDbContext db, CancellationToken ct) =>
        {
            await RequireOpenAsync(db, id, ct);
            db.WorkOrderLabor.RemoveRange(await db.WorkOrderLabor.Where(x => x.Id == laborId && x.WorkOrderId == id).ToListAsync(ct)); // each line logged (0.25.0)
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.WorkOrdersExecute);

        // ---- Other costs ----
        g.MapPost("/{id:guid}/costs", async (Guid id, CostInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            await RequireOpenAsync(db, id, ct);
            var v = ValidateCost(input);
            if (!v.IsValid) return v.Problem();
            var c = new WorkOrderCost { WorkOrderId = id, Description = input.Description.Trim(), Quantity = input.Quantity, UnitCost = input.UnitCost, Vendor = input.Vendor.Clean(), Reference = input.Reference.Clean() };
            db.WorkOrderCosts.Add(c);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { c.Id });
        }).RequirePermission(Permissions.WorkOrdersExecute);

        g.MapDelete("/{id:guid}/costs/{costId:guid}", async (Guid id, Guid costId, CmmsDbContext db, CancellationToken ct) =>
        {
            await RequireOpenAsync(db, id, ct);
            var lines = await db.WorkOrderCosts.Where(x => x.Id == costId && x.WorkOrderId == id).ToListAsync(ct);
            // A tool's charge (0.41.0) follows its return: it changes on the tool, not here.
            if (lines.Any(x => x.ToolCheckoutId is not null)) throw new DomainException(FourC.Cmms.Core.Inventory.ToolRules.CostLocked);
            db.WorkOrderCosts.RemoveRange(lines); // each line logged (0.25.0)
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.WorkOrdersExecute);

        // ---- Activity: comments + status changes ----
        g.MapGet("/{id:guid}/activity", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var comments = await db.WorkOrderComments.AsNoTracking().Where(c => c.WorkOrderId == id)
                .Select(c => new { c.Id, Kind = "comment", Body = (string?)c.Body, From = (WorkOrderStatus?)null, To = (WorkOrderStatus?)null, HoldReason = (HoldReason?)null, By = c.UserName, At = c.CreatedAt }).ToListAsync(ct);
            // CMX's own history notes in the reader's language (0.29.2); a note a person typed comes back as typed.
            var changes = await db.WorkOrderStatusChanges.AsNoTracking().Where(c => c.WorkOrderId == id)
                .Select(c => new { c.Id, Kind = "status", Body = StoredText.Show(c.Note), From = c.FromStatus, To = (WorkOrderStatus?)c.ToStatus, c.HoldReason, By = c.ChangedByName, At = c.ChangedAt }).ToListAsync(ct);
            return comments.Concat(changes).OrderByDescending(x => x.At);
        }).RequirePermission(Permissions.WorkOrdersView);

        g.MapPost("/{id:guid}/comments", async (Guid id, CommentInput input, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            if (!await db.WorkOrders.AnyAsync(w => w.Id == id, ct)) return Results.NotFound();
            var v = AddComment(db, ctx, id, input.Body, DateTimeOffset.UtcNow);
            if (!v.IsValid) return v.Problem();
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { ok = true });
        }).RequirePermission(Permissions.WorkOrdersView);
    }

    // ---------------- helpers ----------------

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
    /// <summary>
    /// Checks and applies a status change to a loaded work order (the move itself and the close permission are the caller's
    /// to check). Returns the problems; nothing changes unless it is valid. The caller saves.
    /// </summary>
    internal static async Task<Validator> ChangeStatusAsync(CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, TenantSettings settings, WorkOrder w,
        StatusInput input, CancellationToken ct, bool fromPhone = false)
    {
        var now = DateTimeOffset.UtcNow;
        // Comments the organization requires (0.10.0); completing has its own completion-notes rule below.
        var rules = settings.CommentRequiredFor ?? [];
        var note = input.Note.Clean();
        var reopening = w.Status is WorkOrderStatus.Completed or WorkOrderStatus.Closed or WorkOrderStatus.Cancelled && input.Status is WorkOrderStatus.InProgress or WorkOrderStatus.Open;
        var v = new Validator().MaxLength("note", input.Note, "Note", 2000)
            .When(input.Status == WorkOrderStatus.OnHold && input.HoldReason is null, "holdReason", "Choose why the work is on hold.")
            .When(input.DowntimeHours < 0, "downtimeHours", "Downtime cannot be negative.")
            .When(input.Status == WorkOrderStatus.OnHold && note is null && rules.Contains(CommentActions.Hold), "note", "Say why the work is on hold.")
            .When(reopening && note is null && rules.Contains(CommentActions.Reopen), "note", "Say why the work is reopened.")
            .When(input.Status == WorkOrderStatus.Cancelled && note is null && rules.Contains(CommentActions.Cancel), "note", "Say why the work is cancelled.");
        LocalWords? cancelReason = null; // both languages, for each e-mail's reader (0.28.0)
        if (input.Status == WorkOrderStatus.Cancelled)
        {
            if (input.CancelReasonId is { } reasonId)
            {
                cancelReason = await db.CancelReasons.Where(x => x.Id == reasonId).Select(x => new LocalWords(x.Name, x.NameAr ?? x.Name)).FirstOrDefaultAsync(ct);
                if (cancelReason is null) v.Add("cancelReasonId", "Unknown cancel reason.");
            }
            else if (await db.CancelReasons.AnyAsync(x => x.IsActive, ct)) v.Add("cancelReasonId", "Choose why it is cancelled.");
        }
        // The start and completion gates. Safety steps first (0.13.0): starting needs them answered (on a round, the round-wide ones); completing
        // needs every one, each asset's too (the steps are tracked, so answers made in this request count). Then permits and locks (0.40.0): a start
        // needs each required permit issued and each lock on and checked at the start's own time; completing needs each permit issued once and
        // each lock's full cycle. The rows are read whatever the caller's scope (B5).
        string? heldNote = null;
        if (input.Status is WorkOrderStatus.InProgress or WorkOrderStatus.Completed && input.Status != w.Status)
        {
            var rows = await SafetyRows.LoadAsync(db, w, ct, gateOnly: true);
            if (input.Status == WorkOrderStatus.Completed)
            {
                if (StepRules.CompleteSafetyBlock(rows.Steps) is { } steps) v.Add("tasks", steps);
                if (PermitGate.CompleteBlock(rows.Requirements, rows.Permits, rows.Isolations) is { } done)
                    foreach (var message in done.Messages) v.Add("safety", message);
            }
            else
            {
                if (StepRules.SafetyBlock(rows.Steps, null, forStart: true) is { } steps) v.Add("tasks", steps);
                var at = input.ActualStart ?? input.At ?? now;
                if (PermitGate.StartBlock(rows.Requirements, rows.Permits, rows.Isolations, at) is { } start)
                {
                    // A reopen of finished work that fails only on permits and locks goes On hold instead (B1); any other problem refuses it as before.
                    // The hold note is a stored line: English whatever the request's language (the types' English names), shown in the reader's
                    // language by StoredText, the note the reopen came with in front of it.
                    if (w.Status is WorkOrderStatus.Completed or WorkOrderStatus.Closed && v.IsValid)
                    {
                        var held = PermitGate.StartBlock(rows.EnglishRequirements, rows.Permits, rows.Isolations, at)
                            ?? throw new InvalidOperationException("The start gate refused in one language and not in English.");
                        var items = string.Join("; ", held.PermitItems.Concat(held.LockItems));
                        heldNote = HoldNote(note, items);
                    }
                    else foreach (var message in start.Messages) v.Add("safety", message);
                }
            }
        }
        // Cancelling (0.40.0, B3): refused while a lock is on or a permit is Issued or Suspended; its Requested and Approved permits are cancelled below.
        // The live permits are loaded tracked once, here: the check and the cancel below read the same rows, and their row versions guard the save,
        // so a permit issued meanwhile fails the save instead of leaving cancelled work with an issued permit.
        List<Permit> livePermits = [];
        if (input.Status == WorkOrderStatus.Cancelled && w.Status != WorkOrderStatus.Cancelled)
        {
            var rows = await SafetyRows.LoadAsync(db, w, ct);
            livePermits = await db.Permits.IgnoreQueryFilters()
                .Where(p => p.TenantId == w.TenantId && p.WorkOrderId == w.Id && !p.IsDeleted
                    && (p.Status == PermitStatus.Requested || p.Status == PermitStatus.Approved || p.Status == PermitStatus.Issued || p.Status == PermitStatus.Suspended))
                .ToListAsync(ct);
            if (PermitGate.CancelBlocks(rows.Permits, rows.Isolations) || livePermits.Any(p => p.Status is PermitStatus.Issued or PermitStatus.Suspended))
                v.Add("safety", PermitGate.CancelBlocked);
        }
        if (input.Status == WorkOrderStatus.Completed)
        {
            var notes = input.CompletionNotes.Clean() ?? w.CompletionNotes;
            if (settings.RequireCompletionNotes && notes is null) v.Add("completionNotes", "Describe the work that was done.");
            if (settings.RequireLaborToComplete && !await db.WorkOrderLabor.AnyAsync(l => l.WorkOrderId == w.Id, ct))
                v.Add("labor", "Log the labour before completing the work.");
            if (settings.RequireAllTasksDone && await db.WorkOrderTasks.AnyAsync(t => t.WorkOrderId == w.Id && !t.IsDone, ct))
                v.Add("tasks", "Tick every checklist step before completing the work.");
            // Photo-required steps always need a photo; Number, Meter and Text steps need an answer when the organization asks (0.13.0).
            var withPhotos = (await db.Attachments.Where(a => a.EntityType == "WorkOrder" && a.EntityId == w.Id && a.WorkOrderTaskId != null)
                .Select(a => a.WorkOrderTaskId!.Value).ToListAsync(ct)).ToHashSet();
            foreach (var problem in StepRules.CompletionProblems(await db.WorkOrderTasks.Where(t => t.WorkOrderId == w.Id).ToListAsync(ct), withPhotos, settings.RequireReadingSteps))
                v.Add("tasks", problem);
            // The codes the organization asks for (0.31.0): a linked downtime stop counts as down (Downtime.OnCompletedAsync sets it); what is sent, else what the work order already has; a cleared symptom counts as none.
            foreach (var (field, message) in FourC.Cmms.Api.Features.CodeQuality.RequiredCodes.Missing(FourC.Cmms.Api.Features.CodeQuality.RequiredCodes.Effective(settings),
                w.Type, w.DowntimeEventId is not null || (input.AssetWasDown ?? w.AssetWasDown), input.ClearSymptom == true ? null : input.SymptomId ?? w.SymptomId,
                input.FailureCodeId ?? w.FailureCodeId, input.RemedyId ?? w.RemedyId))
                v.Add(field, message);
            // Cause and remedy (0.14.0): a phone's codes are accepted even if made inactive since its list was sent.
            if (await Codes.CheckAsync(db.FailureCodes, input.FailureCodeId, w.FailureCodeId, Codes.UnknownCause, ct, fromPhone) is { } cause) v.Add("failureCodeId", cause);
            if (await Codes.CheckAsync(db.Remedies, input.RemedyId, w.RemedyId, Codes.UnknownRemedy, ct, fromPhone) is { } remedy) v.Add("remedyId", remedy);
            // The symptom (0.15.0, filled from notes by the AI report): set when given, otherwise left as it is.
            if (await Codes.CheckAsync(db.Symptoms, input.SymptomId, w.SymptomId, Codes.UnknownSymptom, ct, fromPhone) is { } symptom) v.Add("symptomId", symptom);
            if (input.ActualStart is { } st && input.ActualEnd is { } en && en < st) v.Add("actualEnd", "Actual end cannot be before the actual start.");
            if (input.ActualEnd > DateTimeOffset.UtcNow.AddHours(1)) v.Add("actualEnd", "Actual end cannot be in the future.");
        }
        if (!v.IsValid) return v;
        if (heldNote is not null) input = input with { Status = WorkOrderStatus.OnHold, HoldReason = HoldReason.WaitingForPermit, Note = heldNote };

        // Reopened or cancelled by maintenance: the requester is no longer asked to answer (their link stops working).
        if (w.Status is WorkOrderStatus.Completed or WorkOrderStatus.Closed && input.Status is not WorkOrderStatus.Closed)
            await RequestFeedbackService.EndWaitAsync(db, w, ct);
        db.WorkOrderStatusChanges.Add(new WorkOrderStatusChange
        {
            WorkOrderId = w.Id, FromStatus = w.Status, ToStatus = input.Status, HoldReason = input.Status == WorkOrderStatus.OnHold ? input.HoldReason : null,
            Note = input.Note.Clean(), ChangedAt = now, ChangedById = ctx.UserId, ChangedByName = ctx.UserName,
        });
        // Leaving Open (start, hold or straight to completed) is the response; the phone's time for offline work.
        if (input.Status != WorkOrderStatus.Open) w.RespondedAt ??= input.At ?? now;
        w.Status = input.Status;
        w.HoldReason = input.Status == WorkOrderStatus.OnHold ? input.HoldReason : null;
        w.CancelReasonId = input.Status == WorkOrderStatus.Cancelled ? input.CancelReasonId : null;
        switch (input.Status)
        {
            case WorkOrderStatus.InProgress: w.StartedAt ??= input.ActualStart ?? now; w.CompletedAt = null; w.ClosedAt = null; break;
            case WorkOrderStatus.Completed:
                // Like 4CSQL's "Calculate Dates": default actual start to when work started, else the earliest labour entry.
                var firstLabor = await db.WorkOrderLabor.Where(l => l.WorkOrderId == w.Id).OrderBy(l => l.WorkDate).Select(l => (DateOnly?)l.WorkDate).FirstOrDefaultAsync(ct);
                w.StartedAt = input.ActualStart ?? w.StartedAt ?? (firstLabor is { } fl ? new DateTimeOffset(fl.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : input.ActualEnd ?? now);
                w.CompletedAt = input.ActualEnd ?? now;
                if (w.StartedAt > w.CompletedAt) w.StartedAt = w.CompletedAt; // a derived start never comes after the end
                w.PreventionNotes = input.PreventionNotes.Clean() ?? w.PreventionNotes;
                w.CompletionNotes = input.CompletionNotes.Clean() ?? w.CompletionNotes;
                w.CauseNotes = input.CauseNotes.Clean() ?? w.CauseNotes;
                w.FailureCodeId = input.FailureCodeId ?? w.FailureCodeId;
                w.RemedyId = input.RemedyId ?? w.RemedyId;
                w.SymptomId = input.ClearSymptom == true ? null : input.SymptomId ?? w.SymptomId;
                w.AssetWasDown = input.AssetWasDown ?? w.AssetWasDown;
                w.DowntimeHours = input.DowntimeHours ?? w.DowntimeHours;
                await Downtime.OnCompletedAsync(db, ctx, w, ct); // a linked stop ends now and fills the downtime fields
                await CodeQuality.CodeCheckService.EvaluateAsync(db, settings, w, CodeCheckSource.Completion, now, ct); // the final codes, in this save (0.31.0)
                break;
            case WorkOrderStatus.Closed: w.ClosedAt = now; w.CompletedAt ??= now; break;
            case WorkOrderStatus.Open: w.CompletedAt = null; w.ClosedAt = null; break;
            case WorkOrderStatus.OnHold when heldNote is not null: w.CompletedAt = null; w.ClosedAt = null; break; // a reopen that went On hold (B1)
        }
        if (input.Status == WorkOrderStatus.Completed)
            await mail.WorkOrderCompletedAsync(db, ctx, w, ct, await RequestFeedbackService.AskAsync(db, w, now, ct));
        if (input.Status == WorkOrderStatus.Cancelled)
        {
            // Its permits that nobody has issued go with it, with the person who cancelled the work (0.40.0, B3); its requirements stay.
            foreach (var permit in livePermits.Where(p => p.Status is PermitStatus.Requested or PermitStatus.Approved))
            {
                permit.Status = PermitStatus.Cancelled;
                permit.CancelledAt = now;
                permit.CancelledById = ctx.UserId;
                permit.CancelledByName = ctx.UserName;
                permit.CancelReason = PermitGate.AutoCancelReason;
            }
            await mail.WorkOrderCancelledAsync(db, ctx, w, cancelReason, note, ct);
        }
        if (w.PmScheduleId is not null && input.Status is WorkOrderStatus.Completed or WorkOrderStatus.Cancelled)
            await PmGenerator.OnWorkOrderFinishedAsync(db, w, ct);
        return v;
    }

    /// <summary>
    /// The reopen hold note (B1), at most 2,000 characters: the person's note is shortened first, by the room the form and its items need, so the stored
    /// form stays whole (StoredText and the web read it by its form). Items that alone fill the room leave the note out.
    /// </summary>
    internal static string HoldNote(string? note, string items)
    {
        const int max = 2000;
        var room = max - string.Format(PermitGate.ReopenHeldAfterNote, "", items).Length;
        var kept = note is null || room <= 0 ? null : (note.Length > room ? note[..room] : note).TrimEnd();
        return string.IsNullOrEmpty(kept) ? Cut(string.Format(PermitGate.ReopenHeld, items), max)! : string.Format(PermitGate.ReopenHeldAfterNote, kept, items);
    }

    /// <summary>
    /// The hold note when a move asked for In progress went On hold instead (B1, in <see cref="ChangeStatusAsync"/>): the note of the status change
    /// it just added; null when the move did what was asked.
    /// </summary>
    internal static string? HeldNote(CmmsDbContext db, WorkOrder w, WorkOrderStatus asked) =>
        asked == WorkOrderStatus.InProgress && w.Status == WorkOrderStatus.OnHold
            ? db.ChangeTracker.Entries<WorkOrderStatusChange>().Where(e => e.State == EntityState.Added && e.Entity.WorkOrderId == w.Id && e.Entity.ToStatus == WorkOrderStatus.OnHold)
                .Select(e => e.Entity.Note).LastOrDefault() ?? ""
            : null;

    private static Guid UserId(HttpContext http) => Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static List<T> ParseEnums<T>(string? csv) where T : struct, Enum =>
        (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => Enum.TryParse<T>(x, true, out var e) ? (T?)e : null).OfType<T>().ToList();

    /// <summary>One page of the work-order list (the list screen and its export share it, so their rows can't differ).</summary>
    internal static async Task<PagedResult<WorkOrderListItem>> ListAsync(CmmsDbContext db, WorkOrderFilter f, ITenantContext ctx, int page, int pageSize,
        CancellationToken ct, int maxPageSize = 500)
    {
        var q = await FilterAsync(db, f, ctx, includeStatus: true, ct);
        var settings = await SlaQueries.SettingsAsync(db, ct);
        var now = DateTimeOffset.UtcNow;
        var ar = Bilingual.Arabic;
        var paged = await q.SortBy(f.Sort, f.Dir, ar ? SortMapAr : SortMap, "createdAt").Select(w => new
        {
            w.Id, w.Number, Title = ar && w.TitleAr != null ? w.TitleAr : w.Title, w.Type, w.Priority, w.Status, w.HoldReason, w.SiteId, SiteName = w.Site!.Name, w.LocationId, LocationPath = w.Location!.Path,
            w.AssetId, AssetNumber = w.Asset!.AssetNumber, AssetName = ar && w.Asset.NameAr != null ? w.Asset.NameAr : w.Asset.Name, TradeName = w.Trade!.Name, TeamName = w.Team!.Name,
            Assignees = w.Assignees.Select(a => a.Employee!.FullName).ToList(), w.DueDate, w.CreatedAt, w.CompletedAt,
            w.DueAt, w.StartBy, w.RespondedAt, w.DueFromTarget, CancelReasonName = ar && w.CancelReason!.NameAr != null ? w.CancelReason.NameAr : w.CancelReason!.Name, w.OnlyWhenStopped,
            w.GroupId, GroupNumber = db.WorkOrderGroups.Where(g => g.Id == w.GroupId).Select(g => g.Number).FirstOrDefault(),
            SymptomName = ar && w.Symptom!.NameAr != null ? w.Symptom.NameAr : w.Symptom!.Name, CauseName = ar && w.FailureCode!.NameAr != null ? w.FailureCode.NameAr : w.FailureCode!.Name,
            RemedyName = ar && w.Remedy!.NameAr != null ? w.Remedy.NameAr : w.Remedy!.Name, w.ChainageFromKm, w.ChainageToKm,
        }).ToPagedAsync(page, pageSize, ct, maxPageSize);
        var names = await LocationEndpoints.ResolvePathNamesAsync(db, paged.Items.Select(i => i.LocationPath), ct);
        var pageIds = paged.Items.Select(i => i.Id).ToList();
        var checks = settings.CodeCheckEnabled
            ? (await db.WorkOrderCodeChecks.AsNoTracking().Where(c => pageIds.Contains(c.WorkOrderId) && c.Status != CodeCheckStatus.Cleared).ToListAsync(ct)).ToDictionary(c => c.WorkOrderId)
            : [];
        return new PagedResult<WorkOrderListItem>(paged.Items.Select(w =>
        {
            var sla = SlaQueries.Work(settings, w.Priority, w.Status, w.StartBy, w.RespondedAt, w.DueAt, w.DueFromTarget, w.CompletedAt, now);
            return new WorkOrderListItem(w.Id, w.Number, w.Title, w.Type, w.Priority, w.Status, w.HoldReason,
                w.SiteId, w.SiteName, w.LocationId, w.LocationPath is null ? null : names(w.LocationPath), w.AssetId, w.AssetNumber, w.AssetName, w.TradeName,
                w.Assignees, w.DueDate, w.CreatedAt, w.CompletedAt, sla.Completion == SlaState.Late || sla.Response == SlaState.Late,
                w.DueAt, w.StartBy, w.RespondedAt, sla.Response, sla.Completion, w.TeamName, w.CancelReasonName, w.OnlyWhenStopped, w.GroupId, w.GroupNumber,
                w.SymptomName, w.CauseName, w.RemedyName, checks.GetValueOrDefault(w.Id)?.Status, checks.GetValueOrDefault(w.Id)?.Reasons,
                Chainage.ListText(w.ChainageFromKm, w.ChainageToKm));
        }).ToList(), paged.Total, paged.Page, paged.PageSize);
    }

    private static async Task<IQueryable<WorkOrder>> FilterAsync(CmmsDbContext db, WorkOrderFilter f, ITenantContext ctx, bool includeStatus, CancellationToken ct)
    {
        var q = db.WorkOrders.AsNoTracking();
        if (f.Search.Clean() is { } s) q = q.Where(w => w.Number.Contains(s) || w.Title.Contains(s) || w.TitleAr!.Contains(s) || w.Asset!.AssetNumber.Contains(s) || w.Asset.Name.Contains(s) || w.Asset.NameAr!.Contains(s));
        if (includeStatus && ParseEnums<WorkOrderStatus>(f.Status) is { Count: > 0 } st) q = q.Where(w => st.Contains(w.Status));
        if (f.ActiveOnly == true) q = q.Where(w => w.Status == WorkOrderStatus.Open || w.Status == WorkOrderStatus.InProgress || w.Status == WorkOrderStatus.OnHold);
        if (ParseEnums<WorkPriority>(f.Priority) is { Count: > 0 } pr) q = q.Where(w => pr.Contains(w.Priority));
        if (ParseEnums<WorkType>(f.Type) is { Count: > 0 } ty) q = q.Where(w => ty.Contains(w.Type));
        if (f.SiteId is not null) q = q.Where(w => w.SiteId == f.SiteId);
        if (f.LocationId is not null)
        {
            var path = await LocationEndpoints.PathOrNoneAsync(db, f.LocationId.Value, ct);
            q = q.Where(w => w.LocationId != null && db.Locations.Any(l => l.Id == w.LocationId && l.Path.StartsWith(path)));
        }
        if (f.AssetId is { } assetId)
        {
            // The asset and its components at every level (0.29.5), and the rounds they are in.
            var family = await AssetTree.WithComponentsAsync(db, assetId, ct);
            q = q.Where(w => (w.AssetId != null && family.Contains(w.AssetId.Value)) || w.Assets.Any(a => family.Contains(a.AssetId)));
        }
        if (f.AssetGroupId is { } grp) { var members = AssetGroupEndpoints.Members(db, grp); q = q.Where(w => (w.AssetId != null && members.Contains(w.AssetId.Value)) || w.Assets.Any(a => members.Contains(a.AssetId))); }
        if (f.TradeId is not null) q = q.Where(w => w.TradeId == f.TradeId);
        if (f.TeamId is not null) q = q.Where(w => w.TeamId == f.TeamId);
        if (f.CancelReasonId is not null) q = q.Where(w => w.CancelReasonId == f.CancelReasonId);
        if (f.GroupId is not null) q = q.Where(w => w.GroupId == f.GroupId);
        if (f.OnlyWhenStopped == true) q = q.Where(w => w.OnlyWhenStopped);
        if (f.CreatedFrom is { } cf) { var from = new DateTimeOffset(cf.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero); q = q.Where(w => w.CreatedAt >= from); }
        // Completion dates are the organization's local dates (0.29.1), as the dashboard's "Completed (30 days)" counts them.
        if (f.CompletedFrom is not null || f.CompletedTo is { } to0 && to0 < DateOnly.MaxValue)
        {
            var tz = Downtime.Zone((await SlaQueries.SettingsAsync(db, ct)).TimeZone);
            if (f.CompletedFrom is { } completedFrom) { var done = FourC.Cmms.Core.Assets.DowntimeMath.Midnight(completedFrom, tz); q = q.Where(w => w.CompletedAt >= done); }
            if (f.CompletedTo is { } completedTo && completedTo < DateOnly.MaxValue) { var before = FourC.Cmms.Core.Assets.DowntimeMath.Midnight(completedTo.AddDays(1), tz); q = q.Where(w => w.CompletedAt < before); }
        }
        if (f.SymptomId is { Length: > 0 } sy) q = sy == "none" ? q.Where(w => w.SymptomId == null) : Guid.TryParse(sy, out var syId) ? q.Where(w => w.SymptomId == syId) : q;
        if (f.CauseId is { Length: > 0 } ca) q = ca == "none" ? q.Where(w => w.FailureCodeId == null) : Guid.TryParse(ca, out var caId) ? q.Where(w => w.FailureCodeId == caId) : q;
        if (f.InFailureTree == true) q = ReportEndpoints.InFailureTree(q);
        if (f.CodeCheck?.ToLowerInvariant() is { Length: > 0 } cc)
        {
            // Only finished work is on the list: a job reopened and then cancelled keeps its row but is no longer one to check (0.31.0).
            var checks = (await SlaQueries.SettingsAsync(db, ct)).CodeCheckEnabled ? db.WorkOrderCodeChecks.AsNoTracking() : db.WorkOrderCodeChecks.Where(_ => false);
            q = q.Where(w => w.Status == WorkOrderStatus.Completed || w.Status == WorkOrderStatus.Closed);
            q = cc switch
            {
                "flagged" => q.Where(w => checks.Any(c => c.WorkOrderId == w.Id && c.Status == CodeCheckStatus.Flagged)),
                "reviewed" => q.Where(w => checks.Any(c => c.WorkOrderId == w.Id && (c.Status == CodeCheckStatus.Confirmed || c.Status == CodeCheckStatus.Changed))),
                "any" => q.Where(w => checks.Any(c => c.WorkOrderId == w.Id && c.Status != CodeCheckStatus.Cleared)),
                _ => q.Where(_ => false), // an unknown value matches nothing, as a switched-off check does
            };
        }
        if (f.RemedyId is { Length: > 0 } re) q = re == "none" ? q.Where(w => w.RemedyId == null) : Guid.TryParse(re, out var reId) ? q.Where(w => w.RemedyId == reId) : q;
        if (f.CreatedTo is { } ctd && ctd < DateOnly.MaxValue) { var before = new DateTimeOffset(ctd.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero); q = q.Where(w => w.CreatedAt < before); }
        if (f.DueFrom is { } df) q = q.Where(w => w.DueDate >= df);
        if (f.DueTo is { } dt) q = q.Where(w => w.DueDate <= dt);
        q = f.Source?.ToLowerInvariant() switch
        {
            "pm" => q.Where(w => w.PmScheduleId != null),
            "request" => q.Where(w => w.WorkRequestId != null),
            "direct" => q.Where(w => w.PmScheduleId == null && w.WorkRequestId == null),
            _ => q,
        };
        if (f.AssigneeId is not null) q = q.Where(w => w.Assignees.Any(a => a.EmployeeId == f.AssigneeId));
        if (f.Unassigned == true) q = q.Where(w => !w.Assignees.Any());
        if (f.Mine == true)
        {
            var me = await db.Employees.Where(e => e.UserId == ctx.UserId).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
            q = q.Where(w => me != null && w.Assignees.Any(a => a.EmployeeId == me));
        }
        if (f.Late == true || f.Overdue == true) q = SlaQueries.LateWork(q, DateTimeOffset.UtcNow);
        if (f.ResponseLate == true) q = SlaQueries.LateResponse(q, DateTimeOffset.UtcNow);
        if (f.DueSoon == true)
        {
            var soon = await SlaQueries.DueSoonIdsAsync(q, await SlaQueries.SettingsAsync(db, ct), DateTimeOffset.UtcNow, ct);
            q = q.Where(w => soon.Contains(w.Id));
        }
        return q;
    }

    /// <summary>The work order's first action (a tick or hours) is its response: the earliest one counts.</summary>
    internal static async Task MarkRespondedAsync(CmmsDbContext db, Guid workOrderId, DateTimeOffset? at, CancellationToken ct)
    {
        var w = await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == workOrderId, ct);
        if (w is not null) w.RespondedAt ??= at ?? DateTimeOffset.UtcNow;
    }

    /// <summary>"Start work automatically" setting: an Open work order moves to In progress when work is first recorded on it.</summary>
    private static async Task AutoStartAsync(CmmsDbContext db, ITenantContext ctx, Guid workOrderId, string reason, CancellationToken ct, DateTimeOffset? at = null)
    {
        var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
        if (!settings.AutoStartWork) return;
        var now = DateTimeOffset.UtcNow;
        var started = at ?? now; // work recorded offline started when it was done
        // Not before the safety steps are answered (0.13.0), nor before the permits are issued and the locks on and checked at that time (0.40.0);
        // the work just stays open. The rows are read whatever the caller's scope (B5); the steps are tracked, so the one just answered counts.
        var rows = await SafetyRows.LoadAsync(db, db.CurrentTenantId!.Value, workOrderId, ct, gateOnly: true);
        if (StepRules.SafetyBlock(rows.Steps, null, forStart: true) is not null || PermitGate.StartBlock(rows.Requirements, rows.Permits, rows.Isolations, started) is not null) return;
        // One guarded update, so two steps ticked at the same moment start the work once instead of clashing on the row version.
        var moved = await db.WorkOrders.Where(x => x.Id == workOrderId && x.Status == WorkOrderStatus.Open).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Status, WorkOrderStatus.InProgress)
            .SetProperty(x => x.StartedAt, x => x.StartedAt ?? started)
            .SetProperty(x => x.RespondedAt, x => x.RespondedAt ?? started)
            .SetProperty(x => x.UpdatedAt, now).SetProperty(x => x.UpdatedById, ctx.UserId), ct);
        if (moved > 0)
        {
            // The guarded update skips the save pipeline: the status change is logged by hand (0.25.0).
            // Saved with the caller's own change (the labour line or the step), not before it.
            FourC.Cmms.Core.Auditing.AuditLog.Event(db, "WorkOrder", workOrderId, "Updated",
                new Dictionary<string, object?> { ["Status"] = new { from = nameof(WorkOrderStatus.Open), to = nameof(WorkOrderStatus.InProgress) }, ["Reason"] = new { to = reason } });
        }
        // A copy of the work order this request already loaded is now out of date (status, row version): refresh it.
        if (db.ChangeTracker.Entries<WorkOrder>().FirstOrDefault(e => e.Entity.Id == workOrderId) is { } loaded) await loaded.ReloadAsync(ct);
        if (moved == 0) return;
        db.WorkOrderStatusChanges.Add(new WorkOrderStatusChange
        {
            WorkOrderId = workOrderId, FromStatus = WorkOrderStatus.Open, ToStatus = WorkOrderStatus.InProgress, Note = reason, ChangedAt = now,
            ChangedById = ctx.UserId, ChangedByName = ctx.UserName,
        });
    }

    /// <param name="currentTeamId">The team the work already has (it may have been made inactive since).</param>
    /// <param name="before">The place the work already has (an edit, or approving a request): "asset at the location or below" is checked only when it changed.</param>
    /// <param name="spotBefore">The spot, chainage and asset the work already has (an edit): with <c>ManagesSpot</c>, only what changed is checked (D7).</param>
    public static async Task<Validator> ValidateAsync(WorkOrderInput i, CmmsDbContext db, CancellationToken ct, Guid? currentTeamId = null, Places.Place? before = null,
        WorkSpot? spotBefore = null)
    {
        // The due time's day in the organization's time zone (01:00 in Cairo is still the same local day).
        var dueDay = i.DueAt is { } da ? Sla.LocalDay(da, Sla.Zone((await SlaQueries.SettingsAsync(db, ct)).TimeZone)) : i.DueDate;
        var v = new Validator().Required("title", i.Title, "Title", 300).MaxLength("titleAr", i.TitleAr, "Title (Arabic)", 300)
            .MaxLength("safetyNotes", i.SafetyNotes, "Safety notes", 4000).MaxLength("safetyNotesAr", i.SafetyNotesAr, "Safety notes (Arabic)", 4000)
            .When(!Enum.IsDefined(i.Type), "type", "Choose a work type.").When(!Enum.IsDefined(i.Priority), "priority", "Choose a priority.")
            .When(i.EstimatedHours < 0, "estimatedHours", "Estimate cannot be negative.")
            .When(i.PlannedStart is { } ps && dueDay is { } dd && dd < ps, "dueDate", "Due date cannot be before the planned start.");
        if (!await db.Sites.AnyAsync(s => s.Id == i.SiteId, ct)) v.Add("siteId", "Choose a site.");
        Access.RequireLocation(db, v, i.LocationId, i.AssetId);
        await Places.CheckAsync(db, v, new Places.Place(i.SiteId, i.LocationId, i.AssetId), before, ct);
        if (i.TradeId is not null && !await db.Trades.AnyAsync(t => t.Id == i.TradeId, ct)) v.Add("tradeId", "Unknown trade.");
        await TeamEndpoints.CheckForWorkAsync(db, v, i.TeamId, i.SiteId, currentTeamId, ct);
        if (AccessWindows.Problem(i.AccessWindows) is { } windows) v.Add("accessWindows", windows);
        var who = (i.AssigneeIds ?? []).Distinct().ToList();
        if (who.Count > 0 && await db.Employees.CountAsync(e => who.Contains(e.Id), ct) != who.Count) v.Add("assigneeIds", "Unknown person.");
        if (i.TemplateId is { } tpl && !await db.PmTasks.AnyAsync(t => t.Id == tpl, ct)) v.Add("templateId", "Unknown work template.");
        if (i.CostCentreId is { } cc && !await db.CostCentres.AnyAsync(c => c.Id == cc, ct)) v.Add("costCentreId", "Choose an active cost centre.");
        if (i.ManagesSpot == true) await SpotRulesAsync(db, v, new WorkSpot(i.Latitude, i.Longitude, i.ChainageFromKm, i.ChainageToKm, i.AssetId), spotBefore, ct);
        return v;
    }

    /// <summary>
    /// 0.42.0 (D7): a job's spot and chainage, for work orders and requests sent with <c>ManagesSpot</c>. The spot is checked when it changed
    /// (both halves or neither, ranges, 0, 0); the chainage when it or the asset changed, against the asset's start and end (only on a linear
    /// asset, From with To, inside the range, To after From). <paramref name="before"/> is null for a new record. The asset is read only when
    /// there is chainage to check.
    /// </summary>
    internal static async Task SpotRulesAsync(CmmsDbContext db, Validator v, WorkSpot sent, WorkSpot? before, CancellationToken ct)
    {
        if (Geo.Changed(before?.Latitude, before?.Longitude, sent.Latitude, sent.Longitude))
            foreach (var (field, message) in Geo.Problems(sent.Latitude, sent.Longitude)) v.Add(field, message);
        if (sent.FromKm is null && sent.ToKm is null) return;
        if (Chainage.Round3(sent.FromKm) == before?.FromKm && Chainage.Round3(sent.ToKm) == before?.ToKm && sent.AssetId == before?.AssetId) return;
        var ends = sent.AssetId is { } assetId
            ? await db.Assets.AsNoTracking().Where(a => a.Id == assetId).Select(a => new { a.StartChainageKm, a.EndChainageKm }).FirstOrDefaultAsync(ct)
            : null;
        foreach (var (field, message) in Chainage.WorkProblems(sent.FromKm, sent.ToKm, ends?.StartChainageKm, ends?.EndChainageKm)) v.Add(field, message);
    }

    public static async Task<WorkOrder> CreateAsync(CmmsDbContext db, ITenantContext ctx, WorkOrderInput input, Guid? requestId, CancellationToken ct,
        Action<WorkOrder>? configure = null, string? note = null, EmailOutbox? mail = null, bool applyTargets = true, DateTimeOffset? raisedAt = null,
        IReadOnlyList<PmTaskStep>? typedSteps = null, Action<SafetyCopyResult>? onSafetyCopy = null, CheckMode check = CheckMode.Background,
        Action<QualificationOutcome>? onQualifications = null)
    {
        var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
        var (sequence, prefix) = Numbering.For(settings, await db.Sites.AllSites().AsNoTracking().FirstOrDefaultAsync(s => s.Id == input.SiteId, ct), NumberKind.WorkOrder);
        var number = await Numbering.NextAsync(db, sequence, prefix, 5,
            n => db.WorkOrders.AllSites().AnyAsync(w => w.Number == n, ct), p => db.WorkOrders.AllSites().Where(w => w.Number.StartsWith(p)).Select(w => w.Number).ToListAsync(ct), ct);
        var w = new WorkOrder { Number = number, Title = input.Title.Trim(), SiteId = input.SiteId, WorkRequestId = requestId, SymptomId = input.SymptomId };
        // Default the location from the asset when only the asset was chosen.
        if (input.AssetId is not null && input.LocationId is null)
            input = input with { LocationId = await db.Assets.Where(a => a.Id == input.AssetId).Select(a => a.LocationId).FirstOrDefaultAsync(ct) };
        Apply(w, input);
        // "Only while stopped" comes from the asset unless the form says otherwise (a request's or PM's own flag is set by the caller).
        if (input.OnlyWhenStopped is null && w.AssetId is { } stopAsset)
            w.OnlyWhenStopped = await db.Assets.AllSites().Where(a => a.Id == stopAsset).Select(a => a.OnlyWhenStopped).FirstOrDefaultAsync(ct);
        // The cost centre (0.20.0): the one given (the form's, a request's or PM's), else the one in force for the asset, else the location.
        w.CostCentreId = input.CostCentreId ?? await CostCentreQueries.InForceAsync(db, w.AssetId, w.LocationId, ct);
        Deadlines.OnCreate(w, input.DueAt, input.DueDate, settings, raisedAt ?? DateTimeOffset.UtcNow, requestId is not null, applyTargets);
        SyncAssignees(w, input.AssigneeIds);
        // From a work template (0.12.0): linked (its documents show on the work order), its parts planned, its recipients told.
        var template = input.TemplateId is { } tid ? await db.PmTasks.AsNoTracking().Include(t => t.Steps).Include(t => t.Parts).FirstOrDefaultAsync(t => t.Id == tid, ct) : null;
        if (template is not null)
        {
            w.PmTaskId = template.Id;
            w.RecipientIds = [.. template.RecipientIds];
            // Its qualification list (0.41.0), a copy: editing the template later doesn't change this work (C6).
            w.QualificationIds = QualificationCheck.Union([template.QualificationIds]);
            // Both texts from the template (0.28.0) unless the form sent its own.
            if (input.TitleAr is null) w.TitleAr = template.TitleAr ?? template.NameAr;
            if (input.SafetyNotes is null && input.SafetyNotesAr is null) { w.SafetyNotes = template.SafetyNotes; w.SafetyNotesAr = template.SafetyNotesAr; }
            // Typed steps (0.13.0): the template's own, or the form's texts matched to them.
            typedSteps ??= input.Tasks is null ? template.Steps.OrderBy(x => x.Sequence).ToList() : StepCopy.Match(input.Tasks.Select(x => x.Clean()).OfType<string>(), template.Steps);
            foreach (var tp in template.Parts)
                db.WorkOrderParts.Add(new WorkOrderPart { WorkOrderId = w.Id, PartId = tp.PartId, Quantity = tp.Quantity, StoreId = await Planning.DefaultStoreAsync(db, tp.PartId, w.SiteId, ct) });
            // Its tools (0.41.0), stores picked for the site; no query beyond one a context when no template has tools.
            foreach (var tool in await ToolPlan.FromTemplatesAsync(db, [template.Id], w.SiteId, ct)) { tool.WorkOrderId = w.Id; db.WorkOrderTools.Add(tool); }
        }
        // A duplicate (0.28.0): the page sends the steps as texts; each one equal to a step of the source keeps that step's Arabic text.
        if (template is null && typedSteps is null && input.CopyPlanFromId is { } copyFrom && input.Tasks is { Count: > 0 })
        {
            var sourceSteps = await db.WorkOrderTasks.AsNoTracking().Where(t => t.WorkOrderId == copyFrom).OrderBy(t => t.Sequence)
                .Select(t => new PmTaskStep { Description = t.Description, DescriptionAr = t.DescriptionAr }).ToListAsync(ct);
            typedSteps = StepCopy.Match(input.Tasks.Select(x => x.Clean()).OfType<string>(), sourceSteps);
        }
        configure?.Invoke(w);
        db.WorkOrders.Add(w);
        var seq = db.ChangeTracker.Entries<WorkOrderTask>().Where(e => e.State == EntityState.Added && e.Entity.WorkOrderId == w.Id).Select(e => e.Entity.Sequence).DefaultIfEmpty(0).Max();
        foreach (var st in typedSteps ?? (input.Tasks ?? []).Select(x => x.Clean()).OfType<string>().Select(x => new PmTaskStep { Description = x }).ToList())
            db.WorkOrderTasks.Add(StepCopy.ToWorkOrder(st, w.Id, ++seq, null));
        // The template's and the asset's safety plans (0.40.0): hazards as safety steps, permit types, isolation points. Read after configure, which
        // sets a PM work order's template. A caller that answers someone (the form, the phone) is told how many points were left out (B6); a work
        // order made in the background says so in its creation note.
        var safety = await SafetyPlans.CopyAsync(db, w, onlyMissing: false, ct);
        onSafetyCopy?.Invoke(safety);
        var created = note ?? (requestId is null ? null : "Created from work request");
        if (onSafetyCopy is null && safety.SkippedOffSite > 0)
            created = created is null ? string.Format(PermitGate.Skipped, safety.SkippedOffSite) : string.Format(PermitGate.SkippedAfterNote, created, safety.SkippedOffSite);
        // The qualifications its permit types need (0.41.0, B1), judged on the job day for the assignees, after the safety copy (whose permit types
        // are passed on, so no change tracker is read). Made in person: someone without one refuses the whole create (nothing saved or queued; the
        // caller answers 400). In the background: they are left off, the creation note says why, and the messages below don't reach them.
        var day = QualificationRules.JobDay(w.PlannedStart, w.DueDate, OrganizationTime.Today(DateTimeOffset.UtcNow, settings.TimeZone));
        var qualified = await QualificationCheck.AtCreationAsync(db, w, safety.TypeIds, day, check, onQualifications is not null, ct);
        foreach (var off in w.Assignees.Where(a => qualified.LeftOff.Contains(a.EmployeeId)).ToList()) { w.Assignees.Remove(off); db.Remove(off); }
        created = QualificationCheck.CreationNote(created, qualified.NoteItems);
        onQualifications?.Invoke(qualified.Outcome);
        // The "New job" and "team given" messages, after the check: to the people on the work, never to someone it left off.
        if (mail is not null) { await mail.WorkOrderCreatedAsync(db, ctx, w, ct); await mail.TeamGivenAsync(db, ctx, w, ct, qualified.LeftOff); }
        // Checklists on the asset or its category (0.12.0), after the work order's own steps.
        await AssetChecklists.AppendAsync(db, w, w.Assets.Count > 0 ? w.Assets.OrderBy(a => a.Sequence).Select(a => a.AssetId).ToList() : w.AssetId is { } onAsset ? [onAsset] : [], ct);
        await Checklists.ResolveMetersAsync(db, w, ct);
        db.WorkOrderStatusChanges.Add(new WorkOrderStatusChange { WorkOrderId = w.Id, ToStatus = WorkOrderStatus.Open, ChangedAt = DateTimeOffset.UtcNow,
            ChangedById = ctx.UserId, ChangedByName = ctx.UserName, Note = created });
        await db.SaveChangesAsync(ct);
        return w;
    }

    /// <summary>
    /// The edit asks for another deadline: a due time a minute or more away from the current one (the page sends the loaded time,
    /// to the second), else a different due day, else none at all where there is one (back to the priority's target).
    /// </summary>
    private static bool DueChanges(WorkOrder w, WorkOrderInput i) =>
        i.DueAt is { } at ? w.DueAt is not { } current || Math.Abs((at - current).TotalSeconds) >= 60
        : i.DueDate is { } day ? day != w.DueDate
        : w.DueAt is not null || w.DueDate is not null;

    private static void Apply(WorkOrder w, WorkOrderInput i)
    {
        var assetBefore = w.AssetId;
        w.Title = i.Title.Trim();
        if (i.TitleAr is not null) w.TitleAr = i.TitleAr.Clean();
        if (i.SafetyNotes is not null) w.SafetyNotes = i.SafetyNotes.Clean();
        if (i.SafetyNotesAr is not null) w.SafetyNotesAr = i.SafetyNotesAr.Clean();
        w.Description = i.Description.Clean(); w.Type = i.Type; w.Priority = i.Priority; w.SiteId = i.SiteId; w.LocationId = i.LocationId;
        w.AssetId = i.AssetId; w.TradeId = i.TradeId; w.TeamId = i.TeamId; w.PlannedStart = i.PlannedStart; w.EstimatedHours = i.EstimatedHours; // deadlines: Deadlines
        w.RequestedBy = i.RequestedBy.Clean() is { } rb && rb.Length > 200 ? rb[..200] : i.RequestedBy.Clean();
        // Left out (older pages, the phone): unchanged.
        if (i.AccessWindows is not null) w.AccessWindows = AccessWindows.Clean(i.AccessWindows);
        if (i.OnlyWhenStopped is { } stopped) w.OnlyWhenStopped = stopped;
        if (i.ManagesContract == true) w.ContractId = i.ContractId; // pages from before contracts (0.17.0) leave it as it is
        if (i.ManagesCostCentre == true) w.CostCentreId = i.CostCentreId; // likewise before cost centres (0.20.0)
        if (i.ManagesSpot == true) // likewise before maps (0.42.0); chainage kept to 3 decimals (D6)
        {
            w.Latitude = i.Latitude; w.Longitude = i.Longitude;
            w.ChainageFromKm = Chainage.Round3(i.ChainageFromKm); w.ChainageToKm = Chainage.Round3(i.ChainageToKm);
        }
        else if (w.AssetId != assetBefore) { w.ChainageFromKm = null; w.ChainageToKm = null; } // the old asset's km mean nothing on another (final review M-d)
    }

    /// <summary>
    /// The check of an edit (0.41.0), before anything changes: the people it adds, on the job day the edit gives the work (its new planned start,
    /// else the due day <see cref="Deadlines.OnUpdate"/> will set, else today); every assignee when that day isn't the one the work has now. People
    /// already on the work are never checked again by other edits. Nobody to check or nothing set up: one question at most, and nothing else.
    /// </summary>
    private static async Task<CheckResult> EditCheckAsync(CmmsDbContext db, WorkOrder w, WorkOrderInput input, TenantSettings settings, DateTimeOffset raisedAt,
        CancellationToken ct)
    {
        var after = (input.AssigneeIds ?? []).Distinct().ToList();
        if (after.Count == 0 || !await QualificationCheck.AnySetUpAsync(db, ct)) return CheckResult.None;
        var today = OrganizationTime.Today(DateTimeOffset.UtcNow, settings.TimeZone);
        var dayNow = QualificationRules.JobDay(w.PlannedStart, w.DueDate, today);
        var day = QualificationRules.JobDay(input.PlannedStart, Deadlines.DueDayAfter(w, input.DueAt, input.DueDate, input.Priority, settings, raisedAt), today);
        var current = w.Assignees.Select(a => a.EmployeeId).ToHashSet();
        return await QualificationCheck.ForWorkOrderAsync(db, w, day == dayNow ? after.Where(e => !current.Contains(e)).ToList() : after, day, ct);
    }

    private static void SyncAssignees(WorkOrder w, List<Guid>? ids)
    {
        var want = (ids ?? []).Distinct().ToHashSet();
        w.Assignees.RemoveAll(a => !want.Contains(a.EmployeeId));
        foreach (var id in want.Where(id => w.Assignees.All(a => a.EmployeeId != id))) w.Assignees.Add(new WorkOrderAssignee { WorkOrderId = w.Id, EmployeeId = id });
    }

    /// <summary>Logs labour on a work order at the employee's current rates (snapshotted); logging labour starts open work.</summary>
    internal static async Task<(Validator V, WorkOrderLabor? Labor)> AddLaborAsync(CmmsDbContext db, ITenantContext ctx, Guid workOrderId, LaborInput input, CancellationToken ct,
        DateTimeOffset? at = null)
    {
        var (v, emp) = await ValidateLaborAsync(input, db, ct);
        if (!v.IsValid) return (v, null);
        var l = new WorkOrderLabor { WorkOrderId = workOrderId, EmployeeId = emp!.Id, WorkDate = input.WorkDate, Hours = input.Hours, OvertimeHours = input.OvertimeHours,
            Rate = emp.HourlyRate ?? 0, OvertimeRate = emp.OvertimeRate ?? emp.HourlyRate ?? 0, Notes = input.Notes.Clean() };
        db.WorkOrderLabor.Add(l);
        await LaborLoggedAsync(db, ctx, workOrderId, ct, at);
        return (v, l);
    }

    /// <summary>
    /// Hours were logged on the work order: open work starts automatically and it counts as the response. Run for every labour entry (crew hours run it
    /// once a row); only the first changes the work order, as the start and the response are each set once.
    /// </summary>
    internal static async Task LaborLoggedAsync(CmmsDbContext db, ITenantContext ctx, Guid workOrderId, CancellationToken ct, DateTimeOffset? at = null)
    {
        await AutoStartAsync(db, ctx, workOrderId, "Started automatically: labour logged", ct, at);
        await MarkRespondedAsync(db, workOrderId, at, ct);
    }

    internal static Validator AddComment(CmmsDbContext db, ITenantContext ctx, Guid workOrderId, string? body, DateTimeOffset at)
    {
        var v = new Validator().Required("body", body, "Comment", 4000);
        if (v.IsValid) db.WorkOrderComments.Add(new WorkOrderComment { WorkOrderId = workOrderId, Body = body!.Trim(), UserId = ctx.UserId, UserName = ctx.UserName, CreatedAt = at });
        return v;
    }

    /// <summary>
    /// Applies a tick, reading or remarks to a checklist step (the office page and the technician app's queued changes),
    /// recording who changed it and when; ticking a step starts open work.
    /// </summary>
    /// <summary>A checklist step was answered: the work may start automatically, and it counts as the response.</summary>
    internal static async Task StepDoneAsync(CmmsDbContext db, ITenantContext ctx, Guid workOrderId, DateTimeOffset at, CancellationToken ct)
    {
        await AutoStartAsync(db, ctx, workOrderId, "Started automatically: checklist step done", ct, at);
        await MarkRespondedAsync(db, workOrderId, at, ct);
    }

    internal static async Task RequireOpenAsync(CmmsDbContext db, Guid id, CancellationToken ct)
    {
        var status = await db.WorkOrders.Where(w => w.Id == id).Select(w => (WorkOrderStatus?)w.Status).FirstOrDefaultAsync(ct)
                     ?? throw new BadHttpRequestException("Work order not found.", 404);
        if (status is WorkOrderStatus.Closed or WorkOrderStatus.Cancelled) throw new DomainException("This work order is closed. Reopen it to make changes.");
    }

    internal static async Task<(Validator, FourC.Cmms.Core.People.Employee?)> ValidateLaborAsync(LaborInput i, CmmsDbContext db, CancellationToken ct)
    {
        var v = new Validator().When(i.Hours < 0 || i.OvertimeHours < 0, "hours", "Hours cannot be negative.")
            .When(i.Hours + i.OvertimeHours <= 0, "hours", "Enter the hours worked.").When(i.Hours + i.OvertimeHours > 24, "hours", "More than 24 hours in one entry.")
            .When(i.WorkDate > Today.AddDays(1), "workDate", "Work date cannot be in the future.").MaxLength("notes", i.Notes, "Notes", 2000);
        var emp = await db.Employees.FirstOrDefaultAsync(e => e.Id == i.EmployeeId, ct);
        if (emp is null) v.Add("employeeId", "Choose who did the work.");
        return (v, emp);
    }

    private static Validator ValidateCost(CostInput i) => new Validator().Required("description", i.Description, "Description", 500)
        .MaxLength("vendor", i.Vendor, "Vendor", 200).MaxLength("reference", i.Reference, "Reference", 100).When(i.Quantity <= 0, "quantity", "Quantity must be positive.").When(i.UnitCost < 0, "unitCost", "Cost cannot be negative.");

    /// <summary>A text cut to the column's length (step texts are cut, as the main text is).</summary>
    private static string? Cut(string? s, int max) => s is { } x && x.Length > max ? x[..max] : s;
}
