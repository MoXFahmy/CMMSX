using System.Runtime.CompilerServices;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Work;
using FourC.Cmms.Api.Features.Safety;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Qualifications;

/// <summary>
/// One person who doesn't hold a qualification a job needs. Names are in the reader's language; the texts are the English templates of
/// <see cref="QualificationRules"/> filled in (dates through <see cref="Translator.Date"/>), each sentence for <see cref="Translator.T"/> on its own.
/// </summary>
public sealed record QualificationProblem(Guid EmployeeId, string EmployeeName, Guid QualificationId, string QualificationName, QualificationLevel Level,
    string? PermitTypeName, QualificationState State)
{
    /// <summary>"none recorded", "ended on 3 Dec 2026" or "starts on 9 Dec 2026" (English words, the date already in the reader's language).</summary>
    public string StateText() => State switch
    {
        { Status: QualificationStatus.Ended, On: { } ended } => string.Format(QualificationRules.EndedOn, Translator.Date(ended)),
        { Status: QualificationStatus.NotStarted, On: { } starts } => string.Format(QualificationRules.StartsOn, Translator.Date(starts)),
        _ => QualificationRules.NoneRecorded,
    };

    public string BlockText() => string.Format(QualificationRules.Block, EmployeeName, PermitTypeName ?? "", QualificationName, StateText());
    public string WarnText() => string.Format(QualificationRules.Warn, EmployeeName, QualificationName, StateText());
    public string LeftOffText() => string.Format(QualificationRules.LeftOff, EmployeeName, PermitTypeName ?? "", QualificationName, StateText());
    public string BannerText() => string.Format(QualificationRules.Banner, EmployeeName, QualificationName, PermitTypeName ?? "");

    /// <summary>The left-off sentence as an item of a creation note (<see cref="QualificationRules.LeftOffItem"/>: no full stop of its own).</summary>
    public string LeftOffItemText() => string.Format(QualificationRules.LeftOffItem, EmployeeName, PermitTypeName ?? "", QualificationName, StateText());

    /// <summary>The warning as an item of a creation note (<see cref="QualificationRules.WarnItem"/>: no full stop of its own).</summary>
    public string WarnItemText() => string.Format(QualificationRules.WarnItem, EmployeeName, QualificationName, StateText());

    /// <summary>"Ali Hassan: Electrical licence ended on 3 Dec 2026", already in the reader's language (the item shape has no ar.json template).</summary>
    public string IssueItem() => string.Format(QualificationRules.PermitIssueItem, EmployeeName, QualificationName, Translator.T(StateText()));

    /// <summary>"Ali Hassan (Electrical licence: ended on 3 Dec 2026)", already in the reader's language (the item shape has no ar.json template).</summary>
    public string TeamItem() => string.Format(QualificationRules.TeamItem, EmployeeName, QualificationName, Translator.T(StateText()));
}

/// <summary>What a check found: a person may be in it several times, once per qualification they lack.</summary>
public sealed record CheckResult(IReadOnlyList<QualificationProblem> Problems)
{
    public static CheckResult None { get; } = new([]);

    /// <summary>The people who can't be put on the job.</summary>
    public IReadOnlySet<Guid> Blocked => Problems.Where(p => p.Level == QualificationLevel.Block).Select(p => p.EmployeeId).ToHashSet();
    public IEnumerable<QualificationProblem> Blocks => Problems.Where(p => p.Level == QualificationLevel.Block);
    public IEnumerable<QualificationProblem> Warns => Problems.Where(p => p.Level == QualificationLevel.Warn);
}

/// <summary>
/// What the check at creation decided (<see cref="QualificationCheck.AtCreationAsync"/>): the people left off (background), the creation note's
/// items in English, and what to tell whoever made the work.
/// </summary>
internal sealed record CreationCheck(IReadOnlySet<Guid> LeftOff, IReadOnlyList<string> NoteItems, QualificationOutcome Outcome)
{
    public static CreationCheck None { get; } = new(new HashSet<Guid>(), [], QualificationOutcome.None);
}

