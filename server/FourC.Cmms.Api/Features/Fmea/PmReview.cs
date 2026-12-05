using System.Globalization;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Fmea;

/// <summary>How many of the person's PMs got each suggestion, over all of them (whatever the list shows).</summary>
public sealed record PmReviewCounts(int GetDone, int Shorten, int Lengthen, int None, int TooNew);

/// <summary>
/// One PM of the review. <c>Compliance</c> is on-time visits out of every visit that fell due (null when none did); <c>CompletedVisits</c> the visits done,
/// on time or late; <c>Findings</c> its work orders that found a problem; <c>LinkedBreakdowns</c> the breakdowns that count against it. The suggested
/// interval is set for Shorten and Lengthen only; <c>RowVersion</c> goes back with Apply.
/// </summary>
public sealed record PmReviewRow(Guid ScheduleId, string Code, string Name, string SiteName, string? TemplateName, int AssetsCovered, int Frequency, FrequencyUnit Unit,
    int? SuggestedFrequency, FrequencyUnit? SuggestedUnit, ReviewSuggestion Suggestion, decimal? Compliance, int CompletedVisits, int Findings, int LinkedBreakdowns,
    List<string> Reasons, string RowVersion);

/// <summary><c>Total</c> counts the rows the filter keeps (all pages).</summary>
public sealed record PmReviewResponse(PmReviewCounts Counts, int Total, List<PmReviewRow> Rows);

/// <summary>The interval to give the PM; <c>RowVersion</c> is the one the review showed (left out = no check).</summary>
public sealed record PmReviewApplyInput(int Frequency, FrequencyUnit Unit, string? RowVersion = null);

/// <summary>
/// The PM review (0.39.0): each active fixed-interval PM the person can see, judged on its own last 12 months — visits done on time, visits that found
/// a problem, and breakdowns on the assets it covers that its template is meant to prevent — with a suggestion (<see cref="FmeaMath.Review"/>) and its reasons.
/// A planner applies a suggested interval; nothing else of the PM changes. Everything runs under the person's site filter (no lift): a handful of queries
/// for all PMs at once, joined in memory by schedule id.
/// </summary>
public static class PmReview
{
    public const int MaxPageSize = 100;
    /// <summary>Asset numbers or failure mode names written out in a reason before "and N more".</summary>
    private const int Listed = 3;

    internal const string ChooseSuggestion = "Choose a suggestion from the list.";
    internal const string OnlyFixedInterval = "Only fixed-interval PMs can be changed here.";
    internal const string Stale = "This PM was changed since the review was worked out. Reload.";
    internal const string AtLeastOne = "The interval must be at least 1.";
    internal const string FrequencyRange = "Frequency must be between 1 and 1000.";
    internal const string ChooseUnit = "Choose a unit.";

    internal const string LinkedMany = "{0} breakdowns on {1} linked to {2}, which this PM's template addresses.";
    internal const string LinkedOne = "1 breakdown on {1} linked to {2}, which this PM's template addresses.";
    internal const string UnlinkedMany = "{0} breakdowns on its assets. No failure mode is linked to this PM's template, so every breakdown counts.";
    internal const string UnlinkedOne = "1 breakdown on its assets. No failure mode is linked to this PM's template, so every breakdown counts.";
    internal const string OnTimeShare = "{0} of {1} PMs done on time ({2}%).";
    internal const string FindingsMany = "{0} PMs found a problem.";
    internal const string FindingsOne = "1 PM found a problem.";
    internal const string GetDoneFirst = "Get the PMs done on time first: breakdowns go on while PMs are late or missed.";
    internal const string SuggestEvery = "Suggest every {0} instead of every {1}.";
    internal const string AlreadyDaily = "This PM is already daily.";
    internal const string AlreadyFiveYears = "This PM is already every 5 years.";
    internal const string AlreadyFiveYearsOrLonger = "This PM is already every 5 years or longer.";
    internal const string SpreadCantShorten = "Its work is spread over {0} parts, so the interval can't be made shorter.";
    internal const string TooNewOne = "Too new to review: 1 PM due since it started.";
    internal const string TooNewMany = "Too new to review: {0} PMs due since it started.";
    internal const string AndMore = "{0} and {1} more";

