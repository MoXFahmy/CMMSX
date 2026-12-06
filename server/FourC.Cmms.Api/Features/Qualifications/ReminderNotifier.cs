using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Qualifications;

/// <summary>
/// 0.41.0's background pass, built like <see cref="ContractNotifier"/>: tells a person once when a qualification of theirs ends soon (within the qualification's
/// reminder days) and once when it ended in the last 7 days, and tells the holder of a tool once when it is past its due-back time. Each record is saved with its notice
/// in a context of its own, so a clash or an error on one is logged and skipped and the pass goes on. The "reminded for", "ended notified for" and "overdue notified at"
/// marks are set whether or not e-mail is on, so switching e-mail on later never sends a pile of old notices. At most <c>maxPerTenant</c> records per organization per pass,
/// shared by the three kinds (what is left waits for the next pass, 15 minutes later).
/// </summary>
public sealed class ReminderNotifier(IServiceScopeFactory scopes, IConfiguration config, ILogger<ReminderNotifier> log) : BackgroundService
{
    public const int MaxPerTenant = 200;

    /// <summary>How many days back an "ended" notice is still sent (spec: only while the expiry is at most a week ago).</summary>
    private const int EndedWindowDays = 7;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!config.GetValue("Reminders:AutoRun", true)) return;
        try { await Task.Delay(TimeSpan.FromSeconds(config.GetValue("Reminders:StartDelaySeconds", 120)), stop); } catch (OperationCanceledException) { return; }
        var interval = TimeSpan.FromMinutes(Math.Max(1, config.GetValue("Reminders:IntervalMinutes", 15)));
        while (!stop.IsCancellationRequested)
        {
            try { await RunOnceAsync(DateTimeOffset.UtcNow, stop); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Qualification reminder and overdue tool run failed"); }
            try { await Task.Delay(interval, stop); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>One pass over the writable organizations (or only <paramref name="onlyTenant"/>): early reminders, "ended" notices and overdue tool notices handled.</summary>
    public async Task<(int Reminded, int Ended, int Overdue)> RunOnceAsync(DateTimeOffset now, CancellationToken ct, Guid? onlyTenant = null, int maxPerTenant = MaxPerTenant)
    {
        using var scope = scopes.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var mail = scope.ServiceProvider.GetRequiredService<EmailOutbox>();
        List<(Guid Id, string? TimeZone)> tenants;
        await using (var root = new CmmsDbContext(options, new FixedTenantContext(null)))
            tenants = (await root.Tenants.AsNoTracking().Writable().Where(t => onlyTenant == null || t.Id == onlyTenant).ToListAsync(ct))
                .Select(t => (t.Id, (string?)t.Settings.TimeZone)).ToList();
        int reminded = 0, ended = 0, overdue = 0;
        foreach (var (tenantId, timeZone) in tenants)
        {
            var today = OrganizationTime.Today(now, timeZone);
            var ctx = new FixedTenantContext(tenantId, null, "CMX");
            var left = maxPerTenant;
            try
            {
                // Overdue tools first (time-critical and few), then ended notices, then early reminders, all within the one budget.
                var (tools, attempted) = await NotifyToolsAsync(options, mail, ctx, now, left, ct);
                overdue += tools;
                left -= attempted;
                var ids = await ListAsync(options, ctx, ended: true, today, left, ct);
                left -= ids.Count;
                ended += await NotifyAllAsync(options, mail, ctx, ids, ended: true, today, ct);
                ids = await ListAsync(options, ctx, ended: false, today, left, ct);
                reminded += await NotifyAllAsync(options, mail, ctx, ids, ended: false, today, ct);
            }
            // One organization's trouble doesn't stop the others; the next pass tries again.
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Qualification reminders failed for tenant {Tenant}", tenantId); }
        }
        return (reminded, ended, overdue);
    }

    /// <summary>
    /// The records waiting for a notice: of active people (with a login) and active qualifications; not yet sent for this expiry; and not covered by another record of the
    /// same person and qualification on the day that matters (the day after the expiry for an early reminder, today for an ended one), so a renewed record never fills the batch.
    /// </summary>
    private static async Task<List<Guid>> ListAsync(DbContextOptions<CmmsDbContext> options, FixedTenantContext ctx, bool ended, DateOnly today, int take, CancellationToken ct)
    {
        if (take <= 0) return [];
        await using var db = new CmmsDbContext(options, ctx);
        var live = db.EmployeeQualifications.AsNoTracking().Where(r => r.ExpiresOn != null
            && db.Qualifications.Any(q => q.Id == r.QualificationId && q.IsActive)
            && db.Employees.Any(e => e.Id == r.EmployeeId && e.IsActive && e.AnonymisedAt == null && e.UserId != null));
        if (!ended)
        {
            var soon = live.Where(r => r.ExpiresOn >= today && (r.RemindedFor == null || r.RemindedFor != r.ExpiresOn)
                && db.Qualifications.Any(q => q.Id == r.QualificationId && q.RemindDays > 0 && r.ExpiresOn!.Value.AddDays(-q.RemindDays) <= today)
                && !db.EmployeeQualifications.Any(o => o.Id != r.Id && o.EmployeeId == r.EmployeeId && o.QualificationId == r.QualificationId
                    && o.IssuedOn <= r.ExpiresOn!.Value.AddDays(1) && (o.ExpiresOn == null || o.ExpiresOn >= r.ExpiresOn!.Value.AddDays(1))));
            return await soon.OrderBy(r => r.ExpiresOn).ThenBy(r => r.Id).Select(r => r.Id).Take(take).ToListAsync(ct);
        }
        var earliest = today.AddDays(-EndedWindowDays);
        var gone = live.Where(r => r.ExpiresOn < today && r.ExpiresOn >= earliest && (r.EndedNotifiedFor == null || r.EndedNotifiedFor != r.ExpiresOn)
            && !db.EmployeeQualifications.Any(o => o.Id != r.Id && o.EmployeeId == r.EmployeeId && o.QualificationId == r.QualificationId
                && o.IssuedOn <= today && (o.ExpiresOn == null || o.ExpiresOn >= today)));
        return await gone.OrderBy(r => r.ExpiresOn).ThenBy(r => r.Id).Select(r => r.Id).Take(take).ToListAsync(ct);
    }

    /// <summary>Sends and marks each listed record in a context of its own; an error on one is logged and the pass goes on. Returns how many were handled.</summary>
    private async Task<int> NotifyAllAsync(DbContextOptions<CmmsDbContext> options, EmailOutbox mail, FixedTenantContext ctx, List<Guid> ids, bool ended, DateOnly today, CancellationToken ct)
    {
        var done = 0;
        foreach (var id in ids)
        {
            await using var db = new CmmsDbContext(options, ctx);
            try
            {
                var r = await db.EmployeeQualifications.FirstOrDefaultAsync(x => x.Id == id, ct);
                if (r?.ExpiresOn is not { } end) continue;
                // Looked at again here: another pass may have sent it, or someone renewed the record or switched the person or qualification off since the list was made.
                var q = await db.Qualifications.AsNoTracking().Where(x => x.Id == r.QualificationId).Select(x => new { x.IsActive, x.RemindDays }).FirstOrDefaultAsync(ct);
                var person = await db.Employees.AsNoTracking().Where(x => x.Id == r.EmployeeId).Select(x => new { x.IsActive, x.AnonymisedAt }).FirstOrDefaultAsync(ct);
                if (q is not { IsActive: true } || person is not { IsActive: true, AnonymisedAt: null }) continue;
                var others = (await db.EmployeeQualifications.AsNoTracking().Where(x => x.Id != id && x.EmployeeId == r.EmployeeId && x.QualificationId == r.QualificationId)
                    .Select(x => new { x.IssuedOn, x.ExpiresOn }).ToListAsync(ct))
                    .Select(x => new QualificationRecord(r.EmployeeId, r.QualificationId, x.IssuedOn, x.ExpiresOn)).ToList();
                var self = new QualificationRecord(r.EmployeeId, r.QualificationId, r.IssuedOn, r.ExpiresOn);
                if (ended)
                {
                    if (!QualificationRules.EndedDue(self, others, today, r.EndedNotifiedFor)) continue;
                    await mail.QualificationNoticeAsync(db, ctx, r, ended: true, ct);
                    r.EndedNotifiedFor = end;
                }
                else
                {
                    if (!QualificationRules.RemindDue(self, others, q.RemindDays, today, r.RemindedFor)) continue;
                    await mail.QualificationNoticeAsync(db, ctx, r, ended: false, ct);
                    r.RemindedFor = end;
                }
                await db.SaveChangesAsync(ct);
                done++;
            }
            // Tried again on the next pass.
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Qualification notice for record {Record} failed", id); }
        }
        return done;
    }

    /// <summary>Open tool checkouts past their due-back time that nobody was told about: the notice and "notified at" are saved together, one checkout per context.</summary>
    private async Task<(int Done, int Attempted)> NotifyToolsAsync(DbContextOptions<CmmsDbContext> options, EmailOutbox mail, FixedTenantContext ctx, DateTimeOffset now, int take, CancellationToken ct)
    {
        if (take <= 0) return (0, 0);
        List<Guid> ids;
        await using (var list = new CmmsDbContext(options, ctx))
            ids = await list.ToolCheckouts.AsNoTracking().Where(c => c.ReturnedAt == null && c.LostAt == null && c.OverdueNotifiedAt == null && c.DueBackAt < now)
                .OrderBy(c => c.DueBackAt).ThenBy(c => c.Id).Select(c => c.Id).Take(take).ToListAsync(ct);
        var done = 0;
        foreach (var id in ids)
        {
            await using var db = new CmmsDbContext(options, ctx);
            try
            {
                var c = await db.ToolCheckouts.FirstOrDefaultAsync(x => x.Id == id, ct);
                if (c is null || c.ReturnedAt is not null || c.LostAt is not null || c.OverdueNotifiedAt is not null || c.DueBackAt >= now) continue;
                await mail.ToolOverdueAsync(db, ctx, c, ct);
                c.OverdueNotifiedAt = now;
                await db.SaveChangesAsync(ct);
                done++;
            }
            // Tried again on the next pass.
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Overdue notice for tool checkout {Checkout} failed", id); }
        }
        return (done, ids.Count);
    }
}
