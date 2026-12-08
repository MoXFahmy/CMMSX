using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Imports;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The console's shadow-mode routes for one client (0.45.0), on the data-import group (<c>/api/operator/clients/{id}/data-import/shadow</c>): start
/// it, sync now, stop it. All Owner only. While a client is in shadow, CMX copies its live 4CSQL database every night
/// (<see cref="LegacyImportScheduler"/>) and its people look around without changing anything; Go live (<see cref="LegacyImportEndpoints"/>) ends it
/// and removes the link. The checks are the import's own: <see cref="LegacyImportRules.CanImport"/> and <see cref="LegacyImportRules.CanSync"/>,
/// with D5's check of the link. Nothing here reads or answers the link's details.
/// </summary>
public static class ShadowEndpoints
{
    /// <param name="imports">The client's data-import group (<see cref="LegacyImportEndpoints.MapLegacyImportEndpoints"/>).</param>
    public static void MapShadowEndpoints(this RouteGroupBuilder imports)
    {
        imports.MapPost("/shadow/start", StartAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        imports.MapPost("/shadow/sync", SyncAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        imports.MapPost("/shadow/stop", StopAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
    }

    /// <param name="ApplyRemovals">Lets this sync through the "4CSQL returned none" and "more than 10 %" holds, once (D7).</param>
    /// <param name="Final">The last sync before switch day: it does not wait for the night, however large the link is (D15).</param>
    private sealed record SyncRequest(bool ApplyRemovals = false, bool Final = false);

    /// <summary>
    /// Starts shadow sync (an Owner): an import from the client's own live link, the first copy, with D5's check of the link (400 with its words
    /// when there is none or it was not checked since the link was saved), <see cref="LegacyImportRules.CanImport"/>, and one job at a time (409). The same
    /// save puts the client in shadow sync (<c>ShadowSince</c>) and records who started it on the link, who is e-mailed when it keeps failing.
    /// A practice copy runs none (<see cref="LegacyImportTexts.PracticeNoShadow"/>). Logs <c>ShadowSyncStarted</c>.
    /// </summary>
    private static async Task<IResult> StartAsync(Guid id, HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        var config = sp.GetRequiredService<IConfiguration>();
        await using var db = LegacyImportEndpoints.ClientDb(sp, id);
        var t = await ConsoleClientEndpoints.Clients(db).FirstOrDefaultAsync(x => x.Id == id, ct); // tracked: the import's save sets ShadowSince
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        // The brief's order: no link, practice, link not checked, CanImport, then an open job (409): ImportFromLinkAsync asks about the link and the
        // check, then queues (the 409 is its last word). A practice copy and "already on" are asked here, after "no link" and before the rest.
        if (!await db.LegacyLinks.AsNoTracking().AnyAsync(l => l.SharedFromTenantId == null, ct)) return OperatorAuth.Problem(LegacyImportTexts.NoLink);
        if (t.Practice) return OperatorAuth.Problem(LegacyImportTexts.PracticeNoShadow);
        if (t.ShadowSince is not null) return OperatorAuth.Problem(LegacyImportTexts.ShadowAlready);
        return await LegacyImportEndpoints.ImportFromLinkAsync(db, http, t, config, ct, startShadow: true);
    }

    /// <summary>
    /// Queues a sync of the live link now (an Owner; <c>{ applyRemovals, final }</c>), when <see cref="LegacyImportRules.CanSync"/> allows it (400 with
    /// its words otherwise) and no other job of the client is open (409). A sync whose link's last passed check measured more than the window's large
    /// size waits for the night, unless it is <c>final</c> (D15). Logs <c>SyncNow</c>, or <c>FinalSync</c> when final, and <c>RemovalsLetThrough</c>
    /// when removals are let through.
    /// </summary>
    private static async Task<IResult> SyncAsync(Guid id, [FromBody] SyncRequest? req, HttpContext http, CancellationToken ct)
    {
        req ??= new SyncRequest();
        var sp = http.RequestServices;
        var config = sp.GetRequiredService<IConfiguration>();
        await using var db = LegacyImportEndpoints.ClientDb(sp, id);
        var t = await ConsoleClientEndpoints.Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        if (await db.LegacyImportJobs.AsNoTracking().AnyAsync(j => LegacyImportEndpoints.Open.Contains(j.Status), ct))
            return OperatorAuth.Problem(LegacyImportTexts.AlreadyQueued, StatusCodes.Status409Conflict);
        var facts = await LegacyImportRules.SyncFactsAsync(db, LegacyImportRules.LimitMb(config), ct);
        if (LegacyImportRules.CanSync(facts) is { } refusal) return OperatorAuth.Problem(refusal);
        var link = await db.LegacyLinks.AsNoTracking().FirstAsync(ct); // CanSync saw one
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var now = DateTimeOffset.UtcNow;
        var start = req.Final ? now : LegacyImportRules.NextStart(now, facts.LastCheckMb, ImportWindow.From(config));
        DateTimeOffset? notBefore = start > now ? start : null;
        var job = new LegacyImportJob
        {
            TenantId = id, LinkId = link.Id, Kind = LegacyJobKind.Sync, Status = notBefore is null ? LegacyJobStatus.Queued : LegacyJobStatus.Waiting,
            NotBefore = notBefore, ApplyRemovals = req.ApplyRemovals, Final = req.Final, StartedBy = me.FullName, OperatorId = me.Id, CreatedAt = now,
        };
        if (req.ApplyRemovals) OperatorLog.Add(db, me.FullName, me.Id, "RemovalsLetThrough", id, t.Name, new { jobId = job.Id });
        return await LegacyImportEndpoints.QueueAsync(db, http, t, me, job, req.Final ? "FinalSync" : "SyncNow",
            new { jobId = job.Id, linkId = link.Id, applyRemovals = req.ApplyRemovals, final = req.Final, notBefore }, ct);
    }

    /// <summary>
    /// Stops shadow sync (an Owner): no more nightly syncs, and a sync still queued or waiting is stopped; one that is running goes on. Everything
    /// stays: the copied data, the setup stage and the link. Refused when shadow sync is off. Logs <c>ShadowSyncStopped</c>.
    /// </summary>
    private static async Task<IResult> StopAsync(Guid id, HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        await using var db = LegacyImportEndpoints.ClientDb(sp, id);
        var t = await ConsoleClientEndpoints.Clients(db).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        if (t.ShadowSince is not { } since) return OperatorAuth.Problem(LegacyImportTexts.NotShadow);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        t.ShadowSince = null;
        OperatorLog.Add(db, me.FullName, me.Id, "ShadowSyncStopped", id, t.Name, new { shadowSince = since });
        // Off first, so the scheduler queues no new sync; then the one waiting is stopped, only from the state it was read in (it may start meanwhile).
        if (!await ConsoleClientEndpoints.SavedAsync(db, id, ct)) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        var now = DateTimeOffset.UtcNow;
        var stopped = await db.LegacyImportJobs.Where(j => j.Kind == LegacyJobKind.Sync && (j.Status == LegacyJobStatus.Queued || j.Status == LegacyJobStatus.Waiting))
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, LegacyJobStatus.Stopped).SetProperty(j => j.FinishedAt, now), ct);
        SubscriptionGate.Invalidate(sp.GetRequiredService<IMemoryCache>(), id);
        sp.GetRequiredService<LegacyImportScheduler>().Wake();
        return Results.Ok(new { ok = true, stoppedSyncs = stopped });
    }
}
