using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Core.Services;

/// <summary>
/// Gives due dates saved before 0.5.0, or imported, their due time: the end of that day in the organization's time zone
/// (or, while the organization is still on "UTC", the one zone all its sites share). Idempotent: only empty due times.
/// Runs at startup, after sample data and imports, and with the hourly PM scheduler (rows written by an older server during
/// a rolling deploy). The all-organization pass skips organizations still being set up; their import runs its own pass.
/// One UPDATE per run of days with the same UTC offset, so years of imported work take a few statements.
/// </summary>
public static class DueBackfill
{
    public static async Task RunAsync(CmmsDbContext db, CancellationToken ct = default)
    {
        // An organization being set up (a 4CSQL import in progress) is left alone: the importer gives its due dates their due time
        // itself when it ends. Touching its rows mid-import would change the row versions of work orders and requests it is still
        // linking, and its next save would fail as "changed since loaded" (seen in CI when another server started during an import).
        var tenants = await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(t => t.SetupSince == null).Select(t => new { t.Id, t.Settings }).ToListAsync(ct);
        foreach (var t in tenants) await TenantAsync(db, t.Id, t.Settings.TimeZone, int.MaxValue, ct);
    }

    /// <summary>
    /// One organization only, each statement changing at most <paramref name="batch"/> rows (0.29.7: the 4CSQL importer runs while other
    /// clients work, and one statement over a big import's work orders would lock the whole table).
    /// </summary>
    public static async Task RunAsync(CmmsDbContext db, Guid tenantId, int batch, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batch, 1);
        var settings = await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(t => t.Id == tenantId).Select(t => t.Settings).FirstAsync(ct);
        await TenantAsync(db, tenantId, settings.TimeZone, batch, ct);
    }

    /// <summary>One organization's empty due times. A statement leaves out the rows it has given a due time, so it is repeated until it changes fewer than a batch.</summary>
    private static async Task TenantAsync(CmmsDbContext db, Guid tenantId, string? timeZone, int batch, CancellationToken ct)
    {
        var orders = await db.WorkOrders.IgnoreQueryFilters().Where(w => w.TenantId == tenantId && w.DueAt == null && w.DueDate != null)
            .Select(w => w.DueDate!.Value).Distinct().ToListAsync(ct);
        var requests = await db.WorkRequests.IgnoreQueryFilters().Where(r => r.TenantId == tenantId && r.DueAt == null && r.RequiredBy != null)
            .Select(r => r.RequiredBy!.Value).Distinct().ToListAsync(ct);
        if (orders.Count == 0 && requests.Count == 0) return;
        var zone = await ZoneAsync(db, tenantId, timeZone, ct);
        foreach (var (from, to, seconds) in Runs(orders, zone))
        {
            int changed;
            do changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE TOP ({batch}) WorkOrders SET DueAt = TODATETIMEOFFSET(DATEADD(SECOND, {seconds}, CAST(DueDate AS datetime2)), 0)
                WHERE TenantId = {tenantId} AND DueAt IS NULL AND DueDate BETWEEN {from} AND {to}
                """, ct);
            while (changed == batch);
        }
        foreach (var (from, to, seconds) in Runs(requests, zone))
        {
            int changed;
            do changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE TOP ({batch}) WorkRequests SET DueAt = TODATETIMEOFFSET(DATEADD(SECOND, {seconds}, CAST(RequiredBy AS datetime2)), 0)
                WHERE TenantId = {tenantId} AND DueAt IS NULL AND RequiredBy BETWEEN {from} AND {to}
                """, ct);
            while (changed == batch);
        }
    }

    /// <summary>
    /// Consecutive days (of those present) whose end of day has the same UTC offset, with the seconds from midnight UTC to
    /// that end of day. Only listed days have rows, so a range may safely span days that aren't listed.
    /// </summary>
    internal static IEnumerable<(DateOnly From, DateOnly To, int Seconds)> Runs(IEnumerable<DateOnly> days, TimeZoneInfo zone)
    {
        (DateOnly From, DateOnly To, int Seconds)? run = null;
        foreach (var day in days.Order())
        {
            var seconds = (int)(Sla.EndOfDay(day, zone) - new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)).TotalSeconds;
            if (run is { } r && r.Seconds == seconds) { run = (r.From, day, seconds); continue; }
            if (run is { } done) yield return done;
            run = (day, day, seconds);
        }
        if (run is { } last) yield return last;
    }

    private static async Task<TimeZoneInfo> ZoneAsync(CmmsDbContext db, Guid tenantId, string? configured, CancellationToken ct)
    {
        if (configured is { Length: > 0 } && configured != "UTC" && TimeZoneInfo.TryFindSystemTimeZoneById(configured, out var zone)) return zone;
        var siteZones = (await db.Sites.IgnoreQueryFilters().Where(s => s.TenantId == tenantId && s.TimeZone != null).Select(s => s.TimeZone!).Distinct().ToListAsync(ct))
            .Select(id => TimeZoneInfo.TryFindSystemTimeZoneById(id, out var z) ? z : null).OfType<TimeZoneInfo>().DistinctBy(z => z.Id).ToList();
        return siteZones.Count == 1 ? siteZones[0] : Sla.Zone(configured);
    }
}
