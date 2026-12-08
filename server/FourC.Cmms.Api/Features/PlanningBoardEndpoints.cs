using FourC.Cmms.Api.Features.Qualifications;
using FourC.Cmms.Api.Features.Tools;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The planning board: open work by day and person (or asset), with trays for work from earlier days and work without a date,
/// and upcoming PMs. Dragging a card moves its planned start or its person.
/// </summary>
public static class PlanningBoardEndpoints
{
    /// <param name="Hours">The person's planned hours, else their share of the estimate.</param>
    /// <param name="PlannedHours">Their own planned hours only (Undo puts these back).</param>
    public sealed record BoardAssignee(Guid EmployeeId, decimal? Hours, decimal? PlannedHours);
    public sealed record BoardJob(Guid Id, string Number, string Title, WorkPriority Priority, WorkOrderStatus Status, Guid SiteId, Guid? AssetId, string? AssetNumber,
        string? AssetName, DateOnly? Day, DateOnly? PlannedStart, DateTimeOffset? DueAt, SlaView Sla, decimal? EstimatedHours, List<BoardAssignee> Assignees,
        List<AccessWindow>? AccessWindows = null, bool OutsideWindows = false, bool OnlyWhenStopped = false, decimal? ExpectedStopHours = null,
        // 0.41.0: "block" (red: someone lacks a qualification a required permit type needs) or "warn" (amber: one the work lists), with the sentences;
        // and the tools short on the job day. Null when nothing is set up or nothing is wrong.
        string? QualificationMark = null, string? QualificationText = null, string? ToolText = null);
    /// <summary>A team on the board (0.41.0): an active team with members among the people shown (<c>MemberIds</c>: those members), for grouping rows.</summary>
    public sealed record BoardTeam(Guid Id, string Name, Guid? LeadEmployeeId, List<Guid> MemberIds);
    /// <param name="Hours">Working hours on each day of the week (index = day, Sunday first), from their working pattern.</param>
    /// <param name="Days">Each day of the board's range (0.19.0): hours available after time away and extra time, and hours planned.</param>
    public sealed record BoardPerson(Guid Id, string Name, List<Guid> TradeIds, decimal[] Hours, List<BoardDay>? Days = null);
    /// <summary>A person's day on the board (0.19.0): available hours, planned hours (all their visible work) and the time away or extra time that applies.</summary>
    public sealed record BoardDay(DateOnly Day, decimal Available, decimal Planned, List<SlotView> Slots);
    public sealed record TakeInput(Guid WorkOrderId);
    /// <summary>A contractor visit on the board (0.19.0): a contractor line on active work, on its visit day, else the work order's day.</summary>
    public sealed record Visit(Guid LineId, Guid WorkOrderId, string Number, string Title, Guid SiteId, Guid CompanyId, string CompanyName, Guid? CategoryId,
        string? CategoryName, string? Person, decimal PlannedHours, decimal HoursDone, DateOnly? DoneOn, DateOnly? PlannedOn, DateOnly? Day);
    /// <summary>Day: the visit's new day; none clears it (the work order's day again).</summary>
    public sealed record VisitInput(Guid LineId, DateOnly? Day);
    /// <summary>Day: the new planned start. From → To: move that person's assignment; To alone adds a person; From alone removes one.</summary>
    /// <param name="PlannedHours">With To alone: the person's planned hours on the job (Undo puts back what they had).</param>
    /// <summary>A team dropped on a card (0.41.0): its members join the work, and with <paramref name="Day"/> the card is planned for that day first.</summary>
    public sealed record TeamDropInput(Guid WorkOrderId, Guid? TeamId, DateOnly? Day = null);
    public sealed record MoveInput(Guid WorkOrderId, DateOnly? Day, Guid? FromEmployeeId, Guid? ToEmployeeId, decimal? PlannedHours = null);

    /// <summary>The trays show at most this many cards (newest first).</summary>
    private const int MaxTray = 200;
    private const int MaxDays = 42;