/// <summary>One row of a batch check (<see cref="QualificationCheck.ForManyAsync"/>): a saved work order and the people being put on it.</summary>
public sealed record CheckJob(WorkOrder WorkOrder, IReadOnlyCollection<Guid> EmployeeIds);

/// <summary>The check's question about a job before (or without) saving it: the work order, or the plan of new work.</summary>
public sealed record QualificationCheckInput(Guid? WorkOrderId, Guid? PmTaskId, Guid? AssetId, Guid? SiteId, List<Guid>? QualificationIds, List<Guid> EmployeeIds, DateOnly? Day);

/// <summary>
/// 0.41.0: who on a job lacks a qualification it needs. A job needs the qualifications of the permit types it requires (Block) and those of its own
/// list (Warn); Block wins; only active qualifications count. Validity is judged on the job day in the organization's time. An organization with no
/// active qualification is answered with one query, asked once a context (<see cref="AnySetUpAsync"/>), and nothing else, and nothing here scans the
/// change tracker for it.
/// </summary>
public static class QualificationCheck
{
    /// <summary>
    /// "The organization has set qualifications up": the gate before every other read. Asked once for the life of a context and remembered
    /// (<see cref="SetUpMemo"/>), so a PM run or a request that makes many work orders in an organization without qualifications pays one query
    /// in all, not one per work order (controller ruling 2). A qualification this context adds, changes or saves is seen: the answer is asked again.
    /// </summary>
    public static async Task<bool> AnySetUpAsync(CmmsDbContext db, CancellationToken ct)
    {
        var memo = SetUp.GetValue(db, SetUpMemo.Watching);
        var tenant = db.CurrentTenantId;
        if (memo.Answer is { } known && memo.Tenant == tenant) return known;
        var any = await db.Qualifications.AnyAsync(q => q.IsActive, ct);
        (memo.Tenant, memo.Answer) = (tenant, any);
        return any;
    }

    private static readonly ConditionalWeakTable<CmmsDbContext, SetUpMemo> SetUp = new();

    /// <summary>
    /// The remembered answer of <see cref="AnySetUpAsync"/> for one context, forgotten whenever the context tracks a <see cref="Qualification"/> or
    /// one changes state (added, modified, saved, deleted): a qualification made in the same request is seen on the next work order. The context is
    /// scoped (AddDbContext, not pooled), so the answer lives no longer than one request or one organization's PM run; a qualification made through
    /// another context meanwhile is seen from the next one. A bulk ExecuteUpdate/ExecuteDelete on qualifications bypasses the tracker; none exists.
    /// </summary>
    private sealed class SetUpMemo
    {
        public Guid? Tenant;
        public bool? Answer;

        public static SetUpMemo Watching(CmmsDbContext db)
        {
            var memo = new SetUpMemo();
            db.ChangeTracker.Tracked += (_, e) => { if (e.Entry.Entity is Qualification) memo.Answer = null; };
            db.ChangeTracker.StateChanged += (_, e) => { if (e.Entry.Entity is Qualification) memo.Answer = null; };
            return memo;
        }
    }

    /// <summary>The organization's date at <paramref name="now"/>.</summary>
    public static async Task<DateOnly> TodayAsync(CmmsDbContext db, DateTimeOffset now, CancellationToken ct) =>
        OrganizationTime.Today(now, await OrganizationTime.ZoneOfAsync(db, ct));

    /// <summary>The day the job is judged on: its planned start, else its due day, else today; never before today.</summary>
    public static async Task<DateOnly> JobDayAsync(CmmsDbContext db, WorkOrder w, DateTimeOffset now, CancellationToken ct) =>
        QualificationRules.JobDay(w.PlannedStart, w.DueDate, await TodayAsync(db, now, ct));

