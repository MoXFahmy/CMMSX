using System.Runtime.CompilerServices;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Qualifications;

/// <summary>
/// What adding a team's members to work did: how many went on, of how many could, who was left off and why (each item "Ali Hassan (Electrical licence:
/// ended on 3 Dec 2026)", already in the reader's language), the warnings for those kept, and the sentence to show when someone was left off.
/// </summary>
public sealed record CrewAddResult(int Added, int Eligible, IReadOnlyList<string> LeftOff, IReadOnlyList<string> Warnings, string? Message);

/// <summary>The team whose members are added to a work order; <paramref name="Day"/> (the planning board) sets its planned start first.</summary>
public sealed record TeamMembersInput(Guid? TeamId, DateOnly? Day = null);

/// <summary>One person's hours in a crew entry; a missing figure is the entry's own.</summary>
public sealed record CrewHoursRow(Guid EmployeeId, decimal? Hours = null, decimal? OvertimeHours = null);

/// <summary>Hours for several people of a job's crew on one day: each row's own, else the entry's.</summary>
public sealed record CrewHoursInput(DateOnly WorkDate, decimal Hours, decimal OvertimeHours, List<CrewHoursRow>? Rows, string? Notes);

/// <summary>
/// Crews (0.41.0): a team's lead and crew type, adding a team's members to work (the qualification check decides who goes on), the same at
/// generation time for a PM that asks for it, and hours for the whole crew at once.
/// </summary>
public static class Crews
{
    public const string LeadNotMember = "The lead must be a member of the team.";
    public const string ChooseTeam = "Choose a team to add its members.";
    public const string ChooseCrew = "Choose people from this job's crew.";
    public const string ChooseCrewType = "Choose an active crew type.";
    public const string TooManyRows = "Choose at most {0} people.";
    internal const int MaxRows = 100;

    // ---------------- Who is in a team ----------------

    /// <summary>
    /// The active members of an active team who work at <paramref name="siteId"/> (people with no site list work at every site), in the team's order.
    /// Two queries; none of them when the team isn't there.
    /// </summary>
    internal static async Task<IReadOnlyList<Guid>> MembersAtSiteAsync(CmmsDbContext db, Guid teamId, Guid siteId, CancellationToken ct)
    {
        var members = await db.Teams.AsNoTracking().Where(t => t.Id == teamId && t.IsActive).Select(t => t.MemberIds).FirstOrDefaultAsync(ct);
        if (members is not { Count: > 0 }) return [];
        var rows = await db.Employees.AsNoTracking().Where(e => e.IsActive && members.Contains(e.Id)).Select(e => new { e.Id, e.SiteIds }).ToListAsync(ct);
        var here = rows.Where(r => r.SiteIds.Count == 0 || r.SiteIds.Contains(siteId)).Select(r => r.Id).ToHashSet();
        return members.Where(here.Contains).Distinct().ToList();
    }

    private sealed class Memo
    {
        public readonly Dictionary<(Guid Team, Guid Site), IReadOnlyList<Guid>> Teams = [];
    }

    private static readonly ConditionalWeakTable<CmmsDbContext, Memo> Memos = new();

    /// <summary>
    /// The people a PM schedule adds from its team when it generates work: none (and nothing read) unless it asks for them
    /// (<see cref="PmSchedule.AddTeamMembers"/>) and has a team; otherwise the team's members at the schedule's site, read once for each team and site in
    /// a context (a run generating many work orders reads the team once, never per work order). The change tracker is never read.
    /// </summary>
    internal static async Task<IReadOnlyList<Guid>> ForScheduleAsync(CmmsDbContext db, PmSchedule s, CancellationToken ct)
    {
        if (!s.AddTeamMembers || s.TeamId is not { } team) return [];
        var memo = Memos.GetValue(db, _ => new Memo());
        if (memo.Teams.TryGetValue((team, s.SiteId), out var known)) return known;
        var members = await MembersAtSiteAsync(db, team, s.SiteId, ct);
        memo.Teams[(team, s.SiteId)] = members;
        return members;
    }

    /// <summary>The people already on a list followed by those of <paramref name="added"/> who aren't.</summary>
    internal static List<Guid> Union(IEnumerable<Guid> own, IEnumerable<Guid> added) => own.Concat(added).Distinct().ToList();

    // ---------------- A team's crew type ----------------

