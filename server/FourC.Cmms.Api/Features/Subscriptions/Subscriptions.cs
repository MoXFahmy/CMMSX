using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>Moves each organization along its subscription cycle (0.29.4): Active, Ending soon, Read-only, Suspended, Due for deletion.</summary>
public static class Subscriptions
{
    /// <summary>
    /// Brings one organization's state in line with its dates (or its manual suspension). On a change: sets the state, the day it changed and
    /// whether the organization is switched on; ends every session, and then every open CWorks support visit (0.30.2), when it becomes suspended; moves PM schedules forward when it returns
    /// after a pause; and writes an entry for the client's activity log and one for the console's. Returns the state it is in now. The state change
    /// happens in one transaction under the organization's row lock; ending the visits comes after the commit, and a failure there is logged
    /// and the suspension stands (the hourly closing ends them then). An organization whose deletion has started (0.29.7) is left as it
    /// is: never switched back on, nothing written for it, while its rows go (the deletion's claim takes the same lock, so one waits for the
    /// other).
    /// </summary>
    public static async Task<SubscriptionState> ApplyAsync(IServiceProvider sp, Guid tenantId, DateTimeOffset now, string actorName, Guid? actorId, CancellationToken ct)
    {
        var options = sp.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var cache = sp.GetRequiredService<IMemoryCache>();
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId, null, "CWorks", "CWorks"));
        var (state, changed, suspended) = await db.InTransactionAsync(async tk =>
        {
            db.ChangeTracker.Clear(); // a retry starts again from what is saved
            var held = await db.Database.SqlQuery<Guid>($"SELECT [Id] AS [Value] FROM [Tenants] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {tenantId}").ToListAsync(tk);
            if (held.Count == 0) return (SubscriptionState.Active, false, false);
            var tenant = await db.Tenants.FirstAsync(t => t.Id == tenantId, tk);
            // A statement of its own, after the lock, so it sees a deletion started while this waited for the row.
            if (await db.ClientDeletions.AnyAsync(d => d.ClientId == tenantId, tk)) return (tenant.State, false, false);

            var today = SubscriptionRules.Today(tenant.Settings.TimeZone, now);
            var target = SubscriptionRules.Target(tenant.Kind, tenant.EndsOn, tenant.SuspendedManually, tenant.SuspendedOn, today);
            var from = tenant.State;

            // The suspension day follows the dates (a manual suspension keeps the day the operator suspended it).
            if (!tenant.SuspendedManually)
            {
                var suspendedOn = target >= SubscriptionState.Suspended && tenant.EndsOn is { } end ? SubscriptionRules.SuspendedOn(end) : (DateOnly?)null;
                tenant.SuspendedOn = suspendedOn;
            }
            if (target == from)
            {
                if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync(tk);
                return (from, false, false);
            }

            tenant.State = target;
            tenant.StateChangedAt = now;
            // Switched off on entering Suspended, back on when it leaves; between the lower states the switch is left as it is.
            if (target >= SubscriptionState.Suspended && from < SubscriptionState.Suspended) tenant.IsActive = false;
            else if (target < SubscriptionState.Suspended && from >= SubscriptionState.Suspended) tenant.IsActive = true;

            var change = new { state = new { from = from.ToString(), to = target.ToString() } };
            AuditLog.Event(db, "Tenant", tenantId, "SubscriptionStateChanged", change);
            OperatorLog.Add(db, actorName, actorId, "SubscriptionStateChanged", tenantId, tenant.Name, change);

            // The sessions go first, in the same transaction: a failure leaves the state alone, so the next run tries again.
            if (target >= SubscriptionState.Suspended && from < SubscriptionState.Suspended)
                await Sessions.RevokeAsync(db, cache, db.UserSessions.IgnoreQueryFilters().Where(s => s.TenantId == tenantId), tk);
            // Back after a pause: schedules move on to their next due date instead of making work for every missed occurrence. The skip and
            // the state change go out in the same transaction: both happen or neither does, and a failure leaves the state as it was, so the
            // next run does it again.
            if (target < SubscriptionState.ReadOnly && from >= SubscriptionState.ReadOnly)
                await PmGenerator.SkipMissedAsync(db, DateOnly.FromDateTime(now.UtcDateTime), tk); // the generator's own "today" (UTC), not the organization's local date
            await db.SaveChangesAsync(tk);
            return (target, true, target >= SubscriptionState.Suspended && from < SubscriptionState.Suspended);
        }, ct);
        if (changed) SubscriptionGate.Invalidate(cache, tenantId);
        // After the commit (0.30.2): a CWorks support visit inside the organization ends with its suspension, not at the hourly closing. A failure
        // is logged and the change stands: the visit's own next request ends it (Sessions.ValidateAsync), or the hourly closing does.
        if (suspended)
        {
            try { await SupportVisits.EndAsync(db, cache, db.SupportVisits.IgnoreQueryFilters().Where(v => v.TenantId == tenantId), SupportVisitEnds.ClientUnavailable, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The id and the exception type only: a database failure's message can carry the server's address.
                sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Subscriptions)).LogError("SupportVisitEndFailed {TenantId} ({Error})", tenantId, ex.GetType().Name);
            }
        }
        return state;
    }

    /// <summary>
    /// Every organization except unconfirmed sign-ups. One that fails is logged by its id and the rest carry on. Safe to repeat: it only
    /// does something when a state changes.
    /// </summary>
    public static async Task RunAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)
    {
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(Subscriptions));
        List<Guid> ids;
        await using (var root = new CmmsDbContext(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(null)))
            ids = await root.Tenants.AsNoTracking().Where(t => t.SignUpPendingSince == null).Select(t => t.Id).ToListAsync(ct);
        foreach (var id in ids)
        {
            try
            {
                await ApplyAsync(sp, id, now, "CMX", null, ct);
                await RemindAsync(sp, id, now, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The id and the exception type only: a database failure's message can carry the server's address.
                log.LogError("Subscription cycle failed for {TenantId} ({Error})", id, ex.GetType().Name);
            }
        }
    }

    /// <summary>Sends the reminder that is due for one organization, if any (after its state was brought up to date).</summary>
    private static async Task RemindAsync(IServiceProvider sp, Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        Tenant? t;
        await using (var root = new CmmsDbContext(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(null)))
            t = await root.Tenants.AsNoTracking().FirstOrDefaultAsync(x => x.Id == tenantId, ct);
        // A manually suspended organization hears nothing: nobody is waiting for its end date.
        if (t is null || t.SuspendedManually) return;
        var today = SubscriptionRules.Today(t.Settings.TimeZone, now);
        if (SubscriptionRules.ReminderDue(t.Kind, t.EndsOn, t.ReminderSent, today) is { } threshold)
            await SubscriptionReminders.SendAsync(sp, t, threshold, today, ct);
    }

    /// <summary>Ends on was changed (by an operator): the reminders for the new date start afresh.</summary>
    public static void EndsOnChanged(Tenant t) => t.ReminderSent = null;
}
