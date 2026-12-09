using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Migration;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The console's 4CSQL import routes for one client, under <c>/api/operator/clients/{id}/data-import</c> (0.29.7): what the section shows, the
/// backup's upload, queuing a check or an import (the <see cref="LegacyImportScheduler"/> starts them), stopping one, its report, and Go live.
/// Any operator reads; only Owners change anything.
/// </summary>
public static class LegacyImportEndpoints
{
    /// <summary>A job in any of these states is still waiting or running.</summary>
    internal static readonly LegacyJobStatus[] Open = LegacyImportRules.OpenStatuses;

    /// <summary>The jobs the section lists, newest first.</summary>
    private const int JobsShown = 20;
    /// <summary>The syncs the view lists, in a list of their own so nightly syncs never push checks and imports out of <c>jobs</c>; D18 keeps this many.</summary>
    private const int SyncsShown = 30;

    /// <param name="console">The console group from <see cref="OperatorAuth.MapConsole"/>.</param>
    public static void MapLegacyImportEndpoints(this RouteGroupBuilder console)
    {
        var imports = console.MapGroup("/clients/{id:guid}/data-import");
        imports.MapGet("", ViewAsync);
        imports.MapGet("/jobs/{jobId:guid}", JobAsync);
        imports.MapLegacyLinkEndpoints(); // 0.45.0: the live link (GET, PUT, PUT shared, DELETE under /link)
        imports.MapShadowEndpoints(); // 0.45.0: shadow mode (start, sync now, stop under /shadow)
        imports.MapPost("/link/test", TestLinkAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        imports.MapPost("/check", CheckAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        imports.MapPost("/import", ImportAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        imports.MapPost("/jobs/{jobId:guid}/stop", StopAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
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
    /// <summary>A check's or an import's source (0.45.0): the live link when <c>fromLink</c>, else the ready backup (also without a body).</summary>
    private sealed record SourceRequest(bool FromLink);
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
    /// Refused while a check or import is waiting or running (it reads the backup this one replaces).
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
        // Completing it removes the ready backup, which a check or import still waiting or running reads. The upload stays as it is (an
        // unfinished upload lasts a day): it can be completed once the job has ended.
        if (await db.LegacyImportJobs.AsNoTracking().AnyAsync(j => Open.Contains(j.Status), ct)) return OperatorAuth.Problem(LegacyImportTexts.WaitForImport);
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

    // ---------------- Checks and imports ----------------

    /// <summary>A check or import as the section lists it; <c>report</c> only when one job is asked for.</summary>
    private sealed record JobView(Guid Id, LegacyJobKind Kind, LegacyJobStatus Status, Guid? BackupId, Guid? LinkId, string StartedBy, DateTimeOffset CreatedAt,
        DateTimeOffset? NotBefore, DateTimeOffset? StartedAt, DateTimeOffset? HeartbeatAt, DateTimeOffset? FinishedAt, string? Stage, int Step, int Steps,
        long Done, long Total, long? MeasuredMb, string? Error, int? Warnings,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? Report = null);

    private static readonly JsonSerializerOptions ReportOptions = new(JsonSerializerDefaults.Web); // reads either casing

    /// <summary>The job's report (counts, warnings, the 4CSQL version, time); null before the machine wrote one, or when it can't be read.</summary>
    private static LegacyReport? ReportOf(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<LegacyReport>(json, ReportOptions); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// The job as the section lists it. A test of the live link keeps its facts (the server's version, the database's size) as the machine wrote
    /// them, and only an Owner is shown them; any other job's report is the import's <see cref="LegacyReport"/>.
    /// </summary>
    private static JobView ViewOf(LegacyImportJob j, bool withReport = false, bool owner = false)
    {
        var report = ReportOf(j.ReportJson);
        object? shown = !withReport ? null
            : j.Kind == LegacyJobKind.TestLink ? (owner ? LegacyLinkEndpoints.FactsOf(j.ReportJson) : null)
            : report;
        return new JobView(j.Id, j.Kind, j.Status, j.BackupId, j.LinkId, j.StartedBy, j.CreatedAt, j.NotBefore, j.StartedAt, j.HeartbeatAt, j.FinishedAt, j.Stage, j.Step,
            j.Steps, j.Done, j.Total, j.MeasuredMb, j.Error, report?.Warnings.Count, shown);
    }

    /// <summary>
    /// The Data import section of a client's page, for any operator: the setup stage, the backup (the ready one, else one still being uploaded), the
    /// newest check of the ready backup, the newest <see cref="JobsShown"/> checks, imports and link tests (<c>jobs</c>), the newest <see cref="SyncsShown"/> syncs (<c>syncs</c>), the database's data size against the limit, the night
    /// window, and why an import of the backup can't start now (<c>importBlocker</c>, the words an Import button shows; null when it can; while
    /// shadow sync is on, D6). 0.45.0: the live link, shadow sync, and the newest check of the link since it was last saved (<c>linkCheck</c>, D5).
    /// </summary>
    private static async Task<IResult> ViewAsync(Guid id, HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        var config = sp.GetRequiredService<IConfiguration>();
        await using var db = ClientDb(sp, id);
        var t = await ConsoleClientEndpoints.Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        var ready = await LegacyImportRules.ReadyBackupAsync(db, ct);
        var backup = ready ?? await db.LegacyBackups.AsNoTracking().Where(b => b.Status == LegacyBackupStatus.Uploading).OrderByDescending(b => b.StartedAt).FirstOrDefaultAsync(ct);
        var lastCheck = ready is null ? null : await LegacyImportRules.LastCheckAsync(db, new LegacySource(ready.Id, null), null, ct);
        var jobs = await db.LegacyImportJobs.AsNoTracking().Where(j => j.Kind != LegacyJobKind.Sync).OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id).Take(JobsShown).ToListAsync(ct);
        var syncs = await db.LegacyImportJobs.AsNoTracking().Where(j => j.Kind == LegacyJobKind.Sync).OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id).Take(SyncsShown).ToListAsync(ct);
        var limitMb = LegacyImportRules.LimitMb(config);
        var window = ImportWindow.From(config);
        var facts = await LegacyImportRules.FactsAsync(db, limitMb, lastCheck, ct);
        var blocker = await db.LegacyImportJobs.AnyAsync(j => Open.Contains(j.Status), ct) ? LegacyImportTexts.AlreadyQueued
            : t.ShadowSince is not null ? LegacyImportTexts.StopShadowFirst
            : ready is null ? LegacyImportTexts.ChooseBackup
            : LegacyImportRules.CanImport(facts);
        var link = await db.LegacyLinks.AsNoTracking().FirstOrDefaultAsync(ct);
        var linkCheck = link is null ? null : await LegacyImportRules.LastCheckAsync(db, new LegacySource(null, link.Id), link.SavedAt, ct);
        return Results.Ok(new
        {
            t.SetupSince, t.WentLiveAt,
            Backup = backup is null ? null : new { backup.Id, backup.FileName, backup.Bytes, backup.Status, backup.UploadedBy, backup.StartedAt, backup.ReadyAt },
            LastCheck = lastCheck is null ? null : ViewOf(lastCheck),
            LinkCheck = linkCheck is null ? null : ViewOf(linkCheck),
            Jobs = jobs.Select(j => ViewOf(j)),
            Syncs = syncs.Select(j => ViewOf(j)),
            facts.DatabaseMb, LimitMb = limitMb,
            NightStart = window.Start.ToString("HH:mm", CultureInfo.InvariantCulture), NightEnd = window.End.ToString("HH:mm", CultureInfo.InvariantCulture),
            NightTimeZone = window.TimeZone, LargeMb = window.LargeMb,
            ImportBlocker = blocker,
            // 0.45.0: the live link (never its details) and whether shadow sync is on, since when and who started it.
            Link = await LegacyLinkEndpoints.LinkViewAsync(db, link, http.User.HasClaim(OperatorAuth.RoleClaim, nameof(OperatorRole.Owner)), ct),
            Shadow = t.ShadowSince is { } since ? new { Since = since, StartedBy = link?.ShadowStartedByName } : null,
        });
    }

    /// <summary>One check or import of the client, with its full report, for any operator.</summary>
    private static async Task<IResult> JobAsync(Guid id, Guid jobId, HttpContext http, CancellationToken ct)
    {
        await using var db = ClientDb(http.RequestServices, id);
        if (!await ConsoleClientEndpoints.Clients(db).AsNoTracking().AnyAsync(x => x.Id == id, ct)) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        var job = await db.LegacyImportJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId, ct);
        return job is null ? OperatorAuth.Problem(LegacyImportTexts.JobNotFound, StatusCodes.Status404NotFound) : Results.Ok(ViewOf(job, withReport: true, owner: http.User.HasClaim(OperatorAuth.RoleClaim, nameof(OperatorRole.Owner))));
    }

    /// <summary>
    /// Queues a check of the client's ready backup, or of its live link with <c>fromLink</c> (an Owner, 0.45.0): the scheduler starts it when it is
    /// its turn, at any hour (a check writes nothing to the client). Refused while another check or import of the client is waiting or running (409);
    /// a check of the backup is refused while shadow sync is on (D6), one of the link when there is none. Logs <c>LegacyCheckQueued</c> (the link's
    /// id, never its details).
    /// </summary>
    private static async Task<IResult> CheckAsync(Guid id, [FromBody] SourceRequest? req, HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        await using var db = ClientDb(sp, id);
        var t = await ConsoleClientEndpoints.Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        if (await db.LegacyImportJobs.AsNoTracking().AnyAsync(j => Open.Contains(j.Status), ct)) return OperatorAuth.Problem(LegacyImportTexts.AlreadyQueued, StatusCodes.Status409Conflict);
        if (req?.FromLink == true)
        {
            var link = await db.LegacyLinks.AsNoTracking().FirstOrDefaultAsync(ct);
            if (link is null) return OperatorAuth.Problem(LegacyImportTexts.NoLink);
            var by = await OperatorAuth.CurrentAsync(db, http.User, ct);
            var check = new LegacyImportJob
            {
                TenantId = id, LinkId = link.Id, Kind = LegacyJobKind.Check, Status = LegacyJobStatus.Queued, StartedBy = by.FullName, OperatorId = by.Id,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            return await QueueAsync(db, http, t, by, check, "LegacyCheckQueued", new { jobId = check.Id, linkId = link.Id }, ct);
        }
        if (t.ShadowSince is not null) return OperatorAuth.Problem(LegacyImportTexts.StopShadowFirst); // D6: while shadow sync is on, the link is the source
        var backup = await LegacyImportRules.ReadyBackupAsync(db, ct);
        if (backup is null) return OperatorAuth.Problem(LegacyImportTexts.BackupNotFound, StatusCodes.Status404NotFound);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var job = new LegacyImportJob
        {
            TenantId = id, BackupId = backup.Id, Kind = LegacyJobKind.Check, Status = LegacyJobStatus.Queued, StartedBy = me.FullName, OperatorId = me.Id,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        return await QueueAsync(db, http, t, me, job, "LegacyCheckQueued", new { jobId = job.Id, backupId = backup.Id, fileName = backup.FileName }, ct);
    }

    /// <summary>
    /// Queues an import of the client's ready backup, or of its live link with <c>fromLink</c> (0.45.0), into the client (an Owner), when
    /// <see cref="LegacyImportRules.CanImport"/> allows it (400 with its words otherwise; from the link, only a check of it since it was last saved
    /// counts, D5). While shadow sync is on neither is queued (D6): the backup's is told to stop shadow sync, the link's to use Sync now. A large
    /// import (its check measured more than <c>Import:LargeImportMb</c>) waits for the night window (<c>Waiting</c> until <c>notBefore</c>); any other is
    /// queued at once. Refused while another check or import of the client is waiting or running (409). The machine checks the rules again when it
    /// starts. Logs <c>LegacyImportQueued</c>.
    /// </summary>
    private static async Task<IResult> ImportAsync(Guid id, [FromBody] SourceRequest? req, HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        var config = sp.GetRequiredService<IConfiguration>();
        await using var db = ClientDb(sp, id);
        var t = await ConsoleClientEndpoints.Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        if (await db.LegacyImportJobs.AsNoTracking().AnyAsync(j => Open.Contains(j.Status), ct)) return OperatorAuth.Problem(LegacyImportTexts.AlreadyQueued, StatusCodes.Status409Conflict);
        var fromLink = req?.FromLink == true;
        if (t.ShadowSince is not null) return OperatorAuth.Problem(fromLink ? LegacyImportTexts.UseSyncNow : LegacyImportTexts.StopShadowFirst); // D6
        if (fromLink) return await ImportFromLinkAsync(db, http, t, config, ct);
        var backup = await LegacyImportRules.ReadyBackupAsync(db, ct);
        if (backup is null) return OperatorAuth.Problem(LegacyImportTexts.BackupNotFound, StatusCodes.Status404NotFound);
        var check = await LegacyImportRules.LastCheckAsync(db, new LegacySource(backup.Id, null), null, ct);
        if (LegacyImportRules.CanImport(await LegacyImportRules.FactsAsync(db, LegacyImportRules.LimitMb(config), check, ct)) is { } refusal)
            return OperatorAuth.Problem(refusal);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var now = DateTimeOffset.UtcNow;
        var notBefore = LegacyImportRules.NextStart(now, check!.MeasuredMb, ImportWindow.From(config));
        var job = new LegacyImportJob
        {
            TenantId = id, BackupId = backup.Id, Kind = LegacyJobKind.Import, Status = notBefore > now ? LegacyJobStatus.Waiting : LegacyJobStatus.Queued,
            NotBefore = notBefore, StartedBy = me.FullName, OperatorId = me.Id, CreatedAt = now,
        };
        return await QueueAsync(db, http, t, me, job, "LegacyImportQueued",
            new { jobId = job.Id, backupId = backup.Id, fileName = backup.FileName, measuredMb = check.MeasuredMb, notBefore }, ct);
    }

    /// <summary>
    /// An import of the client's live link (<see cref="ImportAsync"/> with <c>fromLink</c>): it needs a check of the link that passed since the link was
    /// last saved (D5). With <paramref name="startShadow"/> (Start shadow sync, <see cref="ShadowEndpoints"/>; <paramref name="t"/> is then a tracked
    /// row) the same import is the first copy of shadow mode: the same save also puts the client in shadow sync and records who started it, and the
    /// operator log says <c>ShadowSyncStarted</c> in place of <c>LegacyImportQueued</c>.
    /// </summary>
    internal static async Task<IResult> ImportFromLinkAsync(CmmsDbContext db, HttpContext http, Tenant t, IConfiguration config, CancellationToken ct, bool startShadow = false)
    {
        var link = startShadow ? await db.LegacyLinks.FirstOrDefaultAsync(ct) : await db.LegacyLinks.AsNoTracking().FirstOrDefaultAsync(ct);
        if (link is null) return OperatorAuth.Problem(LegacyImportTexts.NoLink);
        var source = new LegacySource(null, link.Id);
        var check = await LegacyImportRules.LastCheckAsync(db, source, link.SavedAt, ct);
        if (LegacyImportRules.CanImport(await LegacyImportRules.FactsAsync(db, LegacyImportRules.LimitMb(config), check, ct), source) is { } refusal)
            return OperatorAuth.Problem(refusal);
        // Start shadow sync asks this last (the other callers asked it first, in ImportAsync): a client with no link or an unchecked one hears that, not a 409.
        if (startShadow && await db.LegacyImportJobs.AsNoTracking().AnyAsync(j => Open.Contains(j.Status), ct))
            return OperatorAuth.Problem(LegacyImportTexts.AlreadyQueued, StatusCodes.Status409Conflict);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var now = DateTimeOffset.UtcNow;
        var notBefore = LegacyImportRules.NextStart(now, check!.MeasuredMb, ImportWindow.From(config));
        var job = new LegacyImportJob
        {
            TenantId = t.Id, LinkId = link.Id, Kind = LegacyJobKind.Import, Status = notBefore > now ? LegacyJobStatus.Waiting : LegacyJobStatus.Queued,
            NotBefore = notBefore, StartedBy = me.FullName, OperatorId = me.Id, CreatedAt = now,
        };
        if (!startShadow) return await QueueAsync(db, http, t, me, job, "LegacyImportQueued", new { jobId = job.Id, linkId = link.Id, measuredMb = check.MeasuredMb, notBefore }, ct);
        t.ShadowSince = now;
        link.ShadowStartedById = me.Id;
        link.ShadowStartedByName = me.FullName;
        var queued = await QueueAsync(db, http, t, me, job, "ShadowSyncStarted", new { jobId = job.Id, linkId = link.Id, measuredMb = check.MeasuredMb, notBefore }, ct);
        SubscriptionGate.Invalidate(http.RequestServices.GetRequiredService<IMemoryCache>(), t.Id); // the gate forgets what it knew at once
        return queued;
    }

    /// <summary>
    /// Queues a test of the client's live link (an Owner, 0.45.0): the machine opens it, checks its login can only read (D13) and reports what the server
    /// and the database are (<see cref="LinkFacts"/>), reading none of the client's data. Refused when there is no link (400) and while another check
    /// or import of the client is waiting or running (409). Logs <c>LegacyLinkTested</c> (the link's id, never its details).
    /// </summary>
    private static async Task<IResult> TestLinkAsync(Guid id, HttpContext http, CancellationToken ct)
    {
        await using var db = ClientDb(http.RequestServices, id);
        var t = await ConsoleClientEndpoints.Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        if (await db.LegacyImportJobs.AsNoTracking().AnyAsync(j => Open.Contains(j.Status), ct)) return OperatorAuth.Problem(LegacyImportTexts.AlreadyQueued, StatusCodes.Status409Conflict);
        var link = await db.LegacyLinks.AsNoTracking().FirstOrDefaultAsync(ct);
        if (link is null) return OperatorAuth.Problem(LegacyImportTexts.NoLink);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var job = new LegacyImportJob
        {
            TenantId = id, LinkId = link.Id, Kind = LegacyJobKind.TestLink, Status = LegacyJobStatus.Queued, StartedBy = me.FullName, OperatorId = me.Id,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        return await QueueAsync(db, http, t, me, job, "LegacyLinkTested", new { jobId = job.Id, linkId = link.Id }, ct);
    }

    /// <summary>
    /// Saves a queued job with its operator log line, under the client's row lock (a client whose deletion started takes none: 404). Of two requests
    /// queuing at once, the second meets the one-open-job index and is told so (409). Wakes the scheduler.
    /// </summary>
    internal static async Task<IResult> QueueAsync(CmmsDbContext db, HttpContext http, Tenant t, ConsoleOperator me, LegacyImportJob job, string action, object changes,
        CancellationToken ct)
    {
        db.LegacyImportJobs.Add(job);
        OperatorLog.Add(db, me.FullName, me.Id, action, t.Id, t.Name, changes);
        try
        {
            if (!await ConsoleClientEndpoints.SavedAsync(db, t.Id, ct)) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        }
        catch (DbUpdateException e) when (Unique.Violated(e))
        {
            return OperatorAuth.Problem(LegacyImportTexts.AlreadyQueued, StatusCodes.Status409Conflict);
        }
        http.RequestServices.GetRequiredService<LegacyImportScheduler>().Wake();
        return Results.Ok(new { job.Id, job.Kind, job.Status, job.NotBefore });
    }

    /// <summary>
    /// Stops a check or import (an Owner). One still waiting is stopped at once; one starting or running is <c>Stopping</c> until the scheduler has
    /// stopped its machine (whatever it saved stays). Asking again while it stops changes nothing; an ended one is refused. Logs <c>LegacyJobStopped</c>.
    /// </summary>
    private static async Task<IResult> StopAsync(Guid id, Guid jobId, HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        await using var db = ClientDb(sp, id);
        var t = await ConsoleClientEndpoints.Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        var job = await db.LegacyImportJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId, ct);
        if (job is null) return OperatorAuth.Problem(LegacyImportTexts.JobNotFound, StatusCodes.Status404NotFound);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var now = DateTimeOffset.UtcNow;
        // Each change only from the state it stops: the scheduler may start the job, or its machine finish it, at the same moment.
        LegacyJobStatus? to =
            await db.LegacyImportJobs.Where(j => j.Id == jobId && (j.Status == LegacyJobStatus.Queued || j.Status == LegacyJobStatus.Waiting))
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, LegacyJobStatus.Stopped).SetProperty(j => j.FinishedAt, now), ct) == 1 ? LegacyJobStatus.Stopped
            : await db.LegacyImportJobs.Where(j => j.Id == jobId && (j.Status == LegacyJobStatus.Starting || j.Status == LegacyJobStatus.Running))
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, LegacyJobStatus.Stopping), ct) == 1 ? LegacyJobStatus.Stopping
            : null;
        if (to is not { } status)
        {
            var current = await db.LegacyImportJobs.AsNoTracking().Where(j => j.Id == jobId).Select(j => j.Status).FirstAsync(ct);
            return current == LegacyJobStatus.Stopping ? Results.Ok(new { job.Id, Status = current }) : OperatorAuth.Problem(LegacyImportTexts.JobEnded);
        }
        OperatorLog.Add(db, me.FullName, me.Id, "LegacyJobStopped", id, t.Name, new { jobId, kind = job.Kind.ToString(), from = job.Status.ToString(), to = status.ToString() });
        await db.SaveChangesAsync(ct);
        sp.GetRequiredService<LegacyImportScheduler>().Wake();
        return Results.Ok(new { job.Id, Status = status });
    }

    /// <summary>A context bound to one organization that acts as CWorks: what it writes to the client's activity log is CWorks'.</summary>
    internal static CmmsDbContext ClientDb(IServiceProvider sp, Guid tenantId) =>
        new(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenantId, null, "CWorks", "CWorks"));

