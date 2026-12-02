using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.CodeQuality;

/// <summary>The ids of the organization's catch-all codes and of its inactive codes (all three lists together).</summary>
public sealed record CodeLists(IReadOnlySet<Guid> CatchAll, IReadOnlySet<Guid> Inactive);

/// <summary>
/// Runs the code check (0.31.0) on a finished work order and keeps its <see cref="WorkOrderCodeCheck"/> row in step. Called while the
/// completion (or a code edit on completed work) is still unsaved: the caller's save writes the row with it.
/// </summary>
public static class CodeCheckService
{
    public static async Task EvaluateAsync(CmmsDbContext db, TenantSettings settings, WorkOrder w, CodeCheckSource source, DateTimeOffset now, CancellationToken ct)
    {
        if (!settings.CodeCheckEnabled) return;
        var row = await db.WorkOrderCodeChecks.FirstOrDefaultAsync(x => x.WorkOrderId == w.Id, ct);
        var outcome = await OutcomeAsync(db, w, now, ct);
        if (ApplyOutcome(row, w, outcome, source, now) is { } added) db.WorkOrderCodeChecks.Add(added);
    }

    /// <summary>What the rules say about a finished work order (null when the work isn't checked), whatever the switch says.</summary>
    public static async Task<CodeCheckOutcome?> OutcomeAsync(CmmsDbContext db, WorkOrder w, DateTimeOffset now, CancellationToken ct) =>
        CodeCheckRules.IsChecked(w.Type, w.AssetWasDown)
            ? CodeCheckRules.Evaluate(InputOf(w, await HistoryAsync(db, w, now, ct), await CodeListsAsync(db, ct)))
            : null;

    /// <summary>The code check's input for a work order, from its history and the organization's code lists.</summary>
    public static CodeCheckInput InputOf(WorkOrder w, CodeHistoryTiers history, CodeLists lists) =>
        new(w.Type, w.AssetWasDown, w.SymptomId, w.FailureCodeId, w.RemedyId, w.CompletionNotes, history, lists.CatchAll, lists.Inactive);

    private static async Task<CodeHistoryTiers> HistoryAsync(CmmsDbContext db, WorkOrder w, DateTimeOffset now, CancellationToken ct)
    {
        // Spec §1: flags count the history of all finished work at the work order's own site, whatever the completing person may see,
        // so a job is flagged the same whoever completes it (and as the 12-month check would flag it).
        var site = db.WorkOrders.AllSites().Where(x => x.SiteId == w.SiteId);
        var done = CodeHistory.Done(site.AsNoTracking(), now);
        // The asset as the work order has it now (an edit may have changed it in this request); spec §1 again: not the person's view.
        var asset = w.AssetId is { } assetId
            ? await db.Assets.AllSites().AsNoTracking().Where(a => a.Id == assetId).Select(a => new { a.CategoryId, a.Manufacturer, a.Model }).FirstOrDefaultAsync(ct)
            : null;
        var key = new HistoryKey(w.AssetId, asset?.CategoryId, asset?.Manufacturer, asset?.Model);
        var nearby = await CodeHistory.NearbyAsync(done, key, w.Id, ct);
        var organization = await CodeHistory.OrganizationRowsAsync(done, w.Id, ct);
        return CodeHistory.Build(nearby, organization, key, w.Id);
    }

    /// <summary>
    /// The organization's catch-all and inactive codes of the three lists (no site limit). Catch-alls count active or not; inactive codes are
    /// never suggested.
    /// </summary>
    public static async Task<CodeLists> CodeListsAsync(CmmsDbContext db, CancellationToken ct)
    {
        var flagged = (await db.Symptoms.AsNoTracking().Where(x => !x.IsActive || x.IsCatchAll).Select(x => new CodeFlags(x.Id, x.IsActive, x.IsCatchAll)).ToListAsync(ct))
            .Concat(await db.FailureCodes.AsNoTracking().Where(x => !x.IsActive || x.IsCatchAll).Select(x => new CodeFlags(x.Id, x.IsActive, x.IsCatchAll)).ToListAsync(ct))
            .Concat(await db.Remedies.AsNoTracking().Where(x => !x.IsActive || x.IsCatchAll).Select(x => new CodeFlags(x.Id, x.IsActive, x.IsCatchAll)).ToListAsync(ct))
            .ToList();
        return new CodeLists(flagged.Where(x => x.IsCatchAll).Select(x => x.Id).ToHashSet(), flagged.Where(x => !x.IsActive).Select(x => x.Id).ToHashSet());
    }

    /// <summary>
    /// The row change for one check (spec §4's table). <paramref name="outcome"/> null means the work isn't checked. Changes
    /// <paramref name="row"/> in place, or returns a new row for the caller to add (otherwise null).
    /// </summary>
    public static WorkOrderCodeCheck? ApplyOutcome(WorkOrderCodeCheck? row, WorkOrder w, CodeCheckOutcome? outcome, CodeCheckSource source, DateTimeOffset now)
    {
        if (outcome is null)
        {
            if (row is { Status: CodeCheckStatus.Flagged }) row.Status = CodeCheckStatus.Cleared;
            return null;
        }
        var fired = outcome.Reasons.Count > 0;
        if (row is null) return fired ? Flag(new WorkOrderCodeCheck { TenantId = w.TenantId, WorkOrderId = w.Id }, w, outcome, source, now) : null;
        switch (row.Status)
        {
            case CodeCheckStatus.Cleared:
                if (fired) Flag(row, w, outcome, source, now);
                break;
            case CodeCheckStatus.Flagged:
                if (fired) Flag(row, w, outcome, source, now); else row.Status = CodeCheckStatus.Cleared;
                break;
            case CodeCheckStatus.Confirmed or CodeCheckStatus.Changed: // the review stands while the codes are the ones reviewed
                if (row.SymptomId == w.SymptomId && row.CauseId == w.FailureCodeId && row.RemedyId == w.RemedyId) break;
                if (fired) Flag(row, w, outcome, source, now); else row.Status = CodeCheckStatus.Cleared;
                break;
            default:
                throw new InvalidOperationException($"Unknown code check status {row.Status} on code check {row.Id}.");
        }
        return null;
    }

    private sealed record CodeFlags(Guid Id, bool IsActive, bool IsCatchAll);

    private static WorkOrderCodeCheck Flag(WorkOrderCodeCheck row, WorkOrder w, CodeCheckOutcome o, CodeCheckSource source, DateTimeOffset now)
    {
        row.Status = CodeCheckStatus.Flagged;
        row.Reasons = [.. o.Reasons];
        (row.SymptomId, row.CauseId, row.RemedyId) = (w.SymptomId, w.FailureCodeId, w.RemedyId);
        (row.SuggestedSymptomId, row.SuggestedSymptomConfidence) = (o.Symptom?.CodeId, o.Symptom?.Confidence);
        (row.SuggestedCauseId, row.SuggestedCauseConfidence) = (o.Cause?.CodeId, o.Cause?.Confidence);
        (row.SuggestedRemedyId, row.SuggestedRemedyConfidence) = (o.Remedy?.CodeId, o.Remedy?.Confidence);
        (row.Source, row.FlaggedAt) = (source, now);
        (row.ReviewedAt, row.ReviewedById, row.ReviewedByName) = (null, null, null);
        return row;
    }
}
