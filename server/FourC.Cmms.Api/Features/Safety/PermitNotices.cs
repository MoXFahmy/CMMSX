using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Safety;

/// <summary>
/// 0.40.0: what is said about a permit that stopped or is about to, and the bell's "permits waiting for me". E-mail and push go to fixed people, each
/// in their own language, never the person who acted (<see cref="EmailOutbox"/> and <see cref="PushOutbox"/> leave out <c>ctx.UserId</c>); requests and
/// approvals show in the bell only (C24).
/// </summary>
public static class PermitNotices
{
    /// <summary>The reason a permit is suspended when its validity ran out (stored in English, shown in the reader's language).</summary>
    public const string ValidityEnded = "Validity ended";

    /// <summary>How long before <c>ValidTo</c> the "ends in 30 minutes" notice goes out.</summary>
    public static readonly TimeSpan EndingIn = TimeSpan.FromMinutes(30);

    /// <summary>
    /// The permit was suspended: its reason, work order and type go to the work order's assignees' users, the holder's user and the issuer. Queues on
    /// <paramref name="db"/>; the caller saves.
    /// </summary>
    public static async Task SuspendedAsync(CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, PushOutbox push, Permit p, CancellationToken ct)
    {
        if (!mail.Available && !push.Configured) return;
        if (await LoadAsync(db, p, ct) is not { } n) return;
        var employees = n.Work.Assignees.Select(a => a.EmployeeId).Concat(p.HolderEmployeeId is { } h ? [h] : []).Distinct().ToList();
        var issuer = p.IssuedById is { } i ? new[] { i } : [];
        if (mail.Available)
        {
            var to = await EmailOutbox.EmployeesAsync(db, employees, ct);
            to.AddRange(await EmailOutbox.UsersAsync(db, issuer, ct));
            await mail.PermitSuspendedAsync(db, ctx, n.Facts(p, p.SuspendReason), p.Id, n.Work, to, ct);
        }
        if (push.Configured)
            await push.PermitSuspendedAsync(db, ctx, n.Facts(p, p.SuspendReason), p.Id, n.Work, await UserIdsAsync(db, employees, issuer, ct), ct);
    }

    /// <summary>
    /// The permit ends in 30 minutes: its holder's user and the issuer hear, once for each <c>ValidTo</c> (<see cref="Permit.EndingNotifiedFor"/> is set
    /// even when nobody can be reached, so the sweep doesn't try again every minute). Queues on <paramref name="db"/>; the caller saves.
    /// </summary>
    public static async Task EndingAsync(CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, PushOutbox push, Permit p, CancellationToken ct)
    {
        p.EndingNotifiedFor = p.ValidTo;
        if (!mail.Available && !push.Configured) return;
        if (await LoadAsync(db, p, ct) is not { } n) return;
        var employees = p.HolderEmployeeId is { } h ? new[] { h } : [];
        var issuer = p.IssuedById is { } i ? new[] { i } : [];
        if (mail.Available)
        {
            var to = await EmailOutbox.EmployeesAsync(db, employees, ct);
            to.AddRange(await EmailOutbox.UsersAsync(db, issuer, ct));
            await mail.PermitEndingAsync(db, ctx, n.Facts(p, null), p.Id, n.Work, to, ct);
        }
        if (push.Configured)
            await push.PermitEndingAsync(db, ctx, n.Facts(p, null), p.Id, n.Work, await UserIdsAsync(db, employees, issuer, ct), ct);
    }

    private sealed record Loaded(WorkOrder Work, LocalWords Type, string? TimeZone)
    {
        public PermitFacts Facts(Permit p, string? reason) =>
            new(p.Number, Type, Work.Number, new LocalWords(Work.Title, Work.TitleAr ?? Work.Title), reason, p.ValidTo, TimeZone);
    }

    private static async Task<Loaded?> LoadAsync(CmmsDbContext db, Permit p, CancellationToken ct)
    {
        var w = await db.WorkOrders.AllSites().AsNoTracking().Include(x => x.Assignees).FirstOrDefaultAsync(x => x.Id == p.WorkOrderId, ct);
        if (w is null) return null;
        // Read whether or not the type was deleted since, the organization matched by hand.
        var type = await db.PermitTypes.IgnoreQueryFilters().AsNoTracking().Where(t => t.TenantId == p.TenantId && t.Id == p.PermitTypeId)
            .Select(t => new LocalWords(t.Name, t.NameAr ?? t.Name)).FirstOrDefaultAsync(ct);
        var zone = await db.Tenants.AsNoTracking().Where(t => t.Id == p.TenantId).Select(t => t.Settings.TimeZone).FirstOrDefaultAsync(ct);
        return new Loaded(w, type ?? new LocalWords("", ""), zone);
    }

    private static async Task<List<Guid>> UserIdsAsync(CmmsDbContext db, IReadOnlyCollection<Guid> employeeIds, IEnumerable<Guid> userIds, CancellationToken ct) =>
        (await db.Employees.AsNoTracking().Where(e => employeeIds.Contains(e.Id) && e.IsActive && e.UserId != null).Select(e => e.UserId!.Value).ToListAsync(ct))
            .Concat(userIds).Distinct().ToList();

    /// <summary>
    /// The permits waiting for <paramref name="userId"/>, by the one rule the bell counts with and the permit list's "waiting for me" filter shows: with
    /// <c>permits.approve</c>, Requested permits whose type needs approval that the person didn't request; with <c>permits.issue</c>, Approved permits and
    /// the Requested ones whose type needs no approval. Nothing without either permission. <paramref name="permits"/> is the person's own view (a
    /// permit follows its work order's site), <paramref name="types"/> the permit types, <paramref name="held"/> the person's own employee records
    /// (<see cref="EmployeesOfAsync"/>): a permit the person holds is never theirs to issue.
    /// </summary>
    public static IQueryable<Permit> WaitingFor(IQueryable<Permit> permits, IQueryable<PermitType> types, IReadOnlyCollection<Guid> held, IReadOnlySet<string> perms,
        Guid userId)
    {
        var approve = perms.Contains(Permissions.PermitsApprove);
        var issue = perms.Contains(Permissions.PermitsIssue);
        if (!approve && !issue) return permits.Where(_ => false);
        // Four eyes: a permit the reader holds is never theirs to issue, so it doesn't wait for them.
        return permits.Where(p =>
            (approve && p.Status == PermitStatus.Requested && p.RequestedById != userId && types.Any(t => t.Id == p.PermitTypeId && t.NeedsApproval))
            || (issue && (p.Status == PermitStatus.Approved || (p.Status == PermitStatus.Requested && types.Any(t => t.Id == p.PermitTypeId && !t.NeedsApproval)))
                && (p.HolderEmployeeId == null || !held.Contains(p.HolderEmployeeId.Value))));
    }

    /// <summary>
    /// The employee records of <paramref name="userId"/> in the organization, deleted ones and those at sites the person can't see included, for
    /// <see cref="WaitingFor"/>. A query of its own: lifting the filters inside <see cref="WaitingFor"/> would lift them for the permits too.
    /// </summary>
    public static Task<List<Guid>> EmployeesOfAsync(CmmsDbContext db, Guid tenant, Guid userId, CancellationToken ct) =>
        db.Employees.IgnoreQueryFilters().AsNoTracking().Where(e => e.TenantId == tenant && e.UserId == userId).Select(e => e.Id).ToListAsync(ct);
}
