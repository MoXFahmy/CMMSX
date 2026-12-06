using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FourC.Cmms.Api.Features.Specifications;
using FourC.Cmms.Api.Features.Tools;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Work;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The technician view's server side: what a phone keeps (my jobs; the assets, locations and meters of my sites) and,
/// in <c>TechActions</c>, the queued changes it sends back.
/// </summary>
public static partial class TechEndpoints
{
    private static readonly WorkOrderStatus[] Open = [WorkOrderStatus.Open, WorkOrderStatus.InProgress, WorkOrderStatus.OnHold];
    private const int MaxJobs = 300;
    /// <summary>Serial units in store the phone keeps (0.24.0): the newest, for fitting offline; older ones are found on the web.</summary>
    private const int MaxSpareUnits = 500;
    private const int CommentsPerJob = 20;

    internal sealed record Me(Guid EmployeeId, List<Guid> SiteIds);
    public sealed record PushTokenInput(string? Token);

    internal static async Task<Me?> EmployeeAsync(CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        await db.Employees.AsNoTracking().Where(e => e.UserId == ctx.UserId && e.IsActive).Select(e => new Me(e.Id, e.SiteIds)).FirstOrDefaultAsync(ct);

    internal static IResult NotLinked() =>
        Results.Problem(title: Translator.T("Your account isn't linked to an employee. Ask an administrator to link it under People."), statusCode: 404);

    /// <summary>My open jobs as the phone keeps them: assigned to me or given to a team I'm in (0.9.0), the earliest due first, at most 300.</summary>
    internal static IQueryable<WorkOrder> MyJobs(CmmsDbContext db, Guid employeeId, IReadOnlyCollection<Guid> teamIds) =>
        db.WorkOrders.AsNoTracking().Where(w => Open.Contains(w.Status)
                && (w.Assignees.Any(a => a.EmployeeId == employeeId) || (w.TeamId != null && teamIds.Contains(w.TeamId.Value))))
            .OrderBy(w => w.DueDate == null).ThenBy(w => w.DueDate).ThenBy(w => w.Number).Take(MaxJobs);

    public static void MapTechEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/tech").WithTags("Technician app");

        // My open jobs. Answers 304 when the phone already has this version (it asks every 15 minutes).
        g.MapGet("/bundle", async (HttpContext http, CmmsDbContext db, ITenantContext ctx, PermissionService perms, IOptions<JsonOptions> json, Ai.IAiClient ai, Ai.AiService aiService, CancellationToken ct) =>
        {
            var ar = Bilingual.Arabic; // texts in the phone's language (0.28.0)
            var me = await EmployeeAsync(db, ctx, ct);
            if (me is null) return NotLinked();
            await SyncHealth.TouchAsync(http, db, DateTimeOffset.UtcNow, ct); // when this phone last synced, its versions and waiting count (0.42.0)
            // Mine: assigned to me, or given to a team I'm in (0.9.0).
            var myTeams = await TeamEndpoints.TeamsOfAsync(db, me.EmployeeId, ct);
            var jobs = await MyJobs(db, me.EmployeeId, myTeams)
                .Select(w => new
                {
                    w.Id, w.Number, Title = ar && w.TitleAr != null ? w.TitleAr : w.Title, w.Description,
                    // Safety notes are never hidden (0.29.2): the phone's language when it has text, else the other one (blank counts as missing).
                    SafetyNotes = ar
                        ? (w.SafetyNotesAr != null && w.SafetyNotesAr.Trim() != "" ? w.SafetyNotesAr : w.SafetyNotes != null && w.SafetyNotes.Trim() != "" ? w.SafetyNotes : null)
                        : (w.SafetyNotes != null && w.SafetyNotes.Trim() != "" ? w.SafetyNotes : w.SafetyNotesAr != null && w.SafetyNotesAr.Trim() != "" ? w.SafetyNotesAr : null), w.Type, w.Priority, w.Status, w.HoldReason, w.DueDate, w.DueAt, w.PlannedStart, w.SiteId,
                    TeamName = w.Team == null ? null : w.Team.Name,
                    Asset = w.Asset == null ? null : new { w.Asset.Id, w.Asset.AssetNumber, Name = ar && w.Asset.NameAr != null ? w.Asset.NameAr : w.Asset.Name,
                        NotesToTechnician = ar && w.Asset.NotesToTechnicianAr != null ? w.Asset.NotesToTechnicianAr : w.Asset.NotesToTechnician,
                        DownSince = db.DowntimeEvents.Where(e => e.AssetId == w.AssetId && e.EndedAt == null).Select(e => (DateTimeOffset?)e.StartedAt).FirstOrDefault() },
                    // The job's own stop: completing it ends the stop and fills the downtime from it.
                    Downtime = db.DowntimeEvents.Where(e => e.Id == w.DowntimeEventId).Select(e => new { e.StartedAt, e.EndedAt }).FirstOrDefault(),
                    w.LocationId, LocationPath = w.Location == null ? null : w.Location.Path, LocationNotes = w.Location == null ? null : ar && w.Location.NotesToTechnicianAr != null ? w.Location.NotesToTechnicianAr : w.Location.NotesToTechnician,
                    w.AccessWindows, w.OnlyWhenStopped, w.GroupId, w.PartsReadyAt, w.PmTaskId, w.SymptomId, w.FailureCodeId, w.RemedyId,
                    // Where the job sits for its code history (0.31.0): as the code-history endpoint reads it.
                    w.AssetId, HistoryCategoryId = w.Asset != null ? w.Asset.CategoryId : null,
                    HistoryMaker = w.Asset != null ? w.Asset.Manufacturer : null, HistoryModel = w.Asset != null ? w.Asset.Model : null,
                }).ToListAsync(ct);
            var ids = jobs.Select(j => j.Id).ToList();
            // The jobs' groups and their comments (0.12.0).
            var groupIds = jobs.Where(j => j.GroupId != null).Select(j => j.GroupId!.Value).Distinct().ToList();
            var groups = groupIds.Count == 0 ? [] : await db.WorkOrderGroups.AllSites().AsNoTracking().Where(g => groupIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => new { g.Number }, ct);
            var groupComments = (groupIds.Count == 0 ? [] : await db.WorkOrderGroupComments.IgnoreQueryFilters().AsNoTracking()
                    .Where(c => groupIds.Contains(c.GroupId) && c.TenantId == db.CurrentTenantId).OrderByDescending(c => c.CreatedAt).Take(200)
                    .Select(c => new { c.GroupId, c.Body, c.UserName, c.CreatedAt }).ToListAsync(ct))
                .ToLookup(c => c.GroupId, c => new { c.Body, c.UserName, c.CreatedAt });
            var names = await LocationNamesAsync(db, jobs.Where(j => j.LocationPath != null).SelectMany(j => LocationEndpoints.PathIds(j.LocationPath!)).Distinct().ToList(), ct);
            var tasks = (await db.WorkOrderTasks.AsNoTracking().Where(t => ids.Contains(t.WorkOrderId)).OrderBy(t => t.Sequence)
                .Select(t => new { t.WorkOrderId, t.Id, t.Sequence, Description = ar && t.DescriptionAr != null ? t.DescriptionAr : t.Description, t.IsDone, t.Reading, t.Remarks, t.AssetId, t.UpdatedAt, t.UpdatedByName,
                    t.Type, t.Unit, t.Decimals, t.MeasurementPointId, t.MeterId, t.PhotoRequired, t.BeforeStart, t.Answer, t.Value, t.TextValue, t.Level,
                    FollowUpNumber = db.WorkOrders.Where(w => w.Id == t.FollowUpWorkOrderId).Select(w => w.Number).FirstOrDefault()
                        ?? db.WorkRequests.Where(r => r.Id == t.FollowUpRequestId).Select(r => r.Number).FirstOrDefault() }).ToListAsync(ct))
                .ToLookup(t => t.WorkOrderId);
            var round = (await db.WorkOrderAssets.AsNoTracking().Where(a => ids.Contains(a.WorkOrderId) && a.Asset != null).OrderBy(a => a.Sequence)
                .Select(a => new { a.WorkOrderId, a.Asset!.Id, a.Asset.AssetNumber, Name = ar && a.Asset.NameAr != null ? a.Asset.NameAr : a.Asset.Name }).ToListAsync(ct)).ToLookup(a => a.WorkOrderId);
            // Serial units fitted to the jobs' assets (0.24.0), for Remove on the phone.
            var jobAssets = jobs.Where(j => j.Asset != null).Select(j => j.Asset!.Id).Concat(round.SelectMany(r => r.Select(a => a.Id))).Distinct().ToList();
            var fittedUnits = await db.Assets.AllSites().AsNoTracking()
                .Where(a => a.PartId != null && a.ParentAssetId != null && jobAssets.Contains(a.ParentAssetId.Value) && a.Status != FourC.Cmms.Core.Assets.AssetStatus.Disposed
                            && a.Status != FourC.Cmms.Core.Assets.AssetStatus.UnderRepair)
                .OrderBy(a => a.AssetNumber).Select(a => new
                {
                    a.Id, a.AssetNumber, a.SerialNumber, a.PartId, PartName = db.Parts.Where(p => p.Id == a.PartId).Select(p => ar && p.NameAr != null ? p.NameAr : p.Name).FirstOrDefault(), FittedToId = a.ParentAssetId!.Value,
                }).ToListAsync(ct);
            var parts = (await db.WorkOrderParts.AsNoTracking().Where(p => ids.Contains(p.WorkOrderId)).OrderBy(p => p.Part!.PartNumber)
                .Select(p => new { p.WorkOrderId, p.Part!.PartNumber, PartName = ar && p.Part.NameAr != null ? p.Part.NameAr : p.Part.Name, p.Part.UnitOfMeasure, p.Quantity, StoreCode = p.Store != null ? p.Store.Code : null })
                .ToListAsync(ct)).ToLookup(p => p.WorkOrderId);
            var files = (await db.Attachments.AsNoTracking().Where(a => a.EntityType == "WorkOrder" && ids.Contains(a.EntityId)).OrderBy(a => a.CreatedAt)
                .Select(a => new { a.EntityId, a.Id, a.FileName, a.ContentType, a.IsSignature, a.SignedBy, a.WorkOrderTaskId, a.SafetyRecord }).ToListAsync(ct)).ToLookup(a => a.EntityId);
            var comments = (await db.WorkOrderComments.AsNoTracking().Where(c => ids.Contains(c.WorkOrderId)).OrderByDescending(c => c.CreatedAt)
                .Select(c => new { c.WorkOrderId, c.Body, c.UserName, c.CreatedAt }).ToListAsync(ct)).ToLookup(c => c.WorkOrderId);
            // Anyone's hours satisfy "log labour before completing" (as on the server); the phone lists only mine.
            var withLabor = (await db.WorkOrderLabor.AsNoTracking().Where(l => ids.Contains(l.WorkOrderId)).Select(l => l.WorkOrderId).Distinct().ToListAsync(ct)).ToHashSet();
            // Same-day rows are ordered by id, so the order (and the bundle's ETag, a hash of the body) is stable between polls.
            var labor = (await db.WorkOrderLabor.AsNoTracking().Where(l => ids.Contains(l.WorkOrderId) && l.EmployeeId == me.EmployeeId).OrderByDescending(l => l.WorkDate).ThenBy(l => l.Id)
                .Select(l => new { l.WorkOrderId, l.WorkDate, l.Hours, l.OvertimeHours, l.Notes }).ToListAsync(ct)).ToLookup(l => l.WorkOrderId);
            var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
            // Planned parts with what is already issued (net of returns) per part and store, and each site's default store (0.11.0).
            var planned = (await db.WorkOrderParts.AsNoTracking().Where(p => ids.Contains(p.WorkOrderId)).OrderBy(p => p.CreatedAt)
                .Select(p => new { p.WorkOrderId, p.Id, p.PartId, p.StoreId, p.Quantity, p.StagedQuantity }).ToListAsync(ct)).ToLookup(p => p.WorkOrderId);
            // Requests for more of a part (0.34.0): the open ones and the ones the store filled, with who asked (cancelled ones are gone from the list).
            var requests = (await db.PartRequests.AsNoTracking().Where(r => ids.Contains(r.WorkOrderId) && r.Status != PartRequestStatus.Cancelled)
                    .OrderBy(r => r.RequestedAt).Select(r => new { r.WorkOrderId, r.PartId, r.Id, r.Quantity, r.Status, r.RequestedById, r.RequestedAt }).ToListAsync(ct))
                .ToLookup(r => (r.WorkOrderId, r.PartId));
            var issued = (await db.StockTransactions.AsNoTracking()
                    .Where(t => t.WorkOrderId != null && ids.Contains(t.WorkOrderId.Value) && (t.Type == FourC.Cmms.Core.Inventory.StockTransactionType.Issue || t.Type == FourC.Cmms.Core.Inventory.StockTransactionType.Return))
                    .GroupBy(t => new { t.WorkOrderId, t.PartId, t.StoreId }).Select(g => new { g.Key.WorkOrderId, g.Key.PartId, g.Key.StoreId, Net = -g.Sum(t => t.Quantity) }).ToListAsync(ct))
                .ToDictionary(x => (x.WorkOrderId!.Value, x.PartId, x.StoreId), x => x.Net);
            // Each job's crew: the people on it and the members of its team (a crew leader logs their hours, 0.11.0).
            var assignees = await db.WorkOrderAssignees.AsNoTracking().Where(a => ids.Contains(a.WorkOrderId)).Select(a => new { a.WorkOrderId, a.EmployeeId }).ToListAsync(ct);
            var teamIds = await db.WorkOrders.AsNoTracking().Where(w => ids.Contains(w.Id) && w.TeamId != null).Select(w => new { w.Id, TeamId = w.TeamId!.Value }).ToListAsync(ct);
            var teamMembers = teamIds.Count == 0 ? [] : await db.Teams.AllSites().AsNoTracking().Where(t => teamIds.Select(x => x.TeamId).Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => new { t.MemberIds, t.LeadEmployeeId, t.IsActive }, ct);
            var crewIds = assignees.Select(a => a.EmployeeId).Concat(teamMembers.Values.SelectMany(m => m.MemberIds)).Distinct().ToList();
            var crewNames = await db.Employees.AsNoTracking().Where(e => crewIds.Contains(e.Id) && e.IsActive).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
            var crew = ids.ToDictionary(id => id, id => assignees.Where(a => a.WorkOrderId == id).Select(a => a.EmployeeId)
                .Concat(teamIds.Where(x => x.Id == id).SelectMany(x => teamMembers.GetValueOrDefault(x.TeamId)?.MemberIds ?? [])).Distinct().Where(crewNames.ContainsKey)
                .Select(e => new { EmployeeId = e, Name = crewNames[e] }).OrderBy(x => x.Name).ToList());
            var allowed = await perms.GetAsync(ctx.UserId!.Value);
            // Permits and locks (0.40.0): each job's permits, the permit types it requires (named even when since deleted), and its isolation rows with the
            // other live permits relying on the same points, all as the person sees them.
            var jobPermits = (await db.Permits.AsNoTracking().Where(p => ids.Contains(p.WorkOrderId)).OrderBy(p => p.Number)
                .Select(p => new { p.WorkOrderId, p.Id, p.Number, p.PermitTypeId, p.Status, p.IssuedAt, p.ValidTo, p.HolderName }).ToListAsync(ct)).ToLookup(p => p.WorkOrderId);
            var requiredTypes = (await db.WorkOrderPermitRequirements.AsNoTracking().Where(r => ids.Contains(r.WorkOrderId)).Select(r => new { r.WorkOrderId, r.PermitTypeId })
                .ToListAsync(ct)).ToLookup(r => r.WorkOrderId, r => r.PermitTypeId);
            var permitTypeIds = jobPermits.SelectMany(g => g).Select(p => p.PermitTypeId).Concat(requiredTypes.SelectMany(g => g)).Distinct().ToList();
            var permitTypes = permitTypeIds.Count == 0 ? [] : await db.PermitTypes.IgnoreQueryFilters().AsNoTracking().Where(t => t.TenantId == db.CurrentTenantId && permitTypeIds.Contains(t.Id))
                .Select(t => new { t.Id, t.Sequence, Name = ar && t.NameAr != null ? t.NameAr : t.Name }).ToDictionaryAsync(t => t.Id, ct);
            var jobLocks = (await db.WorkOrderIsolations.AsNoTracking().Where(i => ids.Contains(i.WorkOrderId)).OrderBy(i => i.Sequence).ToListAsync(ct)).ToLookup(i => i.WorkOrderId);
            var relying = await Safety.SafetyPlanEndpoints.RelyingAsync(db, jobLocks.SelectMany(g => g).Select(i => i.IsolationPointId).Distinct().ToList(), ct);
            // The work templates' documents (0.12.0), read online from the job: only for people who may open them.
            var templateIds = allowed.Contains(Permissions.PmView) ? jobs.Where(j => j.PmTaskId != null).Select(j => j.PmTaskId!.Value).Distinct().ToList() : [];
            var templateDocs = (templateIds.Count == 0 ? [] : await db.Attachments.AsNoTracking().Where(a => a.EntityType == "PmTask" && templateIds.Contains(a.EntityId))
                .OrderBy(a => a.FileName).Select(a => new { a.EntityId, a.Id, a.FileName, a.ContentType }).ToListAsync(ct)).ToLookup(a => a.EntityId);
            var siteIds = jobs.Select(j => j.SiteId).Distinct().ToList();
            var defaultStores = (await db.Sites.AllSites().AsNoTracking().Where(s => siteIds.Contains(s.Id)).Select(s => new { s.Id, s.Settings }).ToListAsync(ct))
                .ToDictionary(s => s.Id, s => s.Settings.DefaultStoreId);
            // My day (0.19.0): my hours of the last 30 days on every work order (a job completed since still counts on its day) and
            // my available hours for those days and today.
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var myLabour = await db.WorkOrderLabor.AsNoTracking().Where(l => l.EmployeeId == me.EmployeeId && l.WorkDate >= today.AddDays(-30) && l.WorkDate <= today.AddDays(1))
                // Same-day rows are ordered by id, so the order (and the bundle's ETag, a hash of the body) is stable between polls.
                .OrderByDescending(l => l.WorkDate).ThenBy(l => l.Id)
                .Select(l => new { l.WorkOrderId, Number = db.WorkOrders.Where(w => w.Id == l.WorkOrderId).Select(w => w.Number).FirstOrDefault(),
                    Title = db.WorkOrders.Where(w => w.Id == l.WorkOrderId).Select(w => ar && w.TitleAr != null ? w.TitleAr : w.Title).FirstOrDefault(), l.WorkDate, l.Hours, l.OvertimeHours })
                .ToListAsync(ct);
            var myHours = (await AvailabilityQueries.DaysAsync(db, [me.EmployeeId], today.AddDays(-30), today, ct)).GetValueOrDefault(me.EmployeeId) ?? [];
            // Code suggestions offline (0.31.0): each job's key, and the history under those keys once, from the work I may see.
            var historyKeys = jobs.ToDictionary(j => j.Id, j => new CodeQuality.HistoryKey(j.AssetId, j.HistoryCategoryId, j.HistoryMaker, j.HistoryModel));
            var codeHistory = await CodeQuality.CodeHistory.BundleAsync(CodeQuality.CodeHistory.Done(db.WorkOrders.AsNoTracking(), DateTimeOffset.UtcNow), [.. historyKeys.Values], ct);
            // My qualifications (0.41.0): the record that matters today for each of my active qualifications, with my state for it.
            var myQualifications = await FourC.Cmms.Api.Features.Qualifications.QualificationEndpoints.MineAsync(db, me.EmployeeId, ct);
            // Tools (0.41.0): those out to me, and each job's tools out, kept for offline use.
            var myTools = await ToolDesk.MineAsync(db, me.EmployeeId, ct);
            var jobTools = await ToolDesk.OutOnJobsAsync(db, ids, ct);
            var plannedTools = await ToolPlan.JobLinesAsync(db, ids, ct);
            var body = new
            {
                MyDay = new
                {
                    Labour = myLabour,
                    Available = myHours.OrderBy(d => d.Key).Select(d => new
                    {
                        Day = d.Key, Hours = d.Value.Available,
                        Away = d.Value.Slots.Where(x => x.Kind == FourC.Cmms.Core.Planning.AvailabilityKind.Away).Select(x => x.Name).ToList(),
                    }),
                },
                me.EmployeeId, ctx.UserId,
                MyQualifications = myQualifications,
                MyTools = myTools,
                Jobs = jobs.Select(j => new
                {
                    j.Id, j.Number, j.Title, j.SafetyNotes, j.Description, j.Type, j.Priority, j.Status, j.HoldReason, j.DueDate, j.DueAt, j.PlannedStart, j.SiteId, j.TeamName, j.Asset, j.Downtime,
                    j.AccessWindows, j.OnlyWhenStopped, j.SymptomId, j.FailureCodeId, j.RemedyId,
                    HistoryKey = new { historyKeys[j.Id].AssetId, historyKeys[j.Id].ModelKey, historyKeys[j.Id].CategoryId },
                    Location = j.LocationId is null ? null : new { Id = j.LocationId, Path = PathText(j.LocationPath, names), NotesToTechnician = j.LocationNotes },
                    RoundAssets = round[j.Id].Select(a => new { a.Id, a.AssetNumber, a.Name }),
                    Tasks = tasks[j.Id].Select(t => new { t.Id, t.Sequence, t.Description, t.IsDone, t.Reading, t.Remarks, t.AssetId, t.UpdatedAt, t.UpdatedByName,
                        t.Type, t.Unit, t.Decimals, t.MeasurementPointId, t.MeterId, t.PhotoRequired, t.BeforeStart,
                        Answer = t.Answer ?? (t.Type == StepType.Check && t.IsDone ? StepAnswer.Ok : null), t.Value, t.TextValue, t.Level, t.FollowUpNumber }),
                    PlannedParts = parts[j.Id].Select(p => new { p.PartNumber, p.PartName, p.UnitOfMeasure, p.Quantity, p.StoreCode }),
                    Files = files[j.Id].Select(f => new { f.Id, f.FileName, f.ContentType, f.IsSignature, f.SignedBy, f.WorkOrderTaskId, f.SafetyRecord }),
                    TemplateDocuments = j.PmTaskId is { } tid ? templateDocs[tid].Select(d => new { d.Id, d.FileName, d.ContentType }) : [],
                    Comments = comments[j.Id].Take(CommentsPerJob).Select(c => new { c.Body, c.UserName, c.CreatedAt }),
                    MyLabor = labor[j.Id].Select(l => new { l.WorkDate, l.Hours, l.OvertimeHours, l.Notes }),
                    HasLabor = withLabor.Contains(j.Id),
                    // Parts ready (0.34.0): when the store keeper said the job's parts are waiting; each line carries what is staged for it and the requests on it.
                    PartsReady = j.PartsReadyAt,
                    PlannedLines = planned[j.Id].Select(p => new { p.Id, p.PartId, p.StoreId, p.Quantity,
                        Issued = p.StoreId is { } st ? issued.GetValueOrDefault((j.Id, p.PartId, st)) : 0m, Staged = p.StagedQuantity,
                        Requests = requests[(j.Id, p.PartId)].Select(r => new { r.Id, r.Quantity, r.Status,
                            State = r.Status == PartRequestStatus.Done ? "used" : j.PartsReadyAt != null && j.PartsReadyAt >= r.RequestedAt ? "ready" : "requested", Mine = r.RequestedById == ctx.UserId }) }),
                    // Parts issued to the job with no planned line for that part and store, so the phone shows them and can give them back.
                    UsedParts = issued.Where(x => x.Key.Item1 == j.Id && x.Value > 0 && !planned[j.Id].Any(p => p.PartId == x.Key.PartId && p.StoreId == x.Key.StoreId))
                        .Select(x => new { x.Key.PartId, x.Key.StoreId, Issued = x.Value }),
                    DefaultStoreId = defaultStores.GetValueOrDefault(j.SiteId),
                    Units = fittedUnits.Where(u => u.FittedToId == j.Asset?.Id || round[j.Id].Any(a => a.Id == u.FittedToId)),
                    Crew = crew[j.Id],
                    // Tools (0.41.0): the job's planned tool lines; those out on it now.
                    Tools = new
                    {
                        Planned = plannedTools[j.Id].Select(t => new { t.PartId, t.PartName, t.Quantity, t.PlannedHours, t.StoreId }),
                        Out = jobTools[j.Id].Select(t => new { t.CheckoutId, t.UnitId, t.UnitNumber, t.PartName, t.EmployeeName, t.OutAt, t.DueBackAt }),
                    },
                    // Who leads the job's team (0.41.0): the lead logs the crew's hours. Only an active team's lead who is still one of its members, as the
                    // server checks on sync (Crews.LeadMayLogAsync), so the phone never offers what the server refuses.
                    CrewLeadId = teamIds.Where(x => x.Id == j.Id).Select(x => teamMembers.GetValueOrDefault(x.TeamId))
                        .Select(t => t is { IsActive: true, LeadEmployeeId: { } lead } && t.MemberIds.Contains(lead) ? lead : (Guid?)null).FirstOrDefault(),
                    // Its group (0.12.0): the number and the group's comments.
                    Group = j.GroupId is { } gid && groups.TryGetValue(gid, out var grp) ? new { grp.Number, Comments = groupComments[gid] } : null,
                    // Permits (read-only on the phone) and locks (0.40.0).
                    Permits = jobPermits[j.Id].Select(p => new
                    {
                        p.Id, p.Number, p.PermitTypeId, TypeName = permitTypes.GetValueOrDefault(p.PermitTypeId)?.Name, p.Status, p.IssuedAt, p.ValidTo, p.HolderName,
                    }),
                    RequiredPermitTypes = requiredTypes[j.Id].Where(permitTypes.ContainsKey).Select(t => permitTypes[t])
                        .OrderBy(t => t.Sequence).ThenBy(t => t.Name, StringComparer.CurrentCulture).Select(t => new { t.Id, t.Name }),
                    Isolations = jobLocks[j.Id].Select(i => new
                    {
                        i.Id, i.Code, Where = ar && i.WhereAr != null ? i.WhereAr : i.Where, i.EnergyType, i.LockType, i.VerifyMethod, i.LockNumber,
                        i.AppliedAt, i.AppliedByName, i.VerifiedAt, i.RemovedAt, i.SignedOffAt,
                        SharedWith = relying.Where(r => r.PointId == i.IsolationPointId && r.WorkOrderId != j.Id).Select(r => r.Number).Distinct().Order(StringComparer.Ordinal).ToList(),
                    }),
                }),
                // What this person may do on the phone (0.11.0).
                Can = new
                {
                    LogForOthers = allowed.Contains(Permissions.WorkOrdersLogForOthers),
                    // Hours for the crew (0.41.0): with that right, or as the lead of a job's team.
                    LogCrew = allowed.Contains(Permissions.WorkOrdersLogForOthers) || teamMembers.Values.Any(t => t.IsActive && t.LeadEmployeeId == me.EmployeeId && t.MemberIds.Contains(me.EmployeeId)),
                    Cancel = allowed.Contains(Permissions.WorkOrdersClose),
                    CreateWorkOrders = allowed.Contains(Permissions.WorkOrdersCreate), IssueStock = allowed.Contains(Permissions.InventoryTransact),
                    Lockout = allowed.Contains(Permissions.WorkOrdersExecute), // apply, check, remove and sign off locks (0.40.0)
                    Tools = allowed.Contains(Permissions.InventoryTransact), // check out and return tools (0.41.0)
                },
                // The AI assistant (0.15.0): "Fill with AI" shows when the server has a key, the organization switched it on and the person may report work.
                Ai = new { Enabled = ai.Configured && settings.AiEnabled && allowed.Contains(Permissions.WorkOrdersExecute) },
                // Nameplate readings (0.32.0): "Read nameplate" shows when readings are available (AI set up and on, this month's allowance left) and the person may record nameplates.
                Nameplate = new { Enabled = NameplateAccess.CanRecord(allowed) && (await aiService.ReadingsStatusAsync(ct)).Available },
                // The organization's names for types, priorities, statuses and criticality (0.21.0), kept with the jobs for offline use.
                ListLabels = settings.ListLabels,
                // The measurement points the jobs' steps use (0.13.0): the phone judges a reading as it is typed.
                Points = await Checklists.PointsAsync(db, tasks.SelectMany(g => g).Select(t => t.MeasurementPointId), ct),
                FailureCodes = await db.FailureCodes.AsNoTracking().Where(f => f.IsActive).OrderBy(f => f.Code).Select(f => new { f.Id, f.Code, Name = ar && f.NameAr != null ? f.NameAr : f.Name }).ToListAsync(ct),
                // Symptoms and remedies (0.14.0), and the codes most often recorded together on my sites' work, for ordering offline.
                Symptoms = await db.Symptoms.AsNoTracking().Where(f => f.IsActive).OrderBy(f => f.Code).Select(f => new { f.Id, f.Code, Name = ar && f.NameAr != null ? f.NameAr : f.Name }).ToListAsync(ct),
                Remedies = await db.Remedies.AsNoTracking().Where(f => f.IsActive).OrderBy(f => f.Code).Select(f => new { f.Id, f.Code, Name = ar && f.NameAr != null ? f.NameAr : f.Name }).ToListAsync(ct),
                CodePairs = await Codes.PairsAsync(db, DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-2), ct),
                CodeHistory = codeHistory,
                CompletionRules = new
                {
                    Notes = settings.RequireCompletionNotes, Labour = settings.RequireLaborToComplete, AllSteps = settings.RequireAllTasksDone,
                    // The older flag stays for phones still running an older copy; newer ones read RequiredCodes (0.31.0).
                    FailureCodeOnBreakdown = settings.RequireFailureCodeForBreakdowns, Readings = settings.RequireReadingSteps,
                    HoldNote = (settings.CommentRequiredFor ?? []).Contains(CommentActions.Hold),
                    RequiredCodes = CodeQuality.RequiredCodes.Effective(settings),
                },
            };
            return Versioned(http, JsonSerializer.SerializeToUtf8Bytes(body, json.Value.SerializerOptions));
        }).RequirePermission(Permissions.WorkOrdersView);

