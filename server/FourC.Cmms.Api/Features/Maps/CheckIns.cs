using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Maps;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Maps;

/// <summary>
/// 0.42.0 (C12, C13): a technician's check-in at a job, made once when they press the button. Only how far from the job they were is kept (with
/// the phone's accuracy, whether that was near and which point it was measured to), never where they were: the fix is neither stored nor logged.
/// </summary>
public static class CheckIns
{
    public static void MapCheckInEndpoints(this RouteGroupBuilder api) =>
        // [{ id, at, employeeName, distanceM, accuracyM, near, pointSource }], newest first; no coordinates.
        api.MapGet("/work-orders/{id:guid}/check-ins", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            if (!await db.WorkOrders.AnyAsync(w => w.Id == id, ct)) return Results.NotFound();
            var rows = await db.WorkOrderCheckIns.AsNoTracking().Where(c => c.WorkOrderId == id)
                .OrderByDescending(c => c.At).ThenByDescending(c => c.CreatedAt)
                .Select(c => new { c.Id, c.At, c.EmployeeName, c.DistanceM, c.AccuracyM, c.Near, c.PointSource })
                .ToListAsync(ct);
            return Results.Ok(rows);
        }).RequirePermission(Permissions.WorkOrdersView).WithTags("Work orders");

    /// <summary>
    /// The phone's <c>checkin.add</c> (D14), inside the outbox's transaction: refused while check-in or maps are off for the organization (as it is
    /// when the change arrives), at 0, 0 or out of range, or on a job without a point. A second press by the same person on the same job within
    /// 5 minutes either side is answered "done" with no new row. Refusals are <see cref="DomainException"/>s, recorded as "rejected".
    /// </summary>
    public static async Task<TechEndpoints.Answer> AddAsync(CmmsDbContext db, ITenantContext ctx, MapOptions maps, Guid? workOrderId, double latitude,
        double longitude, int accuracyM, DateTimeOffset at, CancellationToken ct)
    {
        var settings = await SlaQueries.SettingsAsync(db, ct);
        if (!MapSwitch.IsOn(maps, settings) || !settings.Maps.CheckIn) throw new DomainException(CheckInRules.Off);
        if (Geo.Problems(latitude, longitude).FirstOrDefault() is { Message: { } problem }) throw new DomainException(problem);
        var me = await db.Employees.AsNoTracking().Where(e => e.UserId == ctx.UserId && e.IsActive).Select(e => new { e.Id, e.FullName }).FirstOrDefaultAsync(ct)
            ?? throw new DomainException("Your account isn't linked to an employee.");
        var job = (workOrderId is { } id ? await db.WorkOrders.AsNoTracking().Where(w => w.Id == id)
                .Select(w => new TechMapEndpoints.PhoneJob(w.Id, w.Latitude, w.Longitude, w.AssetId, w.ChainageFromKm, w.ChainageToKm, w.LocationId, w.SiteId, false))
                .FirstOrDefaultAsync(ct) : null)
            ?? throw new DomainException("This work order no longer exists.");
        var (chain, rounds) = await TechMapEndpoints.ChainAsync(db, [job], ct);
        var point = TechMapEndpoints.Point(chain, rounds, job) ?? throw new DomainException(CheckInRules.NoPosition);

        var earlier = await db.WorkOrderCheckIns.AsNoTracking().Where(c => c.WorkOrderId == job.Id && c.EmployeeId == me.Id).Select(c => c.At).ToListAsync(ct);
        if (earlier.Any(previous => CheckInRules.Repeat(previous, at))) return new TechEndpoints.Answer("done");

        var accuracy = (short)Math.Clamp(accuracyM, 0, short.MaxValue);
        var distance = (int)Math.Round(Geo.DistanceM(latitude, longitude, point.Lat, point.Lng), MidpointRounding.AwayFromZero);
        db.WorkOrderCheckIns.Add(new WorkOrderCheckIn
        {
            WorkOrderId = job.Id, EmployeeId = me.Id, EmployeeName = me.FullName, At = at, DistanceM = distance, AccuracyM = accuracy,
            Near = CheckInRules.Near(distance, accuracy, settings.Maps.CheckInRadiusM), PointSource = point.Source, CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync(ct);
        return new TechEndpoints.Answer("done");
    }
}