    /// <summary>
    /// What the work order needs. Saved work (<paramref name="unsavedTypeIds"/> null): its own list and its requirements, read lifted
    /// (<see cref="QualificationRows.LoadAsync"/>). A work order being made in this request: its own list is <c>w.QualificationIds</c> and its
    /// requirements are <paramref name="unsavedTypeIds"/>, which the caller knows (at creation <see cref="SafetyCopyResult.TypeIds"/>); the change
    /// tracker is never read, so the cost doesn't grow with what a long-lived context tracks. Empty at once, after one query, when the organization
    /// has no active qualification.
    /// </summary>
    public static async Task<IReadOnlyList<QualificationNeed>> NeedsAsync(CmmsDbContext db, WorkOrder w, CancellationToken ct,
        IReadOnlyCollection<Guid>? unsavedTypeIds = null)
    {
        if (!await AnySetUpAsync(db, ct)) return [];
        var tenantId = w.TenantId != Guid.Empty ? w.TenantId : db.CurrentTenantId ?? Guid.Empty;
        if (unsavedTypeIds is null)
        {
            var rows = await QualificationRows.LoadAsync(db, tenantId, w.Id, ct);
            return await MergeAsync(db, rows.Own, rows.PermitTypes, ct);
        }
        return await MergeAsync(db, w.QualificationIds ?? [], await QualificationRows.TypesAsync(db, tenantId, unsavedTypeIds, ct), ct);
    }

    /// <summary>
    /// What new work would need before it is saved: the template's list and <paramref name="own"/> (Warn), and the qualifications of the permit types
    /// the safety copy would require (Block, <see cref="SafetyPlans.PlannedTypeIdsAsync(CmmsDbContext, Guid?, Guid?, CancellationToken)"/>; leave
    /// <paramref name="assetId"/> out for a round).
    /// </summary>
    public static async Task<IReadOnlyList<QualificationNeed>> NeedsForPlanAsync(CmmsDbContext db, Guid? pmTaskId, Guid? assetId, IReadOnlyCollection<Guid> own,
        CancellationToken ct)
    {
        if (!await AnySetUpAsync(db, ct)) return [];
        var template = pmTaskId is { } tid ? await db.PmTasks.AsNoTracking().Where(t => t.Id == tid).Select(t => t.QualificationIds).FirstOrDefaultAsync(ct) : null;
        var types = await QualificationRows.TypesAsync(db, db.CurrentTenantId ?? Guid.Empty, await SafetyPlans.PlannedTypeIdsAsync(db, pmTaskId, assetId, ct), ct);
        return await MergeAsync(db, (template ?? []).Concat(own).Distinct().ToList(), types, ct);
    }

    /// <summary>
    /// What several new single-asset work orders would need between them (a group PM's children, F12), each <c>(template, asset)</c>: the templates'
    /// lists (Warn) and the permit types each copy would require from its template's and its asset's plans (Block,
    /// <see cref="SafetyPlans.PlannedTypeIdsOfManyAsync"/>), merged as one. A fixed number of queries whatever the number of work orders.
    /// </summary>
    public static async Task<IReadOnlyList<QualificationNeed>> NeedsForPlansAsync(CmmsDbContext db, IReadOnlyCollection<(Guid PmTaskId, Guid AssetId)> plans,
        CancellationToken ct)
    {
        if (plans.Count == 0 || !await AnySetUpAsync(db, ct)) return [];
        var templateIds = plans.Select(p => p.PmTaskId).Distinct().ToList();
        var lists = await db.PmTasks.AsNoTracking().Where(t => templateIds.Contains(t.Id)).Select(t => t.QualificationIds).ToListAsync(ct);
        var types = await QualificationRows.TypesAsync(db, db.CurrentTenantId ?? Guid.Empty, await SafetyPlans.PlannedTypeIdsOfManyAsync(db, plans, ct), ct);
        return await MergeAsync(db, lists.SelectMany(l => l ?? []).Distinct().ToList(), types, ct);
    }

    /// <summary>The needs of a list and some permit types: <see cref="QualificationRules.Merge"/> over the qualifications among them that are active.</summary>
    internal static async Task<IReadOnlyList<QualificationNeed>> MergeAsync(CmmsDbContext db, IReadOnlyCollection<Guid> own, IReadOnlyList<PermitTypeNeed> types,
        CancellationToken ct)
    {
        var ids = own.Concat(types.SelectMany(t => t.QualificationIds)).Distinct().ToList();
        if (ids.Count == 0) return [];
        var active = (await db.Qualifications.AsNoTracking().Where(q => ids.Contains(q.Id) && q.IsActive).Select(q => q.Id).ToListAsync(ct)).ToHashSet();
        return QualificationRules.Merge(own, types.Select(t => (t.PermitTypeId, t.QualificationIds)), active);
    }

