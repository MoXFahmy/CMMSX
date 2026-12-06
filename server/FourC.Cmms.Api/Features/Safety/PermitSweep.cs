using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Safety;

/// <summary>
/// 0.40.0 (spec §8.9): every 60 seconds, an Issued permit past its <c>ValidTo</c> becomes Suspended (reason "Validity ended", at <c>ValidTo</c>, by "CMX")
/// and the work running on it is held; a permit 30 minutes from its end is announced once for each <c>ValidTo</c>. Suspending needs no e-mail or push
/// (the gate checks the clock itself, this only keeps the record true), so unlike <see cref="OverdueNotifier"/> it runs whatever the organization's
/// e-mail settings are; only the notices depend on them. One permit's or one organization's trouble never stops the rest.
/// </summary>
public sealed class PermitSweep(IServiceScopeFactory scopes, IConfiguration config, ILogger<PermitSweep> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!config.GetValue("Permits:SweepAutoRun", true)) return;
        try { await Task.Delay(TimeSpan.FromSeconds(config.GetValue("Permits:SweepStartDelaySeconds", 20)), stop); } catch (OperationCanceledException) { return; }
        var interval = TimeSpan.FromSeconds(Math.Max(5, config.GetValue("Permits:SweepIntervalSeconds", 60)));
        while (!stop.IsCancellationRequested)
        {
            try { await RunOnceAsync(DateTimeOffset.UtcNow, stop); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Permit sweep failed"); }
            try { await Task.Delay(interval, stop); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>One pass over the writable organizations (or only <paramref name="onlyTenant"/>): how many permits it suspended and how many "ends in 30 minutes" notices it sent.</summary>
    public async Task<(int Suspended, int Notified)> RunOnceAsync(DateTimeOffset now, CancellationToken ct, Guid? onlyTenant = null)
    {
        using var scope = scopes.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var mail = scope.ServiceProvider.GetRequiredService<EmailOutbox>();
        var push = scope.ServiceProvider.GetRequiredService<PushOutbox>();
        List<Guid> tenantIds;
        await using (var root = new CmmsDbContext(options, new FixedTenantContext(null)))
            tenantIds = await root.Tenants.AsNoTracking().Writable().Where(t => onlyTenant == null || t.Id == onlyTenant).Select(t => t.Id).ToListAsync(ct);
        var (suspended, notified) = (0, 0);
        foreach (var tenantId in tenantIds)
        {
            try
            {
                var ctx = new FixedTenantContext(tenantId, null, "CMX");
                List<Guid> expired, ending;
                await using (var db = new CmmsDbContext(options, ctx))
                {
                    expired = await db.Permits.AsNoTracking().Where(p => p.Status == PermitStatus.Issued && p.ValidTo != null && p.ValidTo <= now).OrderBy(p => p.ValidTo).Select(p => p.Id).ToListAsync(ct);
                    var soon = now + PermitNotices.EndingIn;
                    ending = await db.Permits.AsNoTracking().Where(p => p.Status == PermitStatus.Issued && p.ValidTo > now && p.ValidTo <= soon
                        && (p.EndingNotifiedFor == null || p.EndingNotifiedFor != p.ValidTo)).OrderBy(p => p.ValidTo).Select(p => p.Id).ToListAsync(ct);
                }
                foreach (var id in expired)
                    if (await SuspendAsync(options, ctx, mail, push, id, now, ct)) suspended++;
                foreach (var id in ending)
                    if (await AnnounceAsync(options, ctx, mail, push, id, now, ct)) notified++;
                // A hold that failed on an earlier run (the permit already left Issued, so the lists above never see it again): tried again, no second notice.
                var retried = 0;
                foreach (var id in await UnheldAsync(options, ctx, now, ct))
                    if (await HoldAsync(options, ctx, mail, id, ct)) retried++;
                if (retried > 0) log.LogInformation("Permit sweep held the work of {Count} permits suspended earlier, for tenant {Tenant}", retried, tenantId);
            }
            // One organization's trouble doesn't stop the others; the next run tries again.
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Permit sweep failed for tenant {Tenant}", tenantId); }
        }
        return (suspended, notified);
    }

    /// <summary>
    /// Suspends one permit and holds its running work, each in its own context so a refused hold never leaves half-made changes behind: the permit stays
    /// suspended (that is the truth) and the sweep carries on. Returns whether the permit was suspended.
    /// </summary>
    private async Task<bool> SuspendAsync(DbContextOptions<CmmsDbContext> options, ITenantContext ctx, EmailOutbox mail, PushOutbox push, Guid permitId, DateTimeOffset now, CancellationToken ct)
    {
        Permit permit;
        await using (var db = new CmmsDbContext(options, ctx))
        {
            var p = await db.Permits.FirstOrDefaultAsync(x => x.Id == permitId, ct);
            // Someone suspended, closed or re-issued it since the list was read.
            if (p is null || p.Status != PermitStatus.Issued || p.ValidTo is not { } validTo || validTo > now) return false;
            p.Status = PermitStatus.Suspended;
            p.SuspendedAt = validTo;
            p.SuspendedById = null;
            p.SuspendedByName = "CMX";
            p.SuspendReason = PermitNotices.ValidityEnded;
            p.TimesSuspended++;
            p.TimesExpired++;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return false; }
            // Any other failure of this one save is logged and skipped: the organization's other permits are still swept, and the next run tries again.
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Permit sweep could not suspend permit {Permit}", p.Number);
                return false;
            }
            permit = p;
        }
        await HoldAsync(options, ctx, mail, permit.Id, ct);
        try
        {
            await using var db = new CmmsDbContext(options, ctx);
            await PermitNotices.SuspendedAsync(db, ctx, mail, push, permit, ct);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "The notice for suspended permit {Permit} failed", permit.Number);
        }
        return true;
    }

    /// <summary>Permits this sweep suspended in the last 7 days whose work order is still In progress (the hold failed or never happened).</summary>
    private static async Task<List<Guid>> UnheldAsync(DbContextOptions<CmmsDbContext> options, ITenantContext ctx, DateTimeOffset now, CancellationToken ct)
    {
        var since = now.AddDays(-7);
        await using var db = new CmmsDbContext(options, ctx);
        return await db.Permits.AsNoTracking().Where(p => p.Status == PermitStatus.Suspended && p.SuspendedByName == "CMX" && p.SuspendReason == PermitNotices.ValidityEnded
            && p.SuspendedAt >= since && db.WorkOrders.Any(w => w.Id == p.WorkOrderId && w.Status == WorkOrderStatus.InProgress)).Select(p => p.Id).ToListAsync(ct);
    }

    /// <summary>Holds the running work of a suspended permit (nothing when the work already passes its gate); true when it was held. Never throws.</summary>
    private async Task<bool> HoldAsync(DbContextOptions<CmmsDbContext> options, ITenantContext ctx, EmailOutbox mail, Guid permitId, CancellationToken ct)
    {
        try
        {
            await using var db = new CmmsDbContext(options, ctx);
            var p = await db.Permits.AsNoTracking().FirstOrDefaultAsync(x => x.Id == permitId, ct);
            var w = p is null ? null : await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == p.WorkOrderId, ct);
            return p is not null && w is not null && await SafetyHold.ApplyAsync(db, ctx, mail, w, string.Format(PermitGate.SuspendedHeld, p.Number, PermitNotices.ValidityEnded), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "The work on suspended permit {PermitId} could not be held", permitId);
            return false;
        }
    }

    private async Task<bool> AnnounceAsync(DbContextOptions<CmmsDbContext> options, ITenantContext ctx, EmailOutbox mail, PushOutbox push, Guid permitId, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            await using var db = new CmmsDbContext(options, ctx);
            var p = await db.Permits.FirstOrDefaultAsync(x => x.Id == permitId, ct);
            if (p is null || p.Status != PermitStatus.Issued || p.ValidTo is not { } validTo || validTo <= now || p.EndingNotifiedFor == validTo) return false;
            await PermitNotices.EndingAsync(db, ctx, mail, push, p, ct);
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "The ending notice of permit {Permit} failed", permitId);
            return false;
        }
    }
}
