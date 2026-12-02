using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Platform;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>One organization's numbers for the console (0.29.4): counts only, never its records.</summary>
public sealed record UsageFigures(int Office, int Technicians, int Requesters, int ActivePeople30, DateTimeOffset? LastSignInAt, long StorageBytes,
    int WorkOrders30, int AiActionsMonth, decimal AiCostMonth, int Devices);

/// <summary>
/// How much each organization uses CMX (0.29.4), from what CMX already keeps: people and their roles, sign-ins and devices, attachment
/// sizes, work orders and the AI call log. Measured live for the client page; once a day a row per organization is kept for the history.
/// </summary>
public static class ClientUsage
{
    /// <summary>"Active" people and "recent" work orders: the last 30 days.</summary>
    public static readonly TimeSpan Recent = TimeSpan.FromDays(30);

    /// <summary>
    /// The organization's figures at <paramref name="now"/>, read on a context bound to it: seats by type; people who signed in or were seen
    /// on a device in the last 30 days, and the latest sign-in; the attachments' total size; work orders created in the last 30 days; this
    /// UTC month's AI actions and their estimated cost (every call's); devices still signed in (not signed out, not run out).
    /// </summary>
    public static async Task<UsageFigures> MeasureAsync(DbContextOptions<CmmsDbContext> options, Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId, source: "Console"));
        var seats = await Seats.CountAsync(db, ct);
        var since = now - Recent;
        var people = db.Users.AsNoTracking().People().Where(u => u.TenantId == tenantId);
        var active = await people.CountAsync(u => u.LastLoginAt >= since || db.UserSessions.Any(s => s.UserId == u.Id && s.LastSeenAt >= since), ct);
        var lastSignIn = await people.MaxAsync(u => u.LastLoginAt, ct);
        var storage = await db.Attachments.AsNoTracking().SumAsync(a => (long?)a.Size, ct) ?? 0;
        var workOrders = await db.WorkOrders.AsNoTracking().CountAsync(w => w.CreatedAt >= since, ct);
        var utc = now.UtcDateTime;
        var monthStart = new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var calls = db.AiCalls.AsNoTracking().Where(c => c.CreatedAt >= monthStart);
        // Actions as the organization's own AI usage page counts them: calls that reached Claude.
        var aiActions = await calls.CountAsync(c => c.Result == AiResult.Answered || c.Result == AiResult.Refused, ct);
        var aiCost = await calls.SumAsync(c => (decimal?)c.EstimatedCost, ct) ?? 0;
        var devices = await db.UserSessions.AsNoTracking().CountAsync(s => s.RevokedAt == null && s.SupportVisitId == null && (s.ExpiresAt == null || s.ExpiresAt > now), ct);
        return new UsageFigures(seats.Office, seats.Technicians, seats.Requesters, active, lastSignIn, storage, workOrders, aiActions, aiCost, devices);
    }

    /// <summary>
    /// The daily job: one <see cref="UsageDay"/> per organization (unconfirmed sign-ups aside) for the UTC date of <paramref name="now"/>,
    /// added or brought up to date, so running it again the same day leaves one row. One organization that fails is logged by its id
    /// and the rest carry on.
    /// </summary>
    public static async Task RecordDayAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)
    {
        var options = sp.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(ClientUsage));
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        List<Guid> ids;
        await using (var root = new CmmsDbContext(options, new FixedTenantContext(null)))
            ids = await root.Tenants.AsNoTracking().Where(t => t.SignUpPendingSince == null).OrderBy(t => t.Id).Select(t => t.Id).ToListAsync(ct);
        foreach (var id in ids)
        {
            try
            {
                var f = await MeasureAsync(options, id, now, ct);
                await using var db = new CmmsDbContext(options, new FixedTenantContext(id, source: "Job"));
                var row = await db.UsageDays.FirstOrDefaultAsync(u => u.Day == day, ct);
                if (row is null) db.UsageDays.Add(row = new UsageDay { TenantId = id, Day = day });
                row.OfficeUsers = f.Office;
                row.Technicians = f.Technicians;
                row.Requesters = f.Requesters;
                row.ActivePeople30 = f.ActivePeople30;
                row.StorageBytes = f.StorageBytes;
                row.WorkOrders30 = f.WorkOrders30;
                row.AiActionsMonth = f.AiActionsMonth;
                row.AiCostMonth = f.AiCostMonth;
                row.Devices = f.Devices;
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The id and the exception type only: a database failure's message can carry the server's address.
                log.LogError("Usage figures failed for {TenantId} ({Error})", id, ex.GetType().Name);
            }
        }
    }
}
