using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The console's 4CSQL import routes for one client, under <c>/api/operator/clients/{id}/data-import</c> (0.29.7). Go live and the backup's
/// upload are here; the check and import routes join them.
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
        // The backup, all Owner only: start, a link for each part (the browser sends the parts straight to the imports bucket; on disk,
        // PUT sends them through the app), complete, remove.
        imports.MapPost("/backup", StartBackupAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        imports.MapPost("/backup/{backupId:guid}/parts", PartLinksAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        imports.MapPut("/backup/{backupId:guid}/parts/{number:int}", PutPartAsync).RequireAuthorization(OperatorAuth.OwnerPolicy)
            .WithMetadata(new RequestSizeLimitAttribute(DiskPutLimit));
        imports.MapPost("/backup/{backupId:guid}/complete", CompleteBackupAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        imports.MapDelete("/backup", RemoveBackupAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
    }

    /// <summary>The most one part may weigh through the app's own disk store (its parts are 16 MB).</summary>
    private const long DiskPutLimit = 32L * 1024 * 1024;
    private const int MaxPartNumber = 10_000;
    private const int MaxLinksAtOnce = 1_000;

    private sealed record StartBackupRequest(string? FileName, long Bytes);
    private sealed record PartLinksRequest(int[]? Numbers);
    private sealed record CompletePart(int Number, string? ETag);
    private sealed record CompleteBackupRequest(List<CompletePart>? Parts);

    private static ILogger Log(HttpContext http) => http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("LegacyBackups");

    /// <summary>Removes an object or ends an unfinished upload, once the row that names it has been saved. A failure is logged by its type only (the bucket's own words can name it); the bucket empties itself in 7 days.</summary>
    private static async Task TryRemoveAsync(IBackupStore store, ILogger log, string key, string? uploadId, CancellationToken ct)
    {
        try
        {
            if (uploadId is not null) await store.AbortAsync(key, uploadId, ct);
            else await store.DeleteAsync(key, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("A backup's object couldn't be removed ({Error})", e.GetType().Name);
        }
    }

    /// <summary>
    /// Starts an upload of a backup (<c>{ fileName, bytes }</c>): a name ending <c>.bak</c>, more than 0 and at most 15 GB. A backup still being
    /// uploaded is aborted and replaced; the one that is ready stays until this one is. Refused while a check or import is running.
    /// </summary>
    private static async Task<IResult> StartBackupAsync(Guid id, StartBackupRequest req, HttpContext http, CancellationToken ct)
    {
        var name = Path.GetFileName((req.FileName ?? "").Replace('\\', '/')).Trim();
        if (name.Length is <= 4 or > 200 || !name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) || req.Bytes is <= 0 or > BackupLimits.MaxBytes)
            return OperatorAuth.Problem(LegacyImportTexts.ChooseBackup);
        var sp = http.RequestServices;
        var store = sp.GetRequiredService<IBackupStore>();
        await using var db = ClientDb(sp, id);
        var t = await ConsoleClientEndpoints.Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        if (await db.LegacyImportJobs.AsNoTracking().AnyAsync(j => Open.Contains(j.Status), ct)) return OperatorAuth.Problem(LegacyImportTexts.WaitForImport);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var now = DateTimeOffset.UtcNow;

        var backup = new LegacyBackup
        {
            TenantId = id, StorageKey = "", FileName = name, Bytes = req.Bytes, Status = LegacyBackupStatus.Uploading,
            UploadedBy = me.FullName, OperatorId = me.Id, StartedAt = now,
        };
        backup.StorageKey = BackupLimits.KeyOf(id, backup.Id);
        var start = await store.StartAsync(backup.StorageKey, req.Bytes, ct);
        backup.UploadId = start.UploadId;
        db.LegacyBackups.Add(backup);
        var replaced = await db.LegacyBackups.Where(b => b.Status == LegacyBackupStatus.Uploading && b.Id != backup.Id).ToListAsync(ct);
        var toAbort = replaced.Select(b => (b.StorageKey, b.UploadId)).ToList();
        foreach (var old in replaced) { old.Status = LegacyBackupStatus.Removed; old.RemovedAt = now; old.UploadId = null; }
        if (!await ConsoleClientEndpoints.SavedAsync(db, id, ct))
        {
            await TryRemoveAsync(store, Log(http), backup.StorageKey, start.UploadId, ct);
            return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        }
        foreach (var (key, uploadId) in toAbort) await TryRemoveAsync(store, Log(http), key, uploadId, ct);
        var parts = (int)((req.Bytes + start.PartSize - 1) / start.PartSize);
        return Results.Ok(new { backupId = backup.Id, uploadId = start.UploadId, partSize = start.PartSize, parts });
    }

    /// <summary>The backup of this client that is still being uploaded, tracked; null when there is none (or it is another client's).</summary>
    private static Task<LegacyBackup?> UploadingAsync(CmmsDbContext db, Guid backupId, CancellationToken ct) =>
        db.LegacyBackups.FirstOrDefaultAsync(b => b.Id == backupId && b.Status == LegacyBackupStatus.Uploading && b.UploadId != null, ct);

    /// <summary>Links, in the order asked, to send parts (<c>{ numbers }</c>, 1 to 10,000, at most 1,000 at once) to: for an hour on S3.</summary>
    private static async Task<IResult> PartLinksAsync(Guid id, Guid backupId, PartLinksRequest req, HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        await using var db = ClientDb(sp, id);
        if (!await ConsoleClientEndpoints.Clients(db).AsNoTracking().AnyAsync(x => x.Id == id, ct)) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        var backup = await UploadingAsync(db, backupId, ct);
        if (backup is null) return OperatorAuth.Problem(LegacyImportTexts.BackupNotFound, StatusCodes.Status404NotFound);
        if (req.Numbers is not { Length: > 0 and <= MaxLinksAtOnce } numbers || numbers.Any(n => n is < 1 or > MaxPartNumber))
            return OperatorAuth.Problem($"Ask for 1 to {MaxLinksAtOnce} part numbers, each from 1 to {MaxPartNumber}.");
        var urls = await sp.GetRequiredService<IBackupStore>().PartUrlsAsync(backup.StorageKey, backup.UploadId!, numbers, ct);
        return Results.Ok(new { urls });
    }

    /// <summary>
    /// The disk store's way to take a part (the body of the PUT); not there when the imports bucket is set, where the browser sends parts to
    /// S3 itself. Answers the part's ETag, in the body and in the header, as S3 does.
    /// </summary>
    private static async Task<IResult> PutPartAsync(Guid id, Guid backupId, int number, HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        if (sp.GetRequiredService<IBackupStore>() is not DiskBackupStore disk) return Results.NotFound();
        await using var db = ClientDb(sp, id);
        if (!await ConsoleClientEndpoints.Clients(db).AsNoTracking().AnyAsync(x => x.Id == id, ct)) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        var backup = await db.LegacyBackups.AsNoTracking().FirstOrDefaultAsync(b => b.Id == backupId && b.Status == LegacyBackupStatus.Uploading && b.UploadId != null, ct);
        if (backup is null) return OperatorAuth.Problem(LegacyImportTexts.BackupNotFound, StatusCodes.Status404NotFound);
        if (number is < 1 or > MaxPartNumber) return OperatorAuth.Problem(LegacyImportTexts.UploadIncomplete);
        try
        {
            var etag = await disk.PutPartAsync(backup.StorageKey, backup.UploadId!, number, http.Request.Body, ct);
            http.Response.Headers.ETag = $"\"{etag}\"";
            return Results.Ok(new { etag });
        }
        catch (BackupUploadException) { return OperatorAuth.Problem(LegacyImportTexts.UploadIncomplete); }
    }

    /// <summary>
    /// Finishes an upload (<c>{ parts: [{ number, etag }] }</c>, numbered 1, 2, 3 ... in order). The object must be exactly the size announced, or it
    /// is thrown away and the backup removed. It becomes the client's ready backup; the one it replaces is deleted. Logs <c>BackupUploaded</c>.
    /// </summary>
    private static async Task<IResult> CompleteBackupAsync(Guid id, Guid backupId, CompleteBackupRequest req, HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        var store = sp.GetRequiredService<IBackupStore>();
        await using var db = ClientDb(sp, id);
        var t = await ConsoleClientEndpoints.Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        var backup = await UploadingAsync(db, backupId, ct);
        if (backup is null) return OperatorAuth.Problem(LegacyImportTexts.BackupNotFound, StatusCodes.Status404NotFound);
        var sent = req.Parts;
        if (sent is not { Count: > 0 and <= MaxPartNumber } || sent.Select((p, i) => p.Number == i + 1 && !string.IsNullOrWhiteSpace(p.ETag) && p.ETag.Length <= 200).Contains(false))
            return OperatorAuth.Problem(LegacyImportTexts.UploadIncomplete);
        var log = Log(http);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var key = backup.StorageKey;
        try { await store.CompleteAsync(key, backup.UploadId!, sent.Select(p => new BackupPart(p.Number, p.ETag!)).ToList(), ct); }
        catch (BackupUploadException) { return OperatorAuth.Problem(LegacyImportTexts.UploadIncomplete); }

        var now = DateTimeOffset.UtcNow;
        var size = await store.SizeAsync(key, ct);
        if (size != backup.Bytes)
        {
            backup.Status = LegacyBackupStatus.Removed;
            backup.RemovedAt = now;
            backup.UploadId = null;
            await ConsoleClientEndpoints.SavedAsync(db, id, ct); // a client deleted meanwhile has no row to save; the object goes either way
            await TryRemoveAsync(store, log, key, null, ct);
            return OperatorAuth.Problem(LegacyImportTexts.WrongSize);
        }
        var previous = await db.LegacyBackups.Where(b => b.Status == LegacyBackupStatus.Ready && b.Id != backup.Id).ToListAsync(ct);
        foreach (var old in previous) { old.Status = LegacyBackupStatus.Removed; old.RemovedAt = now; }
        backup.Status = LegacyBackupStatus.Ready;
        backup.ReadyAt = now;
        backup.UploadId = null;
        OperatorLog.Add(db, me.FullName, me.Id, "BackupUploaded", id, t.Name, new { backupId, fileName = backup.FileName, bytes = backup.Bytes });
        if (!await ConsoleClientEndpoints.SavedAsync(db, id, ct))
        {
            await TryRemoveAsync(store, log, key, null, ct);
            return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        }
        foreach (var old in previous) await TryRemoveAsync(store, log, old.StorageKey, null, ct);
        return Results.Ok(new { ok = true, backupId, bytes = backup.Bytes });
    }

    /// <summary>
    /// Removes the client's backup now (the ready one, and one still being uploaded): the rows are marked removed and the objects deleted.
    /// Refused while a check or import is running, which reads it. Logs <c>BackupRemoved</c>.
    /// </summary>
    private static async Task<IResult> RemoveBackupAsync(Guid id, HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        var store = sp.GetRequiredService<IBackupStore>();
        await using var db = ClientDb(sp, id);
        var t = await ConsoleClientEndpoints.Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        var held = await db.LegacyBackups.Where(b => b.Status == LegacyBackupStatus.Ready || b.Status == LegacyBackupStatus.Uploading).ToListAsync(ct);
        if (held.Count == 0) return OperatorAuth.Problem(LegacyImportTexts.BackupNotFound, StatusCodes.Status404NotFound);
        if (await db.LegacyImportJobs.AsNoTracking().AnyAsync(j => Open.Contains(j.Status), ct)) return OperatorAuth.Problem(LegacyImportTexts.WaitForImport);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var now = DateTimeOffset.UtcNow;
        var objects = held.Select(b => (b.StorageKey, b.UploadId, b.Id, b.FileName, b.Bytes)).ToList();
        foreach (var b in held) { b.Status = LegacyBackupStatus.Removed; b.RemovedAt = now; b.UploadId = null; }
        foreach (var o in objects) OperatorLog.Add(db, me.FullName, me.Id, "BackupRemoved", id, t.Name, new { backupId = o.Id, fileName = o.FileName, bytes = o.Bytes });
        if (!await ConsoleClientEndpoints.SavedAsync(db, id, ct)) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        var log = Log(http);
        foreach (var o in objects) await TryRemoveAsync(store, log, o.StorageKey, o.UploadId, ct);
        return Results.Ok(new { ok = true });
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