    private sealed class JobRow
    {
        public Guid Id { get; init; }
        public required string Number { get; init; }
        public required string Title { get; init; }
        public WorkPriority Priority { get; init; }
        public WorkOrderStatus Status { get; init; }
        public Guid SiteId { get; init; }
        public Guid? AssetId { get; init; }
        public string? AssetNumber { get; init; }
        public string? AssetName { get; init; }
        public DateOnly? Day { get; init; }
        public DateOnly? PlannedStart { get; init; }
        public DateTimeOffset? DueAt { get; init; }
        public bool DueFromTarget { get; init; }
        public DateTimeOffset? StartBy { get; init; }
        public DateTimeOffset? RespondedAt { get; init; }
        public DateTimeOffset? CompletedAt { get; init; }
        public decimal? EstimatedHours { get; init; }
        public List<AssigneeRow> Assignees { get; init; } = [];
        public List<AccessWindow> AccessWindows { get; init; } = [];
        public bool OnlyWhenStopped { get; init; }
        public decimal? ExpectedStopHours { get; init; }
    }
    private sealed class AssigneeRow { public Guid EmployeeId { get; init; } public decimal? PlannedHours { get; init; } }

    private static IQueryable<JobRow> Project(IQueryable<WorkOrder> q, IQueryable<FourC.Cmms.Core.Pm.PmTask> tasks) => q.Select(w => new JobRow
    {
        Id = w.Id, Number = w.Number, Title = Bilingual.Arabic && w.TitleAr != null ? w.TitleAr : w.Title, Priority = w.Priority, Status = w.Status, SiteId = w.SiteId, AssetId = w.AssetId,
        AssetNumber = w.Asset!.AssetNumber, AssetName = Bilingual.Arabic && w.Asset.NameAr != null ? w.Asset.NameAr : w.Asset.Name, Day = w.PlannedStart ?? w.DueDate, PlannedStart = w.PlannedStart, DueAt = w.DueAt,
        DueFromTarget = w.DueFromTarget, StartBy = w.StartBy, RespondedAt = w.RespondedAt, CompletedAt = w.CompletedAt, EstimatedHours = w.EstimatedHours,
        Assignees = w.Assignees.Select(a => new AssigneeRow { EmployeeId = a.EmployeeId, PlannedHours = a.PlannedHours }).ToList(),
        AccessWindows = w.AccessWindows, OnlyWhenStopped = w.OnlyWhenStopped,
        // The expected stop of the work template it came from (0.19.0), for agreeing shutdowns on asset rows.
        ExpectedStopHours = tasks.Where(t => t.Id == w.PmTaskId).Select(t => t.ExpectedStopHours).FirstOrDefault(),
    });

    /// <summary>
    /// The people holding <paramref name="qualificationId"/> on every day from <paramref name="from"/> to <paramref name="to"/> (one query). An inactive
    /// or deleted qualification is not checked anywhere, so it matches no one.
    /// </summary>
    private static async Task<List<BoardPerson>> HoldersAsync(CmmsDbContext db, List<BoardPerson> people, Guid qualificationId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var ids = people.Select(p => p.Id).ToList();
        var records = await db.EmployeeQualifications.AsNoTracking()
            .Where(r => r.QualificationId == qualificationId && ids.Contains(r.EmployeeId) && db.Qualifications.Any(q => q.Id == r.QualificationId && q.IsActive))
            .Select(r => new QualificationRecord(r.EmployeeId, r.QualificationId, r.IssuedOn, r.ExpiresOn)).ToListAsync(ct);
        var days = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(from.AddDays).ToList();
        return people.Where(p => days.All(d => QualificationRules.Holds(records, p.Id, qualificationId, d))).ToList();
    }