    /// <summary>
    /// The warnings for a team saved with a crew type: for each active member who lacks a qualification the type needs today, one sentence in the
    /// reader's language (<see cref="QualificationRules.CrewTypeWarn"/>). Never a refusal. Nothing is read when the team has no active crew type.
    /// </summary>
    internal static async Task<List<string>> CrewTypeWarningsAsync(CmmsDbContext db, Guid teamId, CancellationToken ct)
    {
        var team = await db.Teams.AsNoTracking().Where(t => t.Id == teamId).Select(t => new { t.CrewTypeId, t.MemberIds }).FirstOrDefaultAsync(ct);
        if (team?.CrewTypeId is not { } typeId || team.MemberIds.Count == 0) return [];
        var wanted = await db.CrewTypes.AsNoTracking().Where(c => c.Id == typeId && c.IsActive).Select(c => c.QualificationIds).FirstOrDefaultAsync(ct);
        if (wanted is not { Count: > 0 }) return [];
        var needs = await QualificationCheck.MergeAsync(db, wanted, [], ct);
        if (needs.Count == 0) return [];
        var active = (await db.Employees.AsNoTracking().Where(e => e.IsActive && team.MemberIds.Contains(e.Id)).Select(e => e.Id).ToListAsync(ct)).ToHashSet();
        var order = team.MemberIds.Where(active.Contains).ToList();
        var check = await QualificationCheck.CheckAsync(db, needs, order, await QualificationCheck.TodayAsync(db, DateTimeOffset.UtcNow, ct), ct);
        return check.Problems.OrderBy(p => order.IndexOf(p.EmployeeId))
            .Select(p => Translator.T(string.Format(QualificationRules.CrewTypeWarn, p.EmployeeName, p.QualificationName, p.StateText()))).ToList();
    }

    // ---------------- Adding a team's members to work ----------------

    /// <summary>
    /// Gives the work order (loaded with its assignees, open) the team and adds the team's members who work at its site and aren't on it yet. Those a
    /// permit type's qualification blocks on the job day are left off and named; the others go on (a warning-level gap only warns). With
    /// <paramref name="day"/> the planned start is set first and the check is made for that day. Nothing is saved.
    /// </summary>
    internal static async Task<(CrewAddResult Result, IReadOnlyList<Guid> Added)> AddMembersAsync(CmmsDbContext db, WorkOrder w, Guid teamId, DateOnly? day,
        CancellationToken ct) =>
        await AddMembersAsync(db, w, teamId, day, await MembersAtSiteAsync(db, teamId, w.SiteId, ct), ct);

    /// <summary>
    /// The same with the team's members at the job's site already read (<see cref="MembersAtSiteAsync"/>), so a caller giving many jobs of one site
    /// the same team reads them once (area give, 0.42.0).
    /// </summary>
    internal static async Task<(CrewAddResult Result, IReadOnlyList<Guid> Added)> AddMembersAsync(CmmsDbContext db, WorkOrder w, Guid teamId, DateOnly? day,
        IReadOnlyList<Guid> members, CancellationToken ct)
    {
        var candidates = CandidatesOf(w, members);
        if (day is { } start) w.PlannedStart = start;
        CheckResult check = CheckResult.None;
        if (candidates.Count > 0 && await QualificationCheck.AnySetUpAsync(db, ct))
        {
            var jobDay = QualificationRules.JobDay(w.PlannedStart, w.DueDate, await QualificationCheck.TodayAsync(db, DateTimeOffset.UtcNow, ct));
            check = await QualificationCheck.ForWorkOrderAsync(db, w, candidates, jobDay, ct);
        }
        return AddChecked(w, teamId, candidates, check);
    }

    /// <summary>The members (already read, at the job's site) who aren't on the job yet, in the team's order: the people a crew would add.</summary>
    internal static List<Guid> CandidatesOf(WorkOrder w, IReadOnlyList<Guid> members)
    {
        var current = w.Assignees.Select(a => a.EmployeeId).ToHashSet();
        return members.Where(m => !current.Contains(m)).ToList();
    }

    /// <summary>
    /// Gives the job the team and adds <paramref name="candidates"/> (<see cref="CandidatesOf"/>) under <paramref name="check"/>, the qualification
    /// check already made for exactly those people on this job (a batch's <see cref="QualificationCheck.ForManyAsync"/>; <see cref="CheckResult.None"/>
    /// when nothing is set up or nobody lacks anything). Nothing is read and nothing is saved.
    /// </summary>
    internal static (CrewAddResult Result, IReadOnlyList<Guid> Added) AddChecked(WorkOrder w, Guid teamId, List<Guid> candidates, CheckResult check)
    {
        w.TeamId = teamId;
        var blocked = check.Blocked.ToHashSet();
        var leftOff = check.Blocks.OrderBy(p => candidates.IndexOf(p.EmployeeId)).Select(p => p.TeamItem()).ToList();
        var warnings = check.Warns.Where(p => !blocked.Contains(p.EmployeeId)).OrderBy(p => candidates.IndexOf(p.EmployeeId)).Select(p => Translator.T(p.WarnText())).ToList();
        var added = candidates.Where(c => !blocked.Contains(c)).ToList();
        foreach (var id in added) w.Assignees.Add(new WorkOrderAssignee { WorkOrderId = w.Id, EmployeeId = id });
        var message = leftOff.Count == 0 ? null
            : Translator.T(string.Format(QualificationRules.TeamAdded, added.Count, candidates.Count, string.Join("; ", leftOff)));
        return (new CrewAddResult(added.Count, candidates.Count, leftOff, warnings, message), added);
    }