        // The person's own nameplate readings still waiting (queued, being read, ready to check, failed), on assets they can see (0.32.0).
        g.MapGet("/nameplate-readings", NameplateReadingsAsync).RequireAuthorization();

        // The phone's Firebase token for push notifications (0.11.0), kept on this signed-in device; a token moves with the phone
        // when someone else signs in on it.
        api.MapPost("/tech/push-token", async (PushTokenInput input, HttpContext http, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var token = input.Token?.Trim();
            if (string.IsNullOrEmpty(token) || token.Length > 512) return Results.Problem(title: Translator.T("A push token is needed."), statusCode: 400);
            var current = await Sessions.CurrentAsync(http);
            if (current is not { } sid) return Results.Problem(title: Translator.T("This device isn't signed in."), statusCode: 400);
            await db.UserSessions.IgnoreQueryFilters().Where(s => s.PushToken == token && s.Id != sid).ExecuteUpdateAsync(x => x.SetProperty(s => s.PushToken, (string?)null), ct);
            await db.UserSessions.IgnoreQueryFilters().Where(s => s.Id == sid && s.UserId == ctx.UserId).ExecuteUpdateAsync(x => x.SetProperty(s => s.PushToken, token), ct);
            return Results.NoContent();
        }).WithTags("Technician app").RequireAuthorization();

