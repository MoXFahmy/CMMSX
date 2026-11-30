using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The console's 4CSQL import routes for one client, under <c>/api/operator/clients/{id}/data-import</c> (0.29.7). Go live is here;
/// the backup, check and import routes join it.
/// </summary>
public static class LegacyImportEndpoints
{
    /// <summary>A job in any of these states is still waiting or running.</summary>
    private static readonly LegacyJobStatus[] Open = [LegacyJobStatus.Queued, LegacyJobStatus.Waiting, LegacyJobStatus.Starting, LegacyJobStatus.Running, LegacyJobStatus.Stopping];

    /// <param name="console">The console group from <see cref="OperatorAuth.MapConsole"/>.</param>
    public static void MapLegacyImportEndpoints(this RouteGroupBuilder console)
    {
        var imports = console.MapGroup("/clients/{id:guid}/data-import");
        imports.MapPost("/go-live", GoLiveAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
    }

    /// <summary>A context bound to one organization that acts as CWorks: what it writes to the client's activity log is CWorks'.</summary>
    private static CmmsDbContext ClientDb(IServiceProvider sp, Guid tenantId) =>
        new(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenantId, null, "CWorks", "CWorks"));

    /// <summary>
    /// Ends the client's setup stage for good (an Owner, after the console's confirmation). Refused while a check or import is still
    /// waiting or running. The client's people can change things from now on and 4CSQL imports are closed. Each PM schedule that
    /// fell due during setup is moved to its last occurrence on or before today, so the next hourly PM run makes one work order for it,
    /// not one per missed occurrence. Both logs record it, and the gate forgets what it knew at once.
    /// </summary>
    private static async Task<IResult> GoLiveAsync(Guid id, HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        var now = DateTimeOffset.UtcNow;
        await using var db = ClientDb(sp, id);
        var t = await ConsoleClientEndpoints.Clients(db).FirstOrDefaultAsync(x => x.Id == id, ct); // not one being deleted
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        if (t.SetupSince is not { } since) return OperatorAuth.Problem(LegacyImportTexts.NotInSetup);
        if (await db.LegacyImportJobs.AsNoTracking().AnyAsync(j => Open.Contains(j.Status), ct)) return OperatorAuth.Problem(LegacyImportTexts.WaitForImport);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        t.WentLiveAt = now;
        t.SetupSince = null;
        AuditLog.Event(db, "Organization", id, "WentLive", new { setupSince = since, wentLiveAt = now });
        OperatorLog.Add(db, me.FullName, me.Id, "WentLive", id, t.Name, new { setupSince = since, wentLiveAt = now });
        // The schedules and the stage change are saved together; the generator's own "today" (UTC), as for a resumed organization.
        var moved = await PmGenerator.LeaveOneDueAsync(db, DateOnly.FromDateTime(now.UtcDateTime), ct);
        if (!await ConsoleClientEndpoints.SavedAsync(db, id, ct)) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        SubscriptionGate.Invalidate(sp.GetRequiredService<IMemoryCache>(), id);
        return Results.Ok(new { ok = true, wentLiveAt = now, schedulesMoved = moved.Count });
    }
}
