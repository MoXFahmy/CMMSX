using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Safety;

/// <summary>
/// 0.40.0: the one hold helper for running work that no longer passes the permit and lock part of its start gate: a permit that left Issued
/// (suspended, expired, a failed gas test, closed) and a permit requirement or an isolation row added to work in progress (B2). The reopen of
/// finished work (B1) is held inside <c>WorkOrderEndpoints.ChangeStatusAsync</c> itself, with the same reason.
/// </summary>
public static class SafetyHold
{
    /// <summary>
    /// Called after the rows that may break the gate are saved. When the work order is In progress and the permit and lock part of its start gate
    /// fails at this moment (rows read whatever the caller's scope, B5), moves it On hold, "Waiting for a permit", with <paramref name="note"/>
    /// through <c>ChangeStatusAsync</c> (its history is the ordinary one; it sends no notice of its own, C24), saves, and returns true. Otherwise changes
    /// nothing and returns false. The note is a stored line, in English: <c>PermitGate.AddedHeld</c>, <c>SuspendedHeld</c> or <c>ClosedHeld</c>
    /// (<c>StoredText</c> shows it in the reader's language).
    /// </summary>
    public static async Task<bool> ApplyAsync(CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, WorkOrder w, string note, CancellationToken ct)
    {
        if (w.Status != WorkOrderStatus.InProgress) return false;
        var rows = await SafetyRows.LoadAsync(db, w, ct);
        if (PermitGate.StartBlock(rows.Requirements, rows.Permits, rows.Isolations, DateTimeOffset.UtcNow) is null) return false;

        var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == w.TenantId, ct)).Settings;
        var hold = new WorkOrderEndpoints.StatusInput(WorkOrderStatus.OnHold, HoldReason.WaitingForPermit, note.Length > 2000 ? note[..2000] : note, null, null, null, null, null);
        var result = await WorkOrderEndpoints.ChangeStatusAsync(db, ctx, mail, settings, w, hold, ct);
        if (!result.IsValid) throw new InvalidOperationException("The hold of running work was refused: " + string.Join(" ", result.Messages));
        await db.SaveChangesAsync(ct);
        return true;
    }
}