    /// <summary>
    /// Who of <paramref name="employeeIds"/> lacks a need on <paramref name="day"/>. Nothing is read when there is no need or no one; otherwise only those
    /// people's records of those qualifications, and the names of what is missing. People who are no employee of the organization are left out.
    /// </summary>
    public static async Task<CheckResult> CheckAsync(CmmsDbContext db, IReadOnlyList<QualificationNeed> needs, IReadOnlyCollection<Guid> employeeIds, DateOnly day,
        CancellationToken ct)
    {
        if (needs.Count == 0 || employeeIds.Count == 0) return CheckResult.None;
        var people = employeeIds.Distinct().ToList();
        var records = await RecordsAsync(db, people, needs.Select(n => n.QualificationId).Distinct().ToList(), ct);
        var gaps = QualificationRules.Gaps(needs, records, people, day);
        if (gaps.Count == 0) return CheckResult.None;
        var name = await NamerAsync(db, gaps, null, ct);
        var problems = gaps.Select(name).OfType<QualificationProblem>().ToList();
        return problems.Count == 0 ? CheckResult.None : new CheckResult(problems);
    }

    /// <summary>
    /// The check of many saved work orders at once (bulk and a group's "add people"): for each, who of its people lacks a need of that work order on
    /// its job day (<see cref="QualificationRules.JobDay"/> of its planned start and due day as they stand). A fixed number of queries whatever the
    /// number of rows: one when the organization has set nothing up (<see cref="AnySetUpAsync"/>, asked once a context); otherwise the requirements of
    /// every row (read lifted, <see cref="QualificationRows.LoadManyAsync"/>), the active qualifications among them, the organization's date, the
    /// people's records of them and one naming pass. The change tracker is never read. Only rows where someone lacks something are in the answer.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, CheckResult>> ForManyAsync(CmmsDbContext db, IReadOnlyList<CheckJob> jobs, DateTimeOffset now, CancellationToken ct)
    {
        var none = new Dictionary<Guid, CheckResult>();
        var asked = jobs.Where(j => j.EmployeeIds.Count > 0).ToList();
        if (asked.Count == 0) return none;
        var tenantId = TenantOf(asked);
        if (!await AnySetUpAsync(db, ct)) return none;
        var rows = await QualificationRows.LoadManyAsync(db, tenantId, asked.Select(j => j.WorkOrder.Id).ToList(), ct);
        var ids = rows.Values.SelectMany(r => r.Own.Concat(r.PermitTypes.SelectMany(t => t.QualificationIds))).Distinct().ToList();
        if (ids.Count == 0) return none;
        var active = (await db.Qualifications.AsNoTracking().Where(q => ids.Contains(q.Id) && q.IsActive).Select(q => q.Id).ToListAsync(ct)).ToHashSet();
        var needing = asked.Where(j => rows.ContainsKey(j.WorkOrder.Id))
            .Select(j => (Job: j, Rows: rows[j.WorkOrder.Id]))
            .Select(x => (x.Job, x.Rows, Needs: QualificationRules.Merge(x.Rows.Own, x.Rows.PermitTypes.Select(t => (t.PermitTypeId, t.QualificationIds)), active)))
            .Where(x => x.Needs.Count > 0).ToList();
        if (needing.Count == 0) return none;

        var today = await TodayAsync(db, now, ct);
        var people = needing.SelectMany(x => x.Job.EmployeeIds).Distinct().ToList();
        var records = (await RecordsAsync(db, people, needing.SelectMany(x => x.Needs.Select(n => n.QualificationId)).Distinct().ToList(), ct)).ToLookup(r => r.EmployeeId);
        var found = needing
            .Select(x => (x.Job, x.Rows, Gaps: QualificationRules.Gaps(x.Needs, x.Job.EmployeeIds.Distinct().SelectMany(e => records[e]).ToList(), x.Job.EmployeeIds,
                QualificationRules.JobDay(x.Job.WorkOrder.PlannedStart, x.Job.WorkOrder.DueDate, today))))
            .Where(x => x.Gaps.Count > 0).ToList();
        if (found.Count == 0) return none;

        // The permit types' names came with the rows: nothing more is read for them.
        var typeNames = found.SelectMany(x => x.Rows.PermitTypes).DistinctBy(t => t.PermitTypeId).ToDictionary(t => t.PermitTypeId, t => Bilingual.Pick(t.Name, t.NameAr));
        var name = await NamerAsync(db, found.SelectMany(x => x.Gaps).ToList(), typeNames, ct);
        var answer = new Dictionary<Guid, CheckResult>();
        foreach (var (job, _, gaps) in found)
            if (gaps.Select(name).OfType<QualificationProblem>().ToList() is { Count: > 0 } problems) answer[job.WorkOrder.Id] = new CheckResult(problems);
        return answer;
    }