    /// <summary>
    /// Go live's part of the live link (0.45.0), in two halves so nothing irreversible happens before Go live is saved and nothing is left without
    /// an owner after it. <see cref="StageLinkEnd"/> runs before the save and only reads: who shared the link. The link row stays in Go live's save.
    /// <see cref="FinishLinkEndAsync"/> runs after it, in one guarded block: stop the waiting syncs, delete the secret and the sharers' rows
    /// (<see cref="LegacyLinkRemoval"/>, D4), then remove the owner's row and log <c>LegacyLinkRemoved</c> (reason "Go live") in a second save. If any
    /// step throws, the owner's row stays (so <c>DELETE /link</c>, allowed now that shadow sync is off, or the client's deletion, finishes it) and
    /// <c>LegacyLinkRemoveFailed</c> is logged. Go live stays applied either way. A client without a link has nothing to do.
    /// </summary>
    private sealed record LinkEnd(Guid LinkId, string SecretName, bool OwnsSecret, List<(Guid Id, string Name)> Sharers);

    private static async Task<LinkEnd?> StageLinkEnd(CmmsDbContext db, Tenant t, CancellationToken ct)
    {
        var link = await db.LegacyLinks.AsNoTracking().FirstOrDefaultAsync(ct);
        if (link is null) return null;
        var owns = link.SharedFromTenantId is null;
        return new LinkEnd(link.Id, link.SecretName, owns, owns ? await LegacyLinkRemoval.SharersOfAsync(db, t.Id, ct) : new());
    }

