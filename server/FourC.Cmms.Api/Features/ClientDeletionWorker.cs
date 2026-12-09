using FourC.Cmms.Api.Infrastructure;
using System.Diagnostics;
using System.Text.Json;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Finishes client deletions in the background (0.29.7). The console's Delete saves a <see cref="ClientDeletion"/> without <c>CompletedAt</c>
/// and answers at once; for each such record, oldest first and one at a time on this server, this worker:
/// <list type="number">
/// <item>announces any 4CSQL check or import of the client that has ended and not been announced yet (<see cref="LegacyImportScheduler.AnnounceEndedAsync"/>),
/// before its row goes with the rest;</item>
/// <item>removes the organization's rows in batches of <see cref="BatchSize"/>, then its row (<see cref="OrganizationEraser.EraseInBatchesAsync"/>),
/// adding each batch to the record's <c>RowsDeleted</c>;</item>
/// <item>removes its files, from the list taken when the deletion started (a file the storage refuses is counted, never an error), then its
/// 4CSQL backups the same way, through <see cref="IBackupStore"/> (unfinished uploads ended first);</item>
/// <item>completes the record (the date; the days its copies are gone by, counted from that date; the files not deleted; the file list
/// cleared) together with the operator log line <c>ClientDeleted</c>, once whatever happens.</item>
/// </list>
/// Every step can run again, so a deletion a restart interrupted is finished by the next run, from where it stopped. It runs when the server
/// starts, every <c>Deletion:PollMilliseconds</c> (a minute by default) and at once when a deletion starts on this server (<see cref="Wake"/>).
/// Off when <c>Deletion:AutoRun</c> is false (tests run <see cref="RunOnceAsync"/> themselves). A singleton, like the export worker.
/// </summary>
public sealed class ClientDeletionWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<ClientDeletionWorker> log) : BackgroundService
{
    /// <summary>Rows per statement: well under SQL Server's lock escalation (about 5,000 locks), like the 4CSQL importer's saves.</summary>
    public const int BatchSize = 2000;