    /// <summary>
    /// The organization of a batch, from its saved work orders (as <see cref="NeedsAsync"/> takes a work order's own, not the context's): a batch spans
    /// one organization, so work of several, or not saved to one, is a programming error rather than nothing to check.
    /// </summary>
    private static Guid TenantOf(IReadOnlyCollection<CheckJob> jobs) =>
        jobs.Select(j => j.WorkOrder.TenantId).Distinct().ToList() is [var one] && one != Guid.Empty
            ? one
            : throw new InvalidOperationException("A batch qualification check needs saved work orders of one organization.");

    /// <summary>The records of <paramref name="people"/> for <paramref name="qualificationIds"/>, in one query.</summary>
    private static Task<List<QualificationRecord>> RecordsAsync(CmmsDbContext db, List<Guid> people, List<Guid> qualificationIds, CancellationToken ct) =>
        db.EmployeeQualifications.AsNoTracking().Where(r => people.Contains(r.EmployeeId) && qualificationIds.Contains(r.QualificationId))
            .Select(r => new QualificationRecord(r.EmployeeId, r.QualificationId, r.IssuedOn, r.ExpiresOn)).ToListAsync(ct);

    /// <summary>
    /// Names what <paramref name="gaps"/> are about in the reader's language: the people and the qualifications (one query each), and the permit types
    /// from <paramref name="typeNames"/> when the caller has them, else one more query. A gap of someone who is no employee of the organization is named null.
    /// </summary>
    private static async Task<Func<QualificationGap, QualificationProblem?>> NamerAsync(CmmsDbContext db, IReadOnlyCollection<QualificationGap> gaps,
        IReadOnlyDictionary<Guid, string>? typeNames, CancellationToken ct)
    {
        var who = gaps.Select(g => g.EmployeeId).Distinct().ToList();
        var names = await db.Employees.AsNoTracking().Where(e => who.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var lacking = gaps.Select(g => g.QualificationId).Distinct().ToList();
        var qualifications = await db.Qualifications.AsNoTracking().Where(q => lacking.Contains(q.Id))
            .ToDictionaryAsync(q => q.Id, q => Bilingual.Pick(q.Name, q.NameAr), ct);
        var typeIds = gaps.Select(g => g.PermitTypeId).OfType<Guid>().Distinct().ToList();
        var types = typeNames ?? (typeIds.Count == 0 ? new Dictionary<Guid, string>()
            : (await QualificationRows.TypesAsync(db, db.CurrentTenantId ?? Guid.Empty, typeIds, ct)).ToDictionary(t => t.PermitTypeId, t => Bilingual.Pick(t.Name, t.NameAr)));
        return g => names.TryGetValue(g.EmployeeId, out var person)
            ? new QualificationProblem(g.EmployeeId, person, g.QualificationId, qualifications.GetValueOrDefault(g.QualificationId) ?? "", g.Level,
                g.PermitTypeId is { } t ? types.GetValueOrDefault(t) : null, g.State)
            : null;
    }

    /// <summary>Who of <paramref name="employeeIds"/> lacks a need of the work order (<see cref="NeedsAsync"/>, with the same <paramref name="unsavedTypeIds"/>).</summary>
    public static async Task<CheckResult> ForWorkOrderAsync(CmmsDbContext db, WorkOrder w, IReadOnlyCollection<Guid> employeeIds, DateOnly day, CancellationToken ct,
        IReadOnlyCollection<Guid>? unsavedTypeIds = null) =>
        employeeIds.Count == 0 ? CheckResult.None : await CheckAsync(db, await NeedsAsync(db, w, ct, unsavedTypeIds), employeeIds, day, ct);

    /// <summary>
    /// The check of a work order being made (B1, <c>WorkOrderEndpoints.CreateAsync</c>), after its safety copy: its own list and the permit types the
    /// copy required (<paramref name="typeIds"/>, <see cref="SafetyCopyResult.TypeIds"/>; the change tracker is never read), on <paramref name="day"/>,
    /// for its assignees only (team members who aren't assigned aren't checked). Nobody assigned, nothing set up or nothing needed: <see cref="CreationCheck.None"/>.
    /// <list type="bullet">
    /// <item><see cref="CheckMode.Person"/>: anyone a permit type blocks refuses the whole create (<see cref="QualificationBlockedException"/>, the
    /// sentences in the reader's language); otherwise the warnings for the answer. No note.</item>
    /// <item><see cref="CheckMode.Background"/>: the blocked are left off and the note's items say why, in English with English names
    /// (<see cref="QualificationRules.LeftOffItem"/>, then <see cref="QualificationRules.WarnItem"/> for the people kept); with <paramref name="answer"/>,
    /// also the full sentences in the reader's language for whoever answers someone (the phone).</item>
    /// </list>
    /// </summary>
    internal static async Task<CreationCheck> AtCreationAsync(CmmsDbContext db, WorkOrder w, IReadOnlyCollection<Guid> typeIds, DateOnly day, CheckMode mode,
        bool answer, CancellationToken ct)
    {
        var people = w.Assignees.Select(a => a.EmployeeId).Distinct().ToList();
        if (people.Count == 0) return CreationCheck.None;
        var needs = await NeedsAsync(db, w, ct, typeIds);
        if (needs.Count == 0) return CreationCheck.None;

        if (mode == CheckMode.Person)
        {
            var mine = await CheckAsync(db, needs, people, day, ct);
            if (mine.Blocks.Any()) throw new QualificationBlockedException(mine.Blocks.Select(p => p.BlockText()).ToList());
            return mine.Problems.Count == 0 ? CreationCheck.None
                : new CreationCheck(new HashSet<Guid>(), [], new QualificationOutcome(mine.Warns.Select(p => p.WarnText()).ToList(), []));
        }

        // The stored note is English whatever the request's language (a phone or a PM run started by an Arabic reader): the check's names and the
        // items' words and dates are all made inside the English scope (the items call Translator.Date through StateText).
        CheckResult english;
        IReadOnlySet<Guid> leftOff;
        List<string> items;
        using (Translator.Use(Languages.English))
        {
            english = await CheckAsync(db, needs, people, day, ct);
            if (english.Problems.Count == 0) return CreationCheck.None;
            leftOff = english.Blocked;
            items = english.Blocks.Select(p => p.LeftOffItemText())
                .Concat(english.Warns.Where(p => !leftOff.Contains(p.EmployeeId)).Select(p => p.WarnItemText())).ToList();
        }
        var outcome = QualificationOutcome.None;
        if (answer)
        {
            var read = Translator.CurrentLanguage == Languages.English ? english : await CheckAsync(db, needs, people, day, ct);
            outcome = new QualificationOutcome(read.Warns.Where(p => !leftOff.Contains(p.EmployeeId)).Select(p => p.WarnText()).ToList(),
                read.Blocks.Select(p => p.LeftOffText()).ToList());
        }
        return new CreationCheck(leftOff, items, outcome);
    }

    /// <summary>
    /// A creation note with the check's items: <see cref="QualificationRules.CheckedNote"/> alone, or <see cref="QualificationRules.CheckedAfterNote"/>
    /// after the note the work was made with. Whole items are dropped from the end until it fits <paramref name="max"/> (the note column's 2,000
    /// characters); the note as it was when none fits, or when there is none.
    /// </summary>
    internal static string? CreationNote(string? note, IReadOnlyList<string> items, int max = 2000)
    {
        for (var count = items.Count; count > 0; count--)
        {
            var joined = string.Join("; ", items.Take(count));
            var full = note is null ? string.Format(QualificationRules.CheckedNote, joined) : string.Format(QualificationRules.CheckedAfterNote, note, joined);
            if (full.Length <= max) return full;
        }
        return note;
    }

    /// <summary>A list as a work order keeps it: each id once, in order, and null for none.</summary>
    internal static List<Guid>? Union(IEnumerable<IEnumerable<Guid>?> lists)
    {
        var ids = lists.SelectMany(l => l ?? []).Distinct().ToList();
        return ids.Count == 0 ? null : ids;
    }

    /// <summary>
    /// The work order page's part (C6): what the work needs and why (its template, added by hand, or a permit type it requires), who on it lacks a
    /// need on its job day, and the banner for the first person a permit type blocks. Open work only for the people; one query with nothing set up.
    /// </summary>
    internal static async Task<object> DetailAsync(CmmsDbContext db, WorkOrder w, DateTimeOffset now, CancellationToken ct)
    {
        // OwnIds is the work order's own list exactly as stored (inactive ids and ones a permit type also needs included): the list PUT /qualifications replaces.
        var own = (IReadOnlyList<Guid>)(w.QualificationIds ?? []);
        var nothing = new { Needed = Array.Empty<object>(), Gaps = Array.Empty<object>(), Banner = (string?)null, OwnIds = own };
        if (!await AnySetUpAsync(db, ct)) return nothing;
        var rows = await QualificationRows.LoadAsync(db, w.TenantId, w.Id, ct);
        var needs = await MergeAsync(db, rows.Own, rows.PermitTypes, ct);
        if (needs.Count == 0) return nothing;

        var ids = needs.Select(n => n.QualificationId).ToList();
        var names = await db.Qualifications.AsNoTracking().Where(q => ids.Contains(q.Id)).ToDictionaryAsync(q => q.Id, q => Bilingual.Pick(q.Name, q.NameAr), ct);
        var template = needs.Any(n => n.Level == QualificationLevel.Warn) && w.PmTaskId is { } tid
            ? await db.PmTasks.AsNoTracking().Where(t => t.Id == tid).Select(t => t.QualificationIds).FirstOrDefaultAsync(ct) : null;
        var types = rows.PermitTypes.ToDictionary(t => t.PermitTypeId);
        var needed = needs.Select(n => new
        {
            Id = n.QualificationId, Name = names.GetValueOrDefault(n.QualificationId), Level = Level(n.Level),
            Source = n.Level == QualificationLevel.Block ? "permitType" : template?.Contains(n.QualificationId) == true ? "template" : "added",
            PermitType = n.PermitTypeId is { } t && types.TryGetValue(t, out var type) ? new { Id = t, Name = Bilingual.Pick(type.Name, type.NameAr) } : null,
        }).ToList();

        var people = w.Assignees.Select(a => a.EmployeeId).ToList();
        var check = WorkOrderWorkflow.IsActive(w.Status) && people.Count > 0
            ? await CheckAsync(db, needs, people, await JobDayAsync(db, w, now, ct), ct) : CheckResult.None;
        var gaps = check.Problems.Select(p => new
        {
            p.EmployeeId, p.QualificationId, Level = Level(p.Level), Text = Translator.T(p.Level == QualificationLevel.Block ? p.BlockText() : p.WarnText()),
        }).ToList();
        var banner = check.Blocks.FirstOrDefault() is { } first ? Translator.T(first.BannerText()) : null;
        return new { Needed = needed, Gaps = gaps, Banner = banner, OwnIds = own };
    }

    private static string Level(QualificationLevel level) => level == QualificationLevel.Block ? "block" : "warn";

    // ---------------- POST /qualifications/check ----------------

    /// <summary>At most this many people per check (the existing "Choose at most {0} people." text).</summary>
    internal const int MaxCheckedPeople = 100;
    private const string TooManyPeople = "Choose at most {0} people.";

    /// <summary>
    /// The check before saving (the work order form, the assign dialogs): for each person, "block", "warn" or null and the sentences, in the reader's
    /// language. With a work order (found through the person's own filter): its saved requirements, its own list replaced by <c>QualificationIds</c>
    /// when given. Without: the plan of new work (the template, the asset and <c>QualificationIds</c>); the asset is found through the person's own
    /// filter, on <c>SiteId</c> (the new work's site) when given, so no one reads the plan of an asset they can't see. The day is <c>Day</c> when
    /// given, else the work order's job day, else today; never before today. At most <see cref="MaxCheckedPeople"/> people.
    /// </summary>
    internal static void MapCheck(RouteGroupBuilder api)
    {
        api.MapPost("/qualifications/check", async (QualificationCheckInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var listed = i.QualificationIds?.Distinct().ToList();
            var people = (i.EmployeeIds ?? []).Distinct().ToList();
            var w = i.WorkOrderId is { } workOrderId ? await db.WorkOrders.AsNoTracking().FirstOrDefaultAsync(x => x.Id == workOrderId, ct) : null;
            if (i.WorkOrderId is not null && w is null) return Results.NotFound();
            if (w is null && i.SiteId is { } siteId && !await db.Sites.AnyAsync(x => x.Id == siteId, ct)) return Results.NotFound();
            if (w is null && i.AssetId is { } assetId && !await db.Assets.AnyAsync(x => x.Id == assetId && (i.SiteId == null || x.SiteId == i.SiteId), ct))
                return Results.NotFound();

            var v = new Validator();
            // More than 10 only when the list adds to a work order's longer saved one (a round's copy may hold more); a removal is never refused.
            if (listed is { Count: > QualificationEndpoints.MaxListed } && listed.Except(w?.QualificationIds ?? []).Any())
                v.Add("qualificationIds", QualificationRules.TooManyListed);
            if (people.Count > MaxCheckedPeople) v.Add("employeeIds", string.Format(TooManyPeople, MaxCheckedPeople));
            if (!v.IsValid) return v.Problem();

            var now = DateTimeOffset.UtcNow;
            var today = await TodayAsync(db, now, ct);
            IReadOnlyList<QualificationNeed> needs;
            DateOnly day;
            if (w is not null)
            {
                if (await AnySetUpAsync(db, ct))
                {
                    var rows = await QualificationRows.LoadAsync(db, w.TenantId, w.Id, ct);
                    needs = await MergeAsync(db, listed ?? [.. rows.Own], rows.PermitTypes, ct);
                }
                else needs = [];
                day = i.Day is { } d ? QualificationRules.JobDay(d, null, today) : QualificationRules.JobDay(w.PlannedStart, w.DueDate, today);
            }
            else
            {
                needs = await NeedsForPlanAsync(db, i.PmTaskId, i.AssetId, listed ?? [], ct);
                day = QualificationRules.JobDay(i.Day, null, today);
            }

            var check = await CheckAsync(db, needs, people, day, ct);
            return Results.Ok(new
            {
                Day = day,
                People = people.Select(id =>
                {
                    var blocks = check.Blocks.Where(p => p.EmployeeId == id).ToList();
                    var warns = check.Warns.Where(p => p.EmployeeId == id).ToList();
                    return new
                    {
                        EmployeeId = id,
                        Level = blocks.Count > 0 ? "block" : warns.Count > 0 ? "warn" : null,
                        Messages = blocks.Select(p => Translator.T(p.BlockText())).Concat(warns.Select(p => Translator.T(p.WarnText()))).ToList(),
                    };
                }).ToList(),
            });
        }).WithTags("Qualifications").RequirePermission(Permissions.WorkOrdersView);
    }
}