    /// <summary>The active teams with a member among the people shown, each with those members (one query).</summary>
    private static async Task<List<BoardTeam>> TeamsAsync(CmmsDbContext db, List<BoardPerson> people, CancellationToken ct)
    {
        if (people.Count == 0) return [];
        var shown = people.Select(p => p.Id).ToHashSet();
        var teams = await db.Teams.AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.Name).Select(t => new { t.Id, t.Name, t.LeadEmployeeId, t.MemberIds }).ToListAsync(ct);
        return teams.Select(t => new BoardTeam(t.Id, t.Name, t.LeadEmployeeId, t.MemberIds.Where(shown.Contains).Distinct().ToList()))
            .Where(t => t.MemberIds.Count > 0).ToList();
    }

    /// <summary>
    /// The cards' marks (0.41.0), each behind its gate and then read once for every card shown: the qualification gaps on the job day (only when the
    /// organization has qualifications set up, <see cref="QualificationCheck.AnySetUpAsync"/>) and the tools short on it (only when any work plans a tool).
    /// </summary>
    private static async Task<Dictionary<Guid, (string? Mark, string? Text, string? Tools)>> MarksAsync(CmmsDbContext db, List<BoardJob> shown, DateOnly today,
        DateTimeOffset now, CancellationToken ct)
    {
        var marks = new Dictionary<Guid, (string? Mark, string? Text, string? Tools)>();
        if (shown.Count == 0) return marks;
        if (await QualificationCheck.AnySetUpAsync(db, ct))
        {
            var tenant = db.CurrentTenantId!.Value;
            var jobs = shown.Select(j => new CheckJob(new WorkOrder { Id = j.Id, TenantId = tenant, Number = j.Number, Title = j.Title, SiteId = j.SiteId, PlannedStart = j.PlannedStart, DueDate = j.Day },
                j.Assignees.Select(a => a.EmployeeId).ToList())).ToList();
            foreach (var (id, check) in await QualificationCheck.ForManyAsync(db, jobs, now, ct))
                marks[id] = (check.Blocks.Any() ? "block" : "warn",
                    string.Join(" ", check.Blocks.Select(p => Translator.T(p.BlockText())).Concat(check.Warns.Select(p => Translator.T(p.WarnText())))), null);
        }
        if (await db.WorkOrderTools.AnyAsync(ct))
            foreach (var job in await ToolPlan.ShortagesAsync(db, shown.Select(j => (j.Id, QualificationRules.JobDay(j.Day, null, today))).ToList(), ct))
                marks[job.Key] = marks.GetValueOrDefault(job.Key) with { Tools = string.Join(" ", job) };
        return marks;
    }

    public static void MapPlanningBoardEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/planning").WithTags("Planning board");

        g.MapGet("/board", async (DateOnly from, DateOnly to, Guid? siteId, Guid? locationId, Guid? tradeId, Guid? teamId, bool? onlyWhenStopped, Guid? qualificationId,
            CmmsDbContext db, ITenantContext ctx, PermissionService perms, CancellationToken ct) =>
        {
            if (to < from || to.DayNumber - from.DayNumber >= MaxDays) throw new DomainException("Choose a range of up to six weeks.");
            var settings = await SlaQueries.SettingsAsync(db, ct);
            var now = DateTimeOffset.UtcNow;
            var zone = Sla.Zone(settings.TimeZone);
            var today = Sla.LocalDay(now, zone);

            var employees = await db.Employees.AsNoTracking().Where(e => e.IsActive).Select(e => new { e.Id, e.FullName, e.TradeIds, e.SiteIds, e.WorkingHours }).ToListAsync(ct);
            var siteHours = (await db.Sites.AllSites().AsNoTracking().Select(s => new { s.Id, s.Settings }).ToListAsync(ct)).ToDictionary(s => s.Id, s => s.Settings.WorkingHours);
            var members = teamId is { } tm ? await db.Teams.AsNoTracking().Where(x => x.Id == tm).Select(x => x.MemberIds).FirstOrDefaultAsync(ct) ?? [] : null;
            // People limited to some sites see the technicians who work there (or everywhere), not those of sites they can't see.
            var visible = db.CurrentSiteIds;
            var people = employees.Where(e => (siteId is not { } s || e.SiteIds.Count == 0 || e.SiteIds.Contains(s)) && (tradeId is not { } t || e.TradeIds.Contains(t))
                    && (visible is null || e.SiteIds.Count == 0 || e.SiteIds.Any(visible.Contains))
                    && (members is null || members.Contains(e.Id)))
                .OrderBy(e => e.FullName).Select(e =>
                {
                    var week = FourC.Cmms.Core.People.WorkingHours.ForEmployee(e.WorkingHours, e.SiteIds, siteHours, settings);
                    return new BoardPerson(e.Id, e.FullName, e.TradeIds, Enum.GetValues<DayOfWeek>().Select(d => FourC.Cmms.Core.People.WorkingHours.HoursOn(week, d)).ToArray());
                }).ToList();
            // "People with" a qualification (0.41.0): those holding it on every shown day (one query, only when asked).
            if (qualificationId is { } qualification && people.Count > 0) people = await HoldersAsync(db, people, qualification, from, to, ct);

            var q = db.WorkOrders.AsNoTracking().Where(w => w.Status == WorkOrderStatus.Open || w.Status == WorkOrderStatus.InProgress || w.Status == WorkOrderStatus.OnHold);
            if (siteId is { } site) q = q.Where(w => w.SiteId == site);
            if (locationId is { } loc)
            {
                var path = await LocationEndpoints.PathOrNoneAsync(db, loc, ct);
                q = q.Where(w => w.LocationId != null && db.Locations.Any(l => l.Id == w.LocationId && l.Path.StartsWith(path)));
            }
            if (onlyWhenStopped == true) q = q.Where(w => w.OnlyWhenStopped);
            if (tradeId is { } trade)
            {
                var ofTrade = employees.Where(e => e.TradeIds.Contains(trade)).Select(e => e.Id).ToList();
                q = q.Where(w => w.TradeId == trade || w.Assignees.Any(a => ofTrade.Contains(a.EmployeeId)));
            }
            if (teamId is { } team)
            {
                // The team's work, and work its members are on.
                var crew = members ?? [];
                q = q.Where(w => w.TeamId == team || w.Assignees.Any(a => crew.Contains(a.EmployeeId)));
            }
            // Three bounded reads: the range, the newest leftovers before it, and work without a date (not every open job there is).
            // Each read ends its order with Number then Id (0.43.0): Guid v7 ids sort by their last bytes in SQL Server, so ties otherwise come back in a different order each time.
            var leftoverBefore = from < today ? from : today;
            var tasks = db.PmTasks.AsNoTracking();
            var rows = (await Project(q.Where(w => (w.PlannedStart ?? w.DueDate) >= from && (w.PlannedStart ?? w.DueDate) <= to)
                    .OrderBy(w => w.PlannedStart ?? w.DueDate).ThenBy(w => w.Number).ThenBy(w => w.Id), tasks).ToListAsync(ct))
                .Concat(await Project(q.Where(w => (w.PlannedStart ?? w.DueDate) < leftoverBefore).OrderByDescending(w => w.PlannedStart ?? w.DueDate).ThenBy(w => w.Number).ThenBy(w => w.Id).Take(MaxTray), tasks).ToListAsync(ct))
                .Concat(await Project(q.Where(w => w.PlannedStart == null && w.DueDate == null).OrderByDescending(w => w.Priority).ThenBy(w => w.Number).ThenBy(w => w.Id).Take(MaxTray), tasks).ToListAsync(ct))
                .ToList();
            var jobs = rows.Select(w => new BoardJob(w.Id, w.Number, w.Title, w.Priority, w.Status, w.SiteId, w.AssetId, w.AssetNumber, w.AssetName, w.Day, w.PlannedStart, w.DueAt,
                SlaQueries.Work(settings, w.Priority, w.Status, w.StartBy, w.RespondedAt, w.DueAt, w.DueFromTarget, w.CompletedAt, now), w.EstimatedHours,
                // Each person's share: their own planned hours, else the estimate split between the people on it.
                w.Assignees.Select(a => new BoardAssignee(a.EmployeeId, a.PlannedHours
                    ?? (w.EstimatedHours is { } est && w.Assignees.Count > 0 ? Math.Round(est / w.Assignees.Count, 2) : null), a.PlannedHours)).ToList(),
                w.AccessWindows, w.Day is { } day && !AccessWindows.Covers(w.AccessWindows, day, zone), w.OnlyWhenStopped, w.ExpectedStopHours)).ToList();

            // Each person's days (0.19.0): available hours after time away and extra time, and planned hours from all their visible work.
            var ids = people.Select(p => p.Id).ToList();
            var available = await AvailabilityQueries.DaysAsync(db, ids, from, to, ct);
            var planned = await PlanningLoad.HoursAsync(db, ids, from, to, ct);
            people = people.Select(p => p with
            {
                Days = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(i => from.AddDays(i)).Select(d =>
                {
                    var a = available.GetValueOrDefault(p.Id)?.GetValueOrDefault(d);
                    return new BoardDay(d, a?.Available ?? 0, planned.GetValueOrDefault((p.Id, d)), a?.Slots ?? []);
                }).ToList(),
            }).ToList();

            var pms = (await perms.GetAsync(ctx.UserId!.Value)).Contains(Permissions.PmView)
                ? (await PmEndpoints.ForecastAsync(db, from, to, siteId, ct, locationId: locationId)).Where(x => x.Date >= from && x.Date <= to).ToList()
                : [];
            var inRange = jobs.Where(j => j.Day >= from && j.Day <= to).OrderBy(j => j.Day).ThenBy(j => j.Number, StringComparer.Ordinal).ThenBy(j => j.Id).ToList();
            // Not done on its day, before today and before the board's range: to be planned again.
            var earlier = jobs.Where(j => j.Day < from && j.Day < today).OrderByDescending(j => j.Day).ThenBy(j => j.Number, StringComparer.Ordinal).ThenBy(j => j.Id).Take(MaxTray).ToList();
            var unscheduled = jobs.Where(j => j.Day is null).OrderByDescending(j => j.Priority).ThenBy(j => j.Number, StringComparer.Ordinal).ThenBy(j => j.Id).Take(MaxTray).ToList();
            var marks = await MarksAsync(db, [.. inRange, .. earlier, .. unscheduled], today, now, ct);
            List<BoardJob> Marked(List<BoardJob> list) => marks.Count == 0 ? list
                : list.Select(j => marks.TryGetValue(j.Id, out var m) ? j with { QualificationMark = m.Mark, QualificationText = m.Text, ToolText = m.Tools } : j).ToList();
            return Results.Ok(new
            {
                CapacityHours = settings.DailyCapacityHours,
                People = people,
                Jobs = Marked(inRange),
                Earlier = Marked(earlier),
                Unscheduled = Marked(unscheduled),
                Pms = pms,
                Teams = await TeamsAsync(db, people, ct),
            });
        }).RequirePermission(Permissions.WorkOrdersView);

        g.MapPost("/move", async (MoveInput input, CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, CancellationToken ct) =>
        {
            var w = await db.WorkOrders.Include(x => x.Assignees).FirstOrDefaultAsync(x => x.Id == input.WorkOrderId, ct);
            if (w is null) return Results.NotFound();
            if (!WorkOrderWorkflow.IsActive(w.Status))
                return Results.Problem(title: Translator.T($"This work order is {w.Status.ToString().ToLowerInvariant()}, so it isn't planned any more."), statusCode: 400);
            if (input.ToEmployeeId is { } to && !await db.Employees.AnyAsync(e => e.Id == to && e.IsActive, ct))
                return Results.Problem(title: Translator.T("Choose an active person."), statusCode: 400);
            if (input.FromEmployeeId is { } gone && w.Assignees.All(a => a.EmployeeId != gone))
                return Results.Problem(title: Translator.T("That person is no longer on this work order. Refresh the board."), statusCode: 400);
            // Qualifications (0.41.0), before any change: a permit type's block refuses the move and the card goes back; a warning joins the board's.
            var qualifications = await MoveCheckAsync(db, w, input, ct);
            if (qualifications.Blocks.Any()) return Blocked(qualifications);

            string? warning = null;
            if (input.Day is { } day)
            {
                // The form refuses a planned start after the due date; on the board it only warns (the supervisor sees the clash).
                w.PlannedStart = day;
                if (w.DueDate is { } due && day > due) warning = Translator.T($"Planned after its due date ({Translator.Date(due)}).");
            }
            var before = w.Assignees.Select(a => a.EmployeeId).ToHashSet();
            if (input.FromEmployeeId is { } from)
            {
                var moving = w.Assignees.First(a => a.EmployeeId == from);
                w.Assignees.Remove(moving);
                if (input.ToEmployeeId is { } target && w.Assignees.All(a => a.EmployeeId != target))
                    w.Assignees.Add(new WorkOrderAssignee { WorkOrderId = w.Id, EmployeeId = target, PlannedHours = moving.PlannedHours });
            }
            else if (input.ToEmployeeId is { } added && w.Assignees.All(a => a.EmployeeId != added))
                w.Assignees.Add(new WorkOrderAssignee { WorkOrderId = w.Id, EmployeeId = added, PlannedHours = input.PlannedHours is >= 0 ? input.PlannedHours : null });
            await mail.AssigneesAddedAsync(db, ctx, w, w.Assignees.Select(a => a.EmployeeId).Where(e => !before.Contains(e)).ToList(), ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { warning = Join([warning, .. Warnings(qualifications), await PeopleWarningAsync(db, w, ct)]) });
        }).RequirePermission(Permissions.WorkOrdersEdit);

        // A team dropped on a card (0.41.0): the team goes on the work and its members who work at the site join it, those a permit type's qualification
        // blocks on the job day left off and named; with a day, the card moves to that day first (the check is for that day).
        g.MapPost("/team", async (TeamDropInput input, CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, CancellationToken ct) =>
        {
            var w = await db.WorkOrders.Include(x => x.Assignees).FirstOrDefaultAsync(x => x.Id == input.WorkOrderId, ct);
            if (w is null) return Results.NotFound();
            if (!WorkOrderWorkflow.IsActive(w.Status))
                return Results.Problem(title: Translator.T($"This work order is {w.Status.ToString().ToLowerInvariant()}, so it isn't planned any more."), statusCode: 400);
            var v = new Validator();
            if (input.TeamId is null) v.Add("teamId", Crews.ChooseTeam);
            else await TeamEndpoints.CheckForWorkAsync(db, v, input.TeamId, w.SiteId, w.TeamId, ct);
            if (!v.IsValid) return v.Problem();
            // A new day: the people already on the work are checked for it first, as a move does; a block refuses before anything changes.
            var moved = input.Day is null ? CheckResult.None : await MoveCheckAsync(db, w, new MoveInput(w.Id, input.Day, null, null), ct);
            if (moved.Blocks.Any()) return Blocked(moved);
            string? late = null;
            if (input.Day is { } day && w.DueDate is { } due && day > due) late = Translator.T($"Planned after its due date ({Translator.Date(due)}).");
            var (result, added) = await Crews.AddMembersAsync(db, w, input.TeamId!.Value, input.Day, ct);
            await mail.AssigneesAddedAsync(db, ctx, w, added, ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { result.Added, result.Eligible, result.LeftOff, result.Warnings, result.Message,
                Warning = Join([late, .. Warnings(moved), .. result.Warnings, await PeopleWarningAsync(db, w, ct)]) });
        }).RequirePermission(Permissions.WorkOrdersEdit);

        // Contractor visits by company (0.19.0).
        g.MapGet("/contractors", async (DateOnly from, DateOnly to, Guid? siteId, Guid? companyId, Guid? categoryId, CmmsDbContext db, CancellationToken ct) =>
        {
            if (to < from || to.DayNumber - from.DayNumber >= MaxDays) throw new DomainException("Choose a range of up to six weeks.");
            var q = from l in db.WorkOrderContractors.AsNoTracking()
                    join w in db.WorkOrders.AsNoTracking() on l.WorkOrderId equals w.Id
                    where w.Status == WorkOrderStatus.Open || w.Status == WorkOrderStatus.InProgress || w.Status == WorkOrderStatus.OnHold
                    select new { l, w };
            if (siteId is { } s) q = q.Where(x => x.w.SiteId == s);
            if (companyId is { } c) q = q.Where(x => x.l.SupplierId == c);
            if (categoryId is { } k) q = q.Where(x => x.l.ContractorCategoryId == k);
            var shaped = q.Select(x => new
            {
                LineId = x.l.Id, WorkOrderId = x.w.Id, x.w.Number, Title = Bilingual.Arabic && x.w.TitleAr != null ? x.w.TitleAr : x.w.Title, x.w.SiteId, CompanyId = x.l.SupplierId, CompanyName = x.l.Supplier!.Name,
                CategoryId = x.l.ContractorCategoryId, CategoryName = x.l.Category == null ? null : x.l.Category.Name,
                Person = x.l.ContactId == null ? x.l.PersonName : db.SupplierContacts.Where(p => p.Id == x.l.ContactId).Select(p => p.Name).FirstOrDefault(),
                x.l.PlannedHours, x.l.HoursDone, x.l.DoneOn, x.l.PlannedOn, Day = x.l.PlannedOn ?? x.w.PlannedStart ?? x.w.DueDate,
            });
            var visits = (await shaped.Where(v => v.Day >= from && v.Day <= to).OrderBy(v => v.Day).ThenBy(v => v.Number).ToListAsync(ct))
                .Select(v => new Visit(v.LineId, v.WorkOrderId, v.Number, v.Title, v.SiteId, v.CompanyId, v.CompanyName, v.CategoryId, v.CategoryName, v.Person,
                    v.PlannedHours, v.HoursDone, v.DoneOn, v.PlannedOn, v.Day)).ToList();
            var undated = (await shaped.Where(v => v.Day == null).OrderByDescending(v => v.Number).Take(MaxTray).ToListAsync(ct))
                .Select(v => new Visit(v.LineId, v.WorkOrderId, v.Number, v.Title, v.SiteId, v.CompanyId, v.CompanyName, v.CategoryId, v.CategoryName, v.Person,
                    v.PlannedHours, v.HoursDone, v.DoneOn, v.PlannedOn, v.Day)).ToList();
            var companies = visits.Concat(undated).GroupBy(v => v.CompanyId).Select(gr => new { Id = gr.Key, Name = gr.First().CompanyName }).OrderBy(x => x.Name).ToList();
            return Results.Ok(new { Companies = companies, Visits = visits, Undated = undated });
        }).RequirePermission(Permissions.WorkOrdersView);

        // Dragging a visit (0.19.0) changes its day only; the company, rate and hours stay as they are.
        g.MapPost("/visit", async (VisitInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var line = await db.WorkOrderContractors.FirstOrDefaultAsync(l => l.Id == input.LineId, ct);
            if (line is null) return Results.NotFound();
            await WorkOrderEndpoints.RequireOpenAsync(db, line.WorkOrderId, ct);
            line.PlannedOn = input.Day;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { line.Id, line.PlannedOn });
        }).RequirePermission(Permissions.WorkOrdersEdit);

        // "Assign to me" (0.19.0): someone who can do the work takes it while nobody is on it.
        g.MapPost("/take", async (TakeInput input, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var me = await db.Employees.AsNoTracking().Where(e => e.UserId == ctx.UserId && e.IsActive).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct)
                     ?? throw new DomainException("Your account isn't linked to an employee.");
            var w = await db.WorkOrders.Include(x => x.Assignees).FirstOrDefaultAsync(x => x.Id == input.WorkOrderId, ct);
            if (w is null) return Results.NotFound();
            if (!WorkOrderWorkflow.IsActive(w.Status))
                return Results.Problem(title: Translator.T($"This work order is {w.Status.ToString().ToLowerInvariant()}, so it isn't planned any more."), statusCode: 400);
            const string Taken = "Someone was assigned meanwhile. Refresh the board.";
            if (w.Assignees.Count > 0) throw new DomainException(Taken);
            // Qualifications (0.41.0): I'm checked on the job day; a permit type's block refuses the take, a warning comes with it.
            var qualifications = await QualificationCheck.AnySetUpAsync(db, ct)
                ? await QualificationCheck.ForWorkOrderAsync(db, w, [me], await QualificationCheck.JobDayAsync(db, w, DateTimeOffset.UtcNow, ct), ct)
                : CheckResult.None;
            if (qualifications.Blocks.Any()) return Blocked(qualifications);
            w.Assignees.Add(new WorkOrderAssignee { WorkOrderId = w.Id, EmployeeId = me });
            // Touching the work order makes its row version guard the take: a second person pressing at the same moment fails.
            w.UpdatedAt = DateTimeOffset.UtcNow;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { throw new DomainException(Taken); }
            catch (DbUpdateException) { throw new DomainException(Taken); }
            return Results.Ok(new { warning = Join([.. Warnings(qualifications), await PeopleWarningAsync(db, w, ct)]) });
        }).RequirePermission(Permissions.WorkOrdersExecute);
    }

    private static string? Join(params string?[] parts) => parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() is { Count: > 0 } l ? string.Join(" ", l) : null;

    /// <summary>
    /// The check of a board move (0.41.0), before anything changes: the person dropped or moved onto the job, on its job day; everyone who will be on
    /// it when the move changes that day, on the new day. Nobody to check or nothing set up: one question at most, and nothing else.
    /// </summary>
    private static async Task<CheckResult> MoveCheckAsync(CmmsDbContext db, WorkOrder w, MoveInput input, CancellationToken ct)
    {
        var current = w.Assignees.Select(a => a.EmployeeId).ToList();
        var adding = input.ToEmployeeId is { } to && !current.Contains(to) ? to : (Guid?)null;
        if ((adding is null && input.Day is null) || !await QualificationCheck.AnySetUpAsync(db, ct)) return CheckResult.None;
        var today = await QualificationCheck.TodayAsync(db, DateTimeOffset.UtcNow, ct);
        var dayNow = QualificationRules.JobDay(w.PlannedStart, w.DueDate, today);
        var day = QualificationRules.JobDay(input.Day ?? w.PlannedStart, w.DueDate, today);
        var after = current.Where(e => e != input.FromEmployeeId).Concat(input.ToEmployeeId is { } target ? [target] : Array.Empty<Guid>()).Distinct().ToList();
        List<Guid> people = day != dayNow ? after : adding is { } one ? [one] : [];
        return await QualificationCheck.ForWorkOrderAsync(db, w, people, day, ct);
    }

    /// <summary>The board's refusal: each block sentence in the reader's language on its own, joined with a space.</summary>
    private static IResult Blocked(CheckResult check) =>
        Results.Problem(title: string.Join(" ", check.Blocks.Select(p => Translator.T(p.BlockText()))), statusCode: 400);

    /// <summary>The warn-level sentences, each in the reader's language.</summary>
    private static IEnumerable<string?> Warnings(CheckResult check) => check.Warns.Select(p => (string?)Translator.T(p.WarnText()));

    /// <summary>
    /// For each person on the work order, on its day (0.19.0): away all day, or over their available hours. Warnings only — the
    /// board never refuses a move for them.
    /// </summary>
    private static async Task<string?> PeopleWarningAsync(CmmsDbContext db, WorkOrder w, CancellationToken ct)
    {
        if ((w.PlannedStart ?? w.DueDate) is not { } day || w.Assignees.Count == 0) return null;
        var ids = w.Assignees.Select(a => a.EmployeeId).ToList();
        var names = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var available = await AvailabilityQueries.DaysAsync(db, ids, day, day, ct);
        var planned = await PlanningLoad.HoursAsync(db, ids, day, day, ct);
        var notes = new List<string>();
        foreach (var id in ids)
        {
            if (available.GetValueOrDefault(id)?.GetValueOrDefault(day) is not { } a) continue;
            var name = names.GetValueOrDefault(id) ?? "";
            if (a.Available == 0 && a.Slots.FirstOrDefault(x => x.Kind == FourC.Cmms.Core.Planning.AvailabilityKind.Away) is { } away)
                notes.Add(Translator.T($"{name} is away on that day ({away.Name})."));
            else if (planned.GetValueOrDefault((id, day)) is var hours && hours > a.Available)
                // The day is written in the reader's months before the sentence is translated (0.29.2).
                notes.Add(Translator.T($"This takes {name} to {hours:0.##} of {a.Available:0.##} hours on {Translator.Date(day, "d MMM")}."));
        }
        return Join([.. notes]);
    }
}