    private static async Task FinishLinkEndAsync(IServiceProvider sp, ConsoleOperator me, Tenant t, LinkEnd? end, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            await using var db = ClientDb(sp, t.Id);
            await db.LegacyImportJobs.Where(j => j.Kind == LegacyJobKind.Sync && (j.Status == LegacyJobStatus.Queued || j.Status == LegacyJobStatus.Waiting))
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, LegacyJobStatus.Stopped).SetProperty(j => j.FinishedAt, now), ct);
            if (end is null) return;
            if (end.OwnsSecret) await LegacyLinkRemoval.DeleteSecretAndSharersAsync(db, sp.GetRequiredService<ILegacyLinkSecrets>(), t.Id, end.SecretName, ct);
            await db.LegacyLinks.Where(l => l.Id == end.LinkId).ExecuteDeleteAsync(ct);
            OperatorLog.Add(db, me.FullName, me.Id, "LegacyLinkRemoved", t.Id, t.Name,
                new { reason = "Go live", alsoRemovedFor = end.Sharers.Count == 0 ? null : end.Sharers.Select(x => x.Name).ToList() });
            foreach (var (sharerId, sharerName) in end.Sharers)
                OperatorLog.Add(db, me.FullName, me.Id, "LegacyLinkRemoved", sharerId, sharerName, new { because = "the link it used was removed (Go live)", ownerId = t.Id, ownerName = t.Name });
            await ConsoleClientEndpoints.SavedAsync(db, t.Id, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("GoLive")
                .LogError(ex, "Go live of {ClientId} is saved, but its link could not be removed; DELETE /link finishes it", t.Id);
            try
            {
                await using var db = ClientDb(sp, t.Id);
                OperatorLog.Add(db, me.FullName, me.Id, "LegacyLinkRemoveFailed", t.Id, t.Name, new { reason = "Go live", error = ex.GetType().Name });
                await ConsoleClientEndpoints.SavedAsync(db, t.Id, ct);
            }
            catch (Exception logEx) when (logEx is not OperationCanceledException)
            {
                sp.GetRequiredService<ILoggerFactory>().CreateLogger("GoLive").LogError(logEx, "The operator log line for the failed link removal of {ClientId} was not saved", t.Id);
            }
        }
    }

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
        t.ShadowSince = null; // 0.45.0: shadow sync ends with the setup stage
        AuditLog.Event(db, "Organization", id, "WentLive", new { setupSince = since, wentLiveAt = now });
        OperatorLog.Add(db, me.FullName, me.Id, "WentLive", id, t.Name, new { setupSince = since, wentLiveAt = now });
        var linkEnd = await StageLinkEnd(db, t, ct);
        // The schedules, the stage change and both log lines are saved together, once, under the client's row lock (a deletion that started
        // meanwhile stops all of it); the generator's own "today" (UTC), as for a resumed organization.
        var moved = await PmGenerator.LeaveOneDueAsync(db, DateOnly.FromDateTime(now.UtcDateTime), ct, save: false);
        if (!await ConsoleClientEndpoints.SavedAsync(db, id, ct)) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        SubscriptionGate.Invalidate(sp.GetRequiredService<IMemoryCache>(), id);
        await FinishLinkEndAsync(sp, me, t, linkEnd, now, ct); // only now, and it never throws: Go live is saved either way
        SubscriptionGate.Invalidate(sp.GetRequiredService<IMemoryCache>(), id);
        return Results.Ok(new { ok = true, wentLiveAt = now, schedulesMoved = moved.Count });
    }
}