        // Parts and stock of my sites' stores, cancel reasons, PM task lists, open counts and (to receive) open purchase orders,
        // for working offline (0.11.0). Answers 304 when the phone already has this version.
        g.MapGet("/stock", async (HttpContext http, CmmsDbContext db, ITenantContext ctx, PermissionService perms, IOptions<JsonOptions> json, CancellationToken ct) =>
        {
            var ar = Bilingual.Arabic; // texts in the phone's language (0.28.0)
            var me = await EmployeeAsync(db, ctx, ct);
            if (me is null) return NotLinked();
            var sites = me.SiteIds;
            var stores = await db.Stores.AsNoTracking().Where(s => s.IsActive && (sites.Count == 0 || sites.Contains(s.SiteId))).OrderBy(s => s.Code)
                .Select(s => new { s.Id, s.Code, s.Name, s.SiteId }).ToListAsync(ct);
            var storeIds = stores.Select(s => s.Id).ToList();
            var levels = (await db.StockLevels.AsNoTracking().Where(l => storeIds.Contains(l.StoreId) && l.Part!.IsActive)
                .Select(l => new { l.PartId, l.StoreId, l.QuantityOnHand, l.Bin }).ToListAsync(ct)).ToLookup(l => l.PartId);
            var reserved = (await db.StockReservations.AsNoTracking().Where(r => storeIds.Contains(r.StoreId)).ToListAsync(ct))
                .GroupBy(r => (r.PartId, r.StoreId)).ToDictionary(g => g.Key, g => g.Sum(r => r.Reserved));
            var partIds = levels.Select(l => l.Key).ToList();
            var photos = (await db.Attachments.AsNoTracking().Where(a => a.EntityType == "Part" && partIds.Contains(a.EntityId) && a.ContentType.StartsWith("image/"))
                    .Select(a => new { a.EntityId, a.Id, a.IsPrimaryImage, a.CreatedAt }).ToListAsync(ct))
                .GroupBy(a => a.EntityId).ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.IsPrimaryImage).ThenBy(a => a.CreatedAt).First().Id);
            var parts = await db.Parts.AsNoTracking().Where(p => partIds.Contains(p.Id)).OrderBy(p => p.PartNumber)
                .Select(p => new { p.Id, p.PartNumber, Name = ar && p.NameAr != null ? p.NameAr : p.Name,
                    OtherName = p.NameAr == null ? null : ar ? p.Name : p.NameAr, p.UnitOfMeasure, p.Barcode, p.IsShelfItem, p.AllowNegativeStock, p.IsSerialTracked, p.IsKit }).ToListAsync(ct);
            // Serial units in store at my sites (0.24.0), newest first, for Fit a unit offline.
            var spareUnits = await db.Assets.AllSites().AsNoTracking()
                .Where(a => a.PartId != null && a.StoreId != null && storeIds.Contains(a.StoreId.Value) && a.ParentAssetId == null
                            && a.Status != FourC.Cmms.Core.Assets.AssetStatus.Disposed && a.Status != FourC.Cmms.Core.Assets.AssetStatus.UnderRepair)
                .OrderByDescending(a => a.CreatedAt).Take(MaxSpareUnits).Select(a => new { a.Id, a.AssetNumber, a.SerialNumber, a.PartId, a.StoreId, Condition = a.Condition ?? FourC.Cmms.Core.Inventory.UnitCondition.New }).ToListAsync(ct);
            // Tools among them (0.41.0): which units are tools, and who has each one out now.
            var spareParts = spareUnits.Select(u => u.PartId!.Value).Distinct().ToList();
            var toolParts = (await db.Parts.AsNoTracking().Where(p => p.IsTool && spareParts.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct)).ToHashSet();
            var outTo = await ToolDesk.HoldersAsync(db, spareUnits.Where(u => toolParts.Contains(u.PartId!.Value)).Select(u => u.Id).ToList(), ct);
            var allowed = await perms.GetAsync(ctx.UserId!.Value);
            var body = new
            {
                Stores = stores,
                Parts = parts.Select(p => new
                {
                    p.Id, p.PartNumber, p.Name, p.OtherName, p.UnitOfMeasure, p.Barcode, p.IsShelfItem, p.AllowNegativeStock, p.IsSerialTracked, p.IsKit,
                    PhotoId = photos.TryGetValue(p.Id, out var ph) ? ph : (Guid?)null,
                    Levels = levels[p.Id].Select(l => new { l.StoreId, OnHand = l.QuantityOnHand, Reserved = reserved.GetValueOrDefault((p.Id, l.StoreId)), l.Bin }),
                }),
                Units = spareUnits.Select(u => new
                {
                    u.Id, u.AssetNumber, u.SerialNumber, u.PartId, u.StoreId, u.Condition, IsTool = toolParts.Contains(u.PartId!.Value), OutTo = outTo.GetValueOrDefault(u.Id),
                }),
                // The phone does not read settings: whether a unit's condition is shown beside its serial (0.34.0).
                TrackUnitCondition = (await SlaQueries.SettingsAsync(db, ct)).Inventory.TrackUnitCondition,
                CancelReasons = await db.CancelReasons.AsNoTracking().Where(r => r.IsActive).OrderBy(r => r.Name).Select(r => new { r.Id, Name = ar && r.NameAr != null ? r.NameAr : r.Name }).ToListAsync(ct),
                PmTasks = await db.PmTasks.AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.Code)
                    .Select(t => new { t.Id, t.Code, Name = ar && t.NameAr != null ? t.NameAr : t.Name, OtherName = t.NameAr == null ? null : ar ? t.Name : t.NameAr, Steps = t.Steps.OrderBy(s => s.Sequence).Select(s => ar && s.DescriptionAr != null ? s.DescriptionAr : s.Description) }).ToListAsync(ct),
                // Counting needs the stock permission (0.29.1): the others don't get the open counts, and the server refuses their lines. A cycle count comes with its list (0.34.0).
                Counts = allowed.Contains(Permissions.InventoryTransact)
                    ? await db.StockCounts.AsNoTracking().Where(c => c.Status == FourC.Cmms.Core.Inventory.StockCountStatus.Open && storeIds.Contains(c.StoreId))
                        .OrderBy(c => c.CreatedAt).Select(c => new { c.Id, c.Name, c.StoreId, c.Kind, Items = c.Items.OrderBy(i => i.Order).Select(i => i.PartId) }).ToListAsync(ct)
                    : [],
                PurchaseOrders = allowed.Contains(Permissions.PurchasingReceive)
                    ? await db.PurchaseOrders.AsNoTracking()
                        .Where(o => (o.Status == FourC.Cmms.Core.Purchasing.PurchaseOrderStatus.Approved || o.Status == FourC.Cmms.Core.Purchasing.PurchaseOrderStatus.PartiallyReceived)
                            && (sites.Count == 0 || sites.Contains(o.SiteId)))
                        .OrderBy(o => o.Number).Select(o => new
                        {
                            o.Id, o.Number, Supplier = o.Supplier!.Name,
                            Lines = o.Lines.Where(l => l.PartId != null && l.QuantityReceived < l.Quantity).OrderBy(l => l.LineNumber)
                                .Select(l => new { l.Id, l.LineNumber, l.PartId, l.Description, l.UnitOfMeasure, Outstanding = l.Quantity - l.QuantityReceived, l.StoreId, l.PackSize }),
                        }).ToListAsync(ct)
                    : null,
            };
            return Versioned(http, JsonSerializer.SerializeToUtf8Bytes(body, json.Value.SerializerOptions));
        }).RequirePermission(Permissions.WorkOrdersView);

        // The places of my sites, for scanning offline. Answers 304 when the phone already has this version.
        g.MapGet("/places", async (HttpContext http, CmmsDbContext db, ITenantContext ctx, IOptions<JsonOptions> json, CancellationToken ct) =>
        {
            var ar = Bilingual.Arabic; // texts in the phone's language (0.28.0)
            var me = await EmployeeAsync(db, ctx, ct);
            if (me is null) return NotLinked();
            var sites = me.SiteIds;
            var assets = await db.Assets.AsNoTracking().Where(a => a.Status != AssetStatus.Disposed && (sites.Count == 0 || sites.Contains(a.SiteId)))
                .OrderBy(a => a.AssetNumber).Select(a => new { a.Id, a.AssetNumber, Name = ar && a.NameAr != null ? a.NameAr : a.Name, OtherName = a.NameAr == null ? null : ar ? a.Name : a.NameAr,
                    a.Barcode, a.SiteId, a.LocationId, NotesToTechnician = ar && a.NotesToTechnicianAr != null ? a.NotesToTechnicianAr : a.NotesToTechnician }).ToListAsync(ct);
            var locs = await db.Locations.AsNoTracking().Where(l => sites.Count == 0 || sites.Contains(l.SiteId))
                .Select(l => new { l.Id, Name = ar && l.NameAr != null ? l.NameAr : l.Name, OtherName = l.NameAr == null ? null : ar ? l.Name : l.NameAr, l.Path, l.SiteId,
                    NotesToTechnician = ar && l.NotesToTechnicianAr != null ? l.NotesToTechnicianAr : l.NotesToTechnician }).ToListAsync(ct);
            var names = locs.ToDictionary(l => l.Id, l => l.Name);
            var meters = await db.Meters.AsNoTracking().Where(m => m.IsActive && m.Asset!.Status != AssetStatus.Disposed && (sites.Count == 0 || sites.Contains(m.Asset.SiteId)))
                .Select(m => new { m.Id, m.AssetId, m.Name, m.Unit, m.CurrentReading, m.LastReadAt }).ToListAsync(ct);
            var siteList = await db.Sites.AsNoTracking().Where(s => sites.Count == 0 || sites.Contains(s.Id)).OrderBy(s => s.Name).Select(s => new { s.Id, s.Name }).ToListAsync(ct);
            var body = new
            {
                Sites = siteList,
                Assets = assets,
                Locations = locs.OrderBy(l => l.Path).Select(l => new { l.Id, l.Name, l.OtherName, Path = PathText(l.Path, names), l.SiteId, l.NotesToTechnician }),
                Meters = meters,
            };
            return Versioned(http, JsonSerializer.SerializeToUtf8Bytes(body, json.Value.SerializerOptions));
        }).RequirePermission(Permissions.AssetsView);
    }

    /// <summary>The JSON with an ETag of its content, or 304 when the phone sent that ETag (its copy is current).</summary>
    internal static IResult Versioned(HttpContext http, byte[] bytes)
    {
        var etag = $"\"{Convert.ToBase64String(SHA256.HashData(bytes))[..22].Replace('+', '-').Replace('/', '_')}\"";
        http.Response.Headers.ETag = etag;
        if (http.Request.Headers.IfNoneMatch.Contains(etag)) return Results.StatusCode(StatusCodes.Status304NotModified);
        return Results.Bytes(bytes, "application/json");
    }

    private static async Task<Dictionary<Guid, string>> LocationNamesAsync(CmmsDbContext db, List<Guid> ids, CancellationToken ct) =>
        ids.Count == 0 ? [] : await db.Locations.AsNoTracking().Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => Bilingual.Pick(l.Name, l.NameAr), ct);

    /// <summary>"Plant › Hall 2 › Line 3" from a materialized path of location ids.</summary>
    private static string? PathText(string? path, IReadOnlyDictionary<Guid, string> names) =>
        path is null ? null : string.Join(" › ", LocationEndpoints.PathIds(path).Select(id => names.GetValueOrDefault(id)).Where(n => n is not null));
}