    // ---------------- Hours for the crew ----------------

    /// <summary>The people of a job's crew: those on it and the members of its team (the people hours may be logged for).</summary>
    internal static async Task<HashSet<Guid>> CrewOfAsync(CmmsDbContext db, Guid workOrderId, CancellationToken ct)
    {
        var job = await db.WorkOrders.AsNoTracking().Where(w => w.Id == workOrderId)
            .Select(w => new { w.TeamId, Assignees = w.Assignees.Select(a => a.EmployeeId).ToList() }).FirstOrDefaultAsync(ct);
        if (job is null) return [];
        var crew = job.Assignees.ToHashSet();
        if (job.TeamId is { } team && await db.Teams.AsNoTracking().Where(t => t.Id == team).Select(t => t.MemberIds).FirstOrDefaultAsync(ct) is { Count: > 0 } members)
            crew.UnionWith(members);
        return crew;
    }

    /// <summary>
    /// Whether the lead of the job's team may log hours for <paramref name="target"/> (an active member of that team or someone on the job): the phone,
    /// where a lead has no "log for others" right.
    /// </summary>
    internal static async Task<bool> LeadMayLogAsync(CmmsDbContext db, Guid workOrderId, Guid actor, Guid target, CancellationToken ct)
    {
        var teamId = await db.WorkOrders.AsNoTracking().Where(w => w.Id == workOrderId).Select(w => w.TeamId).FirstOrDefaultAsync(ct);
        if (teamId is not { } team) return false;
        // The team is active and the lead is an active member of it.
        var lead = await db.Teams.AsNoTracking().Where(t => t.Id == team && t.IsActive).Select(t => new { t.LeadEmployeeId, t.MemberIds }).FirstOrDefaultAsync(ct);
        if (lead is null || lead.LeadEmployeeId != actor || !lead.MemberIds.Contains(actor) || !await db.Employees.AnyAsync(e => e.Id == actor && e.IsActive, ct)) return false;
        return (await CrewOfAsync(db, workOrderId, ct)).Contains(target) && await db.Employees.AnyAsync(e => e.Id == target && e.IsActive, ct);
    }

    /// <summary>
    /// Logs the hours of several people of the job's crew: each row at its person's own rates (<see cref="WorkOrderEndpoints.AddLaborAsync"/>'s rule).
    /// Every row is checked first; a bad one means nothing is saved for anyone. A row with hours of its own answers under its own key
    /// (<c>rows[i].hours</c>); the shared values answer once under theirs. Each row is then added as one labour entry is, which checks it again and
    /// starts open work and marks the response (only the first row changes the work order). Nothing is saved here.
    /// </summary>
    internal static async Task<Validator> LogAsync(CmmsDbContext db, ITenantContext ctx, Guid workOrderId, CrewHoursInput input, CancellationToken ct)
    {
        var v = new Validator();
        var rows = input.Rows ?? [];
        if (rows.Count == 0 || rows.Select(r => r.EmployeeId).Distinct().Count() != rows.Count) { v.Add("rows", ChooseCrew); return v; }
        if (rows.Count > MaxRows) { v.Add("rows", string.Format(TooManyRows, MaxRows)); return v; }
        var crew = await CrewOfAsync(db, workOrderId, ct);
        if (rows.Any(r => !crew.Contains(r.EmployeeId))) { v.Add("rows", ChooseCrew); return v; }
        // Every row is checked first; then each goes through the work order's own labour logic (rates, auto-start, response), so nothing differs from one entry.
        var lines = rows.Select(r => new WorkOrderEndpoints.LaborInput(r.EmployeeId, input.WorkDate, r.Hours ?? input.Hours, r.OvertimeHours ?? input.OvertimeHours, input.Notes)).ToList();
        for (var k = 0; k < lines.Count; k++)
        {
            var own = rows[k].Hours is not null || rows[k].OvertimeHours is not null;
            var key = $"rows[{k}].hours";
            v.Merge((await WorkOrderEndpoints.ValidateLaborAsync(lines[k], db, ct)).Item1, field => own && field == "hours" ? key : field);
        }
        if (!v.IsValid) return v;
        foreach (var line in lines) await WorkOrderEndpoints.AddLaborAsync(db, ctx, workOrderId, line, ct);
        return v;
    }
}