    public static void Map(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/pm-review").WithTags("PM review");

        g.MapGet("/", async (Guid? siteId, string? suggestion, int? page, int? pageSize, CmmsDbContext db, CancellationToken ct) =>
        {
            if (!TryWanted(suggestion, out var wanted)) return Results.Problem(title: Translator.T(ChooseSuggestion), statusCode: 400);
            var size = Math.Clamp(pageSize ?? MaxPageSize, 1, MaxPageSize);
            return Results.Ok(await ReviewAsync(db, siteId, wanted, Math.Max(1, page ?? 1), size, ct));
        }).RequirePermission(Permissions.PmView);

        g.MapPost("/{scheduleId:guid}/apply", async (Guid scheduleId, PmReviewApplyInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var s = await db.PmSchedules.FirstOrDefaultAsync(x => x.Id == scheduleId, ct);
            if (s is null) return Results.NotFound();
            if (s.Type != PmScheduleType.FixedInterval) return Results.Problem(title: Translator.T(OnlyFixedInterval), statusCode: 400);
            if (!Enum.IsDefined(input.Unit)) return Results.Problem(title: Translator.T(ChooseUnit), statusCode: 400);
            if (input.Frequency < 1) return Results.Problem(title: Translator.T(AtLeastOne), statusCode: 400);
            if (input.Frequency > FmeaEndpoints.MaxFrequency) return Results.Problem(title: Translator.T(FrequencyRange), statusCode: 400);
            if (TooShortForSpread(s.SpreadParts, input.Frequency, input.Unit))
            {
                var spread = string.Format(CultureInfo.InvariantCulture, Translator.T(PmEndpoints.SpreadDays), PmEndpoints.ShortestPeriodDays(input.Frequency, input.Unit));
                return Results.Problem(title: spread, statusCode: 400);
            }
            if (input.RowVersion is not null)
            {
                var seen = input.RowVersion.ToVersion();
                if (!s.RowVersion.AsSpan().SequenceEqual(seen)) return Results.Problem(title: Translator.T(Stale), statusCode: 409);
                db.Entry(s).Property(x => x.RowVersion).OriginalValue = seen; // and an edit between this read and the save still answers 409
            }
            s.Frequency = input.Frequency;
            s.Unit = input.Unit;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Problem(title: Translator.T(Stale), statusCode: 409); }
            return Results.Ok(new { id = s.Id });
        }).RequirePermission(Permissions.PmManage);
    }

    /// <summary>
    /// The interval is too short for the PM's even spread, which needs a day for each part (the rule of <c>PmScheduleRules</c>): Apply refuses it,
    /// so the review never suggests it, and the PM stays valid for its own editor.
    /// </summary>
    private static bool TooShortForSpread(int? spreadParts, int frequency, FrequencyUnit unit) =>
        spreadParts is >= 2 && spreadParts > PmEndpoints.ShortestPeriodDays(frequency, unit);

    private static readonly ReviewSuggestion[] Pressing = [ReviewSuggestion.GetDone, ReviewSuggestion.Shorten, ReviewSuggestion.Lengthen];

    /// <summary>The suggestions the list keeps: none given = the three that ask for action; "all" = every row (null).</summary>
    internal static bool TryWanted(string? text, out IReadOnlyCollection<ReviewSuggestion>? wanted)
    {
        wanted = null;
        switch (text?.Trim().ToLowerInvariant())
        {
            case null or "": wanted = Pressing; return true;
            case "all": return true;
            case "getdone": wanted = [ReviewSuggestion.GetDone]; return true;
            case "shorten": wanted = [ReviewSuggestion.Shorten]; return true;
            case "lengthen": wanted = [ReviewSuggestion.Lengthen]; return true;
            default: return false;
        }
    }

    /// <summary>Get done, shorten, lengthen, none, too new: the order of the list.</summary>
    private static int Rank(ReviewSuggestion s) => s switch
    {
        ReviewSuggestion.GetDone => 0,
        ReviewSuggestion.Shorten => 1,
        ReviewSuggestion.Lengthen => 2,
        ReviewSuggestion.None => 3,
        _ => 4,
    };

    /// <summary>Every visible PM is worked out, the counts taken over all of them, then the list is filtered and paged.</summary>
    internal static async Task<PmReviewResponse> ReviewAsync(CmmsDbContext db, Guid? siteId, IReadOnlyCollection<ReviewSuggestion>? wanted, int page, int pageSize,
        CancellationToken ct)
    {
        var all = await RowsAsync(db, siteId, ct);
        var counts = new PmReviewCounts(all.Count(r => r.Suggestion == ReviewSuggestion.GetDone), all.Count(r => r.Suggestion == ReviewSuggestion.Shorten),
            all.Count(r => r.Suggestion == ReviewSuggestion.Lengthen), all.Count(r => r.Suggestion == ReviewSuggestion.None), all.Count(r => r.Suggestion == ReviewSuggestion.TooNew));
        var kept = all.Where(r => wanted is null || wanted.Contains(r.Suggestion)).OrderBy(r => Rank(r.Suggestion)).ThenBy(r => r.Code, StringComparer.Ordinal).ToList();
        return new PmReviewResponse(counts, kept.Count, kept.Skip((page - 1) * pageSize).Take(pageSize).ToList());
    }

    /// <param name="Imported">Brought in from 4CSQL with its history (<c>LegacyRef</c> set): its window does not wait for the day it was saved in CMX.</param>
    private sealed record PmFacts(Guid Id, string Code, string Name, string? NameAr, Guid SiteId, Guid? AssetId, Guid? AssetGroupId, Guid PmTaskId, int Frequency,
        FrequencyUnit Unit, int? SpreadParts, DateOnly StartDate, DateTimeOffset CreatedAt, bool Imported, byte[] RowVersion);

    private sealed record AssetFacts(Guid Id, string Number, Guid SiteId, AssetStatus Status, Criticality Criticality);

    private sealed record PmWork(Guid PmId, Guid Id, Guid? GroupId, DateOnly Due, DateTimeOffset? CompletedAt, WorkOrderStatus Status, bool Finding);

    private sealed record ModeLink(Guid TemplateId, Guid ModeId, string Name, string? NameAr, byte Severity);

    private sealed record BreakdownFacts(Guid AssetId, Guid? FailureCodeId, DateTimeOffset CreatedAt);

    /// <summary>
    /// The review of every active fixed-interval PM the person can see, in twelve queries whatever the number of PMs: the time zone, the PMs, their sites,
    /// extra templates, round assets, group members, the listed assets, the templates, the failure modes linked to them and their cause codes, the PMs' work
    /// orders due in the year and the breakdowns on their assets in the year. No list is sent as parameters: each query narrows by a subquery on the PMs.
    /// </summary>
    private static async Task<List<PmReviewRow>> RowsAsync(CmmsDbContext db, Guid? siteId, CancellationToken ct)
    {
        var zone = await OrganizationTime.ZoneOfAsync(db, ct);
        var tz = Sla.Zone(zone);
        var today = OrganizationTime.Today(DateTimeOffset.UtcNow, zone);
        var yearStart = today.AddDays(-364);
        var yearFrom = DowntimeMath.Midnight(yearStart, tz);
        var end = DowntimeMath.Midnight(today.AddDays(1), tz);

        // The PMs reviewed, under the person's site filter; every query below narrows by them, so it keeps that filter.
        var pms = db.PmSchedules.AsNoTracking().Where(p => p.IsActive && p.Type == PmScheduleType.FixedInterval);
        if (siteId is { } only) pms = pms.Where(p => p.SiteId == only);
        var pmIds = pms.Select(p => p.Id);

        var list = await pms.Select(p => new PmFacts(p.Id, p.Code, p.Name, p.NameAr, p.SiteId, p.AssetId, p.AssetGroupId, p.PmTaskId, p.Frequency, p.Unit, p.SpreadParts, p.StartDate,
            p.CreatedAt, p.LegacyRef != null, p.RowVersion)).ToListAsync(ct);
        if (list.Count == 0) return [];

        var sites = await db.Sites.AsNoTracking().Where(s => pms.Select(p => p.SiteId).Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var extras = (await db.PmScheduleTasks.AsNoTracking().Where(t => pmIds.Contains(t.PmScheduleId)).Select(t => new { t.PmScheduleId, t.PmTaskId }).ToListAsync(ct))
            .ToLookup(t => t.PmScheduleId, t => t.PmTaskId);
        var rounds = (await db.PmScheduleAssets.AsNoTracking().Where(a => pmIds.Contains(a.PmScheduleId)).Select(a => new { a.PmScheduleId, a.AssetId, a.Sequence })
            .ToListAsync(ct)).ToLookup(a => a.PmScheduleId);
        // A group PM covers its active group's members today (the membership generation uses).
        var members = (await (from p in pms
                              join grp in db.AssetGroups on p.AssetGroupId equals (Guid?)grp.Id
                              where grp.IsActive
                              join m in db.AssetGroupMembers on grp.Id equals m.AssetGroupId
                              select new { PmId = p.Id, m.AssetId }).ToListAsync(ct)).ToLookup(m => m.PmId, m => m.AssetId);

        // Every asset any of the PMs lists; the person's site filter applies to them too.
        var roundIds = db.PmScheduleAssets.Where(a => pmIds.Contains(a.PmScheduleId)).Select(a => a.AssetId);
        var memberIds = from p in pms join m in db.AssetGroupMembers on p.AssetGroupId equals (Guid?)m.AssetGroupId select m.AssetId;
        var singleIds = pms.Where(p => p.AssetId != null).Select(p => p.AssetId!.Value);
        var assets = await db.Assets.AsNoTracking().Where(a => roundIds.Contains(a.Id) || memberIds.Contains(a.Id) || singleIds.Contains(a.Id))
            .Select(a => new AssetFacts(a.Id, a.AssetNumber, a.SiteId, a.Status, a.Criticality)).ToDictionaryAsync(a => a.Id, ct);

        // The PMs' templates (deleted ones drop out through the filter) and the failure modes whose tasks became them.
        var mainTemplateIds = pms.Select(p => p.PmTaskId);
        var extraTemplateIds = db.PmScheduleTasks.Where(t => pmIds.Contains(t.PmScheduleId)).Select(t => t.PmTaskId);
        var templates = await db.PmTasks.AsNoTracking().Where(t => mainTemplateIds.Contains(t.Id) || extraTemplateIds.Contains(t.Id))
            .Select(t => new { t.Id, t.Name, t.NameAr }).ToDictionaryAsync(t => t.Id, ct);
        var linkQuery = from task in db.FailureModeTasks
                        join m in db.FailureModes on task.FailureModeId equals m.Id
                        where task.PmTaskId != null && (mainTemplateIds.Contains(task.PmTaskId.Value) || extraTemplateIds.Contains(task.PmTaskId.Value))
                        select new { TemplateId = task.PmTaskId!.Value, Mode = m };
        var links = (await linkQuery.Select(l => new ModeLink(l.TemplateId, l.Mode.Id, l.Mode.Name, l.Mode.NameAr, l.Mode.Severity)).ToListAsync(ct))
            .Where(l => templates.ContainsKey(l.TemplateId)).ToLookup(l => l.TemplateId);
        var modeCodes = (await db.FailureModeCodes.AsNoTracking().Where(c => linkQuery.Select(l => l.Mode.Id).Contains(c.FailureModeId))
            .Select(c => new { c.FailureModeId, c.FailureCodeId }).ToListAsync(ct)).ToLookup(c => c.FailureModeId, c => c.FailureCodeId);

        // The PMs' work orders due in the year, each with whether it found a problem (a step answered "Not OK" or a follow-up made from it).
        var work = (await db.WorkOrders.AsNoTracking()
            .Where(w => w.PmScheduleId != null && pmIds.Contains(w.PmScheduleId.Value)
                && (w.PmDueDate ?? w.DueDate) >= yearStart && (w.PmDueDate ?? w.DueDate) <= today)
            .Select(w => new PmWork(w.PmScheduleId!.Value, w.Id, w.GroupId, (w.PmDueDate ?? w.DueDate)!.Value, w.CompletedAt, w.Status,
                db.WorkOrderTasks.Any(t => t.WorkOrderId == w.Id && t.Answer == StepAnswer.NotOk) || db.WorkOrders.Any(f => f.SourceWorkOrderId == w.Id)))
            .ToListAsync(ct)).ToLookup(w => w.PmId);

        // Breakdowns (the reliability rule) on those assets in the year; each PM keeps the ones from its own window start. A PM's own work is a
        // planned stop, never a breakdown here, even with the asset down.
        var breakdowns = (await db.WorkOrders.AsNoTracking().Where(FmeaHistory.Breakdown)
            .Where(w => w.PmScheduleId == null && w.CreatedAt >= yearFrom && w.CreatedAt < end
                && (roundIds.Contains(w.AssetId!.Value) || memberIds.Contains(w.AssetId!.Value) || singleIds.Contains(w.AssetId!.Value)))
            .Select(w => new BreakdownFacts(w.AssetId!.Value, w.FailureCodeId, w.CreatedAt)).ToListAsync(ct)).ToLookup(b => b.AssetId);

        var rows = new List<PmReviewRow>(list.Count);
        foreach (var p in list)
        {
            // The window: from the latest of a year ago, the PM's start and the day it was made in CMX (an imported PM brought its history), to today.
            var from = p.Imported ? new[] { yearStart, p.StartDate }.Max() : new[] { yearStart, p.StartDate, Sla.LocalDay(p.CreatedAt, tz) }.Max();
            var fromInstant = DowntimeMath.Midnight(from, tz);
            var covered = Covered(p, rounds[p.Id].Select(r => (r.AssetId, r.Sequence)), members[p.Id], assets);

            // Visits: a group occurrence's work orders are one visit, with the worst outcome; skipped and pending work orders don't count.
            var ownWork = work[p.Id].Where(w => w.Due >= from && w.Due <= today).ToList();
            var visits = ownWork.GroupBy(w => w.GroupId ?? w.Id)
                .Select(v => Worst(v.Select(w => ReportEndpoints.PmOutcome(w.Due, w.CompletedAt, w.Status, today))))
                .Where(o => o is not null).ToList();
            int onTime = visits.Count(o => o == "onTime"), late = visits.Count(o => o == "late"), missed = visits.Count(o => o == "missed");
            var findings = ownWork.Count(w => w.Finding);

            var modes = new[] { p.PmTaskId }.Concat(extras[p.Id]).Distinct().SelectMany(t => links[t]).DistinctBy(m => m.ModeId).ToList();
            var linkedCodes = modes.SelectMany(m => modeCodes[m.ModeId]).ToHashSet();
            var inWindow = covered.SelectMany(a => breakdowns[a]).Where(b => b.CreatedAt >= fromInstant && b.CreatedAt < end);
            // With no failure mode linked to its templates, every breakdown on its assets counts.
            var counted = modes.Count == 0 ? inWindow.ToList() : inWindow.Where(b => b.FailureCodeId is { } c && linkedCodes.Contains(c)).ToList();

            var facts = new ReviewFacts(onTime, late, missed, onTime + late, findings, counted.Count,
                covered.Any(a => assets[a].Criticality == Criticality.Critical), modes.Any(m => FmeaMath.Severe(m.Severity)));
            var suggestion = FmeaMath.Review(facts);
            FmeaMath.Interval? suggested = null;
            string? instead = null; // why the scaled interval is not suggested after all
            var current = FmeaMath.Days(p.Frequency, p.Unit);
            if (suggestion == ReviewSuggestion.Shorten)
            {
                // A shorter interval must have fewer days (a daily PM can't) and leave a day for each part of an even spread (else Apply refuses it).
                var shorter = FmeaMath.Scaled(p.Frequency, p.Unit, 0.5m);
                if (shorter is not { } half || FmeaMath.Days(half.Frequency, half.Unit) >= current)
                {
                    suggestion = ReviewSuggestion.None;
                    instead = current <= 1 ? Translator.T(AlreadyDaily) : null;
                }
                else if (TooShortForSpread(p.SpreadParts, half.Frequency, half.Unit))
                {
                    suggestion = ReviewSuggestion.None;
                    instead = Format(SpreadCantShorten, p.SpreadParts!.Value);
                }
                else suggested = half;
            }
            else if (suggestion == ReviewSuggestion.Lengthen)
            {
                // A longer interval must have more days: at 5 years it stays, above 5 years the cap would shorten it.
                var longer = FmeaMath.Scaled(p.Frequency, p.Unit, 1.5m);
                if (longer is not { } more || FmeaMath.Days(more.Frequency, more.Unit) <= current)
                {
                    suggestion = ReviewSuggestion.None;
                    instead = Translator.T(longer is null ? AlreadyFiveYears : AlreadyFiveYearsOrLonger);
                }
                else suggested = more;
            }

            var reasons = new List<string>();
            if (counted.Count > 0 && modes.Count > 0) reasons.Add(LinkedReason(counted, modes, modeCodes, assets));
            if (counted.Count > 0 && modes.Count == 0) reasons.Add(counted.Count == 1 ? Translator.T(UnlinkedOne) : Format(UnlinkedMany, counted.Count));
            var due = onTime + late + missed;
            if (due > 0) reasons.Add(Format(OnTimeShare, onTime, due, (int)Math.Round(onTime * 100m / due, MidpointRounding.AwayFromZero)));
            if (findings > 1) reasons.Add(Format(FindingsMany, findings));
            if (findings == 1) reasons.Add(Translator.T(FindingsOne));
            if (suggestion == ReviewSuggestion.GetDone) reasons.Add(Translator.T(GetDoneFirst));
            if (suggested is { } next) reasons.Add(Format(SuggestEvery, Words(next.Frequency, next.Unit), Words(p.Frequency, p.Unit)));
            if (instead is not null) reasons.Add(instead);
            if (suggestion == ReviewSuggestion.TooNew) reasons.Add(due == 1 ? Translator.T(TooNewOne) : Format(TooNewMany, due));

            rows.Add(new PmReviewRow(p.Id, p.Code, Bilingual.Pick(p.Name, p.NameAr), sites.GetValueOrDefault(p.SiteId) ?? "",
                templates.TryGetValue(p.PmTaskId, out var template) ? Bilingual.Pick(template.Name, template.NameAr) : null, covered.Count, p.Frequency, p.Unit,
                suggested?.Frequency, suggested?.Unit, suggestion, FmeaMath.Compliance(facts), onTime + late, findings, counted.Count, reasons,
                Convert.ToBase64String(p.RowVersion)));
        }
        return rows;
    }

    /// <summary>
    /// The assets a PM covers, as generation sees them: an asset group's members or a round's assets, kept when available and at the PM's site
    /// (<see cref="PmRound.Covered"/>); else the PM's own asset. Only assets the person can see are in <paramref name="assets"/>.
    /// </summary>
    private static List<Guid> Covered(PmFacts p, IEnumerable<(Guid AssetId, int Sequence)> round, IEnumerable<Guid> members, Dictionary<Guid, AssetFacts> assets)
    {
        static RoundAsset AsRound(AssetFacts a, int sequence) =>
            new(a.Id, sequence, a.SiteId, null, null, a.Status is not (AssetStatus.Disposed or AssetStatus.Inactive));
        if (p.AssetGroupId is not null)
            return PmRound.Covered(members.Distinct().Where(assets.ContainsKey).Select(id => assets[id]).OrderBy(a => a.Number, StringComparer.Ordinal)
                .Select((a, n) => AsRound(a, n + 1)), p.SiteId).Select(a => a.Id).ToList();
        var listed = round.ToList();
        if (listed.Count > 0) // a round: the assets it lists, whether or not the person sees them all
            return PmRound.Covered(listed.Where(r => assets.ContainsKey(r.AssetId)).Select(r => AsRound(assets[r.AssetId], r.Sequence)), p.SiteId)
                .Select(a => a.Id).ToList();
        return p.AssetId is { } one && assets.ContainsKey(one) ? [one] : [];
    }

    /// <summary>A visit's outcome: missed, then late, then on time; null when its work orders were only skipped or pending.</summary>
    private static string? Worst(IEnumerable<string> outcomes)
    {
        var all = outcomes.ToHashSet();
        return all.Contains("missed") ? "missed" : all.Contains("late") ? "late" : all.Contains("onTime") ? "onTime" : null;
    }

    /// <summary>"3 breakdowns on PUMP-01 linked to Bearing seizure, …": the assets and the failure modes with the most of them first.</summary>
    private static string LinkedReason(List<BreakdownFacts> counted, List<ModeLink> modes, ILookup<Guid, Guid> modeCodes, Dictionary<Guid, AssetFacts> assets)
    {
        var onAssets = counted.GroupBy(b => b.AssetId).OrderByDescending(g => g.Count()).ThenBy(g => assets[g.Key].Number, StringComparer.Ordinal)
            .Select(g => assets[g.Key].Number).ToList();
        var byMode = modes.Select(m => (Name: Bilingual.Pick(m.Name, m.NameAr), Count: counted.Count(b => modeCodes[m.ModeId].Contains(b.FailureCodeId!.Value))))
            .Where(m => m.Count > 0).OrderByDescending(m => m.Count).ThenBy(m => m.Name, StringComparer.CurrentCulture).Select(m => m.Name).ToList();
        return counted.Count == 1
            ? Format(LinkedOne, 1, Names(onAssets), Names(byMode))
            : Format(LinkedMany, counted.Count, Names(onAssets), Names(byMode));
    }

    /// <summary>Up to three names, then "and N more".</summary>
    private static string Names(List<string> names)
    {
        var shown = string.Join(Bilingual.Arabic ? "، " : ", ", names.Take(Listed));
        return names.Count <= Listed ? shown : Format(AndMore, shown, names.Count - Listed);
    }

    private static string Format(string english, params object[] values) => string.Format(CultureInfo.InvariantCulture, Translator.T(english), values);

    /// <summary>An interval in a reason: "day", "15 days", "week", "3 months", "5 years"; in Arabic counted as <see cref="PmCalendar.ArabicCount"/> counts it.</summary>
    internal static string Words(int frequency, FrequencyUnit unit)
    {
        if (Bilingual.Arabic) return PmCalendar.ArabicCount(frequency, unit);
        var word = unit switch { FrequencyUnit.Day => "day", FrequencyUnit.Week => "week", FrequencyUnit.Year => "year", _ => "month" };
        return frequency == 1 ? word : $"{frequency} {word}s";
    }
}