    /// <summary>The operator log line written when a deletion starts (by the console).</summary>
    public const string StartedAction = "ClientDeletionStarted";
    /// <summary>The operator log line written when a deletion completes (here).</summary>
    public const string DeletedAction = "ClientDeleted";

    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>A deletion has just started: the loop looks now instead of at its next poll.</summary>
    public void Wake()
    {
        try { if (_wake.CurrentCount == 0) _wake.Release(); }
        catch (SemaphoreFullException) { } // woken by another request a moment ago
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!config.GetValue("Deletion:AutoRun", true)) return;
        var poll = TimeSpan.FromMilliseconds(Math.Max(50, config.GetValue("Deletion:PollMilliseconds", 60_000)));
        while (!stop.IsCancellationRequested)
        {
            try { await RunOnceAsync(stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (AggregateException) { } // each deletion that failed was logged with its id, and is tried again at the next run
            // The type and the stack trace only: a database failure's message can carry the server's address.
            catch (Exception ex) { log.LogError("Client deletion worker run failed ({Error}) {StackTrace}", ex.GetType().Name, ex.StackTrace); }
            try { await _wake.WaitAsync(poll, stop); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    /// Finishes every deletion still under way, oldest first; how many this run completed. One that fails is logged by its id (with the
    /// exception's type, never its message) and the rest carry on; then the failures are thrown together.
    /// </summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var sp = scope.ServiceProvider;
            List<Guid> ids;
            await using (var db = PlatformDb(sp))
                ids = await db.ClientDeletions.AsNoTracking().Where(d => d.CompletedAt == null).OrderBy(d => d.DeletedAt).Select(d => d.Id).ToListAsync(ct);
            var completed = 0;
            List<Exception>? failures = null;
            foreach (var id in ids)
            {
                try { if (await FinishAsync(sp, id, ct)) completed++; }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    log.LogError("Client deletion {DeletionId} failed and is tried again at the next run ({Error}) {StackTrace}", id, e.GetType().Name, e.StackTrace);
                    (failures ??= []).Add(e);
                }
            }
            if (failures is not null) throw new AggregateException(failures);
            return completed;
        }
        finally { _one.Release(); }
    }

    /// <summary>One deletion, from wherever it stands; true when this run completed it (false: completed elsewhere meanwhile).</summary>
    private async Task<bool> FinishAsync(IServiceProvider sp, Guid id, CancellationToken ct)
    {
        await using var db = PlatformDb(sp);
        var d = await db.ClientDeletions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.CompletedAt == null, ct);
        if (d is null) return false;
        var started = Stopwatch.GetTimestamp();

        // 0. A 4CSQL check or import of the client that ended moments before the delete, and that the import scheduler (once a minute) hasn't
        // announced yet, is announced now, while its row is still there: its operator log line and its Owner's e-mail. The delete is refused
        // while one is waiting or running, so none ends after this. Once only, with the scheduler too (NotifiedAt).
        await using (var announcing = PlatformDb(sp))
            await LegacyImportScheduler.AnnounceEndedAsync(sp, announcing, config, log, DateTimeOffset.UtcNow, d.ClientId, d.ClientName, ct);

        // 0b. The client's live 4CSQL link (0.45.0): its own secret is deleted, with the rows of the practice copies that shared it, before the rows
        // go (a copy's row would otherwise outlive the secret it names). A client that only shares leaves the owner's secret alone. A secret that
        // is already gone is no error, so a run that stopped after this step can run again.
        await LegacyLinkRemoval.OfDeletedClientAsync(db, sp.GetRequiredService<ILegacyLinkSecrets>(), d.ClientId, ct);

        // 1. The rows, a batch at a time, then the organization's row; the record counts them as they go (for the Deletions list).
        await OrganizationEraser.EraseInBatchesAsync(db, d.ClientId, BatchSize,
            n => db.ClientDeletions.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.RowsDeleted, x => x.RowsDeleted + n), ct), ct);
        SubscriptionGate.Invalidate(sp.GetRequiredService<IMemoryCache>(), d.ClientId);

        // 2. The files, from the list taken when the deletion started: the rows that named them are gone.
        var keys = d.FileKeys is null ? [] : JsonSerializer.Deserialize<List<string>>(d.FileKeys) ?? [];
        var failed = await OrganizationEraser.DeleteFilesAsync(sp.GetRequiredService<IFileStorage>(), d.ClientId, keys, log);

        // The client's 4CSQL backups, from the list taken when the deletion started: unfinished uploads are ended and the objects deleted,
        // through the backup store (the imports bucket, or the disk). One the store refuses is counted with the files.
        failed += await ClientBackups.RemoveAsync(sp.GetRequiredService<IBackupStore>(), d.ClientId, d.BackupKeys, log, ct);

        // 3. The record and the operator log line, together and once: a second server finishing the same deletion completes nothing.
        var opened = await db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == d.ClientId && e.Action == StartedAction)
            .OrderByDescending(e => e.At).Select(e => new { e.OperatorId, e.Reason }).FirstOrDefaultAsync(ct);
        var now = DateTimeOffset.UtcNow;
        // The copies age out counting from the day the data actually went, not the day the deletion was asked for: both dates move on by the
        // whole days between the two, in the organization's own time zone (as the console counted them at the start).
        var zone = d.TimeZone ?? "UTC";
        var later = Math.Max(0, SubscriptionRules.Today(zone, now).DayNumber - SubscriptionRules.Today(zone, d.DeletedAt).DayNumber);
        var certificateCode = VerificationCodes.New();
        var done = await db.InTransactionAsync(async tk =>
        {
            db.ChangeTracker.Clear(); // a retry starts from nothing: the log line isn't added twice
            if (await db.ClientDeletions.Where(x => x.Id == id && x.CompletedAt == null).ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.CompletedAt, now)
                    .SetProperty(x => x.CertificateCode, x => x.CertificateCode ?? certificateCode) // 0.30.0: the certificate's verification code
                    .SetProperty(x => x.DatabaseCopiesGoneBy, d.DatabaseCopiesGoneBy.AddDays(later))
                    .SetProperty(x => x.LondonFileVersionsGoneBy, d.LondonFileVersionsGoneBy.AddDays(later))
                    .SetProperty(x => x.FilesNotDeleted, failed)
                    .SetProperty(x => x.FileKeys, (string?)null)
                    .SetProperty(x => x.BackupKeys, (string?)null)
                    // Every counted row is gone, including a batch a restart cut off between its save and its count.
                    .SetProperty(x => x.RowsDeleted, x => x.RowsTotal), tk) == 0)
                return false;
            OperatorLog.Add(db, d.DeletedBy, opened?.OperatorId, DeletedAction, d.ClientId, d.ClientName, new { deletionId = id, exportId = d.ExportId },
                opened?.Reason ?? d.SkippedExportReason);
            await db.SaveChangesAsync(tk);
            return true;
        }, ct);
        if (done)
            log.LogInformation("Client deletion {DeletionId} completed: {Rows} rows, {Files} files ({FilesNotDeleted} not deleted), {Seconds:0.0} s",
                id, d.RowsTotal, keys.Count, failed, Stopwatch.GetElapsedTime(started).TotalSeconds);
        return done;
    }

    /// <summary>A context over every organization (the eraser places rows by TenantId itself, past the filters).</summary>
    private static CmmsDbContext PlatformDb(IServiceProvider sp) =>
        new(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(null));
}
