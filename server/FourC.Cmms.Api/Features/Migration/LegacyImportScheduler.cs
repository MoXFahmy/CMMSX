using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Imports;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Starts the 4CSQL checks and imports the console queues, one at a time across all clients, and watches them (0.29.7, spec 6.5). Each run, at
/// <c>now</c>:
/// <list type="number">
/// <item>a job still <c>Starting</c> after <see cref="StartLimit"/> has failed (<see cref="LegacyImportTexts.MachineNoStart"/>), and one
/// <c>Running</c> without a heartbeat for <see cref="SilenceLimit"/> too (<see cref="LegacyImportTexts.MachineSilent"/>); one running for
/// <c>Import:MaxRunHours</c> (8) is stopped, then failed (<see cref="LegacyImportTexts.TooLong"/>). A failed job's machine is told to stop
/// too, in case it still runs; whatever it saved stays.</item>
/// <item>a job being stopped (the console's Stop) has its machine stopped, then is <c>Stopped</c>. A machine that polls for its jobs has no task
/// to stop: it reads its job's row between batches and stops itself.</item>
/// <item>a large import (<c>Waiting</c>) starts only inside the night window (spec 6.5): one whose night passed while the queue was busy waits for the
/// next night (its <c>NotBefore</c> moves to the window's next opening) instead of starting in the day.</item>
/// <item>when no job is starting, running or stopping, the oldest queued one, or a waiting one whose night has come (<c>NotBefore</c>), becomes
/// <c>Starting</c> (a conditional update under an application lock, so of two app instances only one starts a machine), its machine is started
/// and its task kept, and the operator log gets <see cref="StartedAction"/>.</item>
/// <item>each job that has ended (done, failed or stopped) and not been announced gets the operator log line <see cref="EndedAction"/> and an
/// e-mail to the Owner who started it, once (<c>NotifiedAt</c>). A sync or a test of the link sends no e-mail of its own (D17): the second failed
/// sync in a row mails the operator who started shadow sync (<see cref="EmailTemplates.ShadowSyncFailing"/>), once for each streak.</item>
/// <item>(0.45.0) inside the night window, each client in shadow sync (not live, active, with a link) that has had no sync since the window opened
/// and has no open job gets a nightly sync (D16), queued before the next job is chosen; a busy client is tried again at the next pass of the same
/// window. After announcing, the ended syncs of a client beyond its newest 30 are deleted (D18).</item>
/// </list>
/// It runs every minute and at once when the console queues or stops a job on this server (<see cref="Wake"/>). Off when
/// <c>Import:SchedulerAutoRun</c> is false (tests run <see cref="RunOnceAsync"/> themselves). Its log lines carry job ids and states only.
/// </summary>
public sealed class LegacyImportScheduler(IServiceScopeFactory scopes, IImportMachine machine, IConfiguration config, ILogger<LegacyImportScheduler> log) : BackgroundService
{
    /// <summary>The operator log line written when a job's machine is started.</summary>
    public const string StartedAction = "LegacyJobStarted";
    /// <summary>The operator log line written when a job has ended (with its status).</summary>
    public const string EndedAction = "LegacyJobEnded";
    /// <summary>The e-mail's event (the outbox's column).</summary>
    public const string EmailEventKey = "operator.legacy-job";
    /// <summary>The shadow sync failure e-mail's event (D17).</summary>
    public const string ShadowEmailEventKey = "operator.shadow-sync";
    /// <summary>The name a nightly sync carries as its starter (D3).</summary>
    public const string NightlyStarter = "Nightly sync";
    /// <summary>How many ended syncs a client keeps (D18).</summary>
    public const int SyncsKept = 30;

    /// <summary>How long a machine may take to start before its job has failed.</summary>
    public static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(15);
    /// <summary>How long a running machine may go without a heartbeat (it beats every 30 s) before its job has failed.</summary>
    public static readonly TimeSpan SilenceLimit = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>A job was queued or stopped: the loop looks now instead of at its next minute.</summary>
    public void Wake()
    {
        try { if (_wake.CurrentCount == 0) _wake.Release(); }
        catch (SemaphoreFullException) { } // woken by another request a moment ago
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!config.GetValue("Import:SchedulerAutoRun", true)) return;
        while (!stop.IsCancellationRequested)
        {
            try { await RunOnceAsync(DateTimeOffset.UtcNow, stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            // The type and the stack trace only: a database failure's message can carry the server's address.
            catch (Exception ex) { log.LogError("4CSQL import scheduler run failed ({Error}) {StackTrace}", ex.GetType().Name, ex.StackTrace); }
            try { await _wake.WaitAsync(Every, stop); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>One pass, as of <paramref name="now"/>: watch, stop, postpone, start, announce (see the class).</summary>
    public async Task RunOnceAsync(DateTimeOffset now, CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var sp = scope.ServiceProvider;
            await using var db = PlatformDb(sp);
            await WatchAsync(db, now, ct);
            await StopStoppingAsync(db, now, ct);
            await PostponeMissedNightsAsync(db, now, ct);
            await QueueNightlySyncsAsync(db, now, ct);
            await StartNextAsync(db, now, ct);
            await AnnounceAsync(sp, db, now, ct);
            await PruneSyncsAsync(db, ct);
        }
        finally { _one.Release(); }
    }

    /// <summary>Every client's jobs: the console's root context (bound to no organization), whose queries name the organizations themselves.</summary>
    private static CmmsDbContext PlatformDb(IServiceProvider sp) =>
        new(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(null, source: "Console"));

    private static IQueryable<LegacyImportJob> Jobs(CmmsDbContext db) => db.LegacyImportJobs.IgnoreQueryFilters();

    /// <summary>Tells a machine to stop; a failure is logged by its type (the machine also stops itself when its job's row isn't running any more).</summary>
    private async Task TryStopAsync(Guid jobId, string taskArn, CancellationToken ct)
    {
        try { await machine.StopAsync(taskArn, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("4CSQL job {JobId}: its machine couldn't be stopped ({Error})", jobId, e.GetType().Name);
        }
    }

    /// <summary>Step 1: machines that didn't start, went silent or ran too long.</summary>
    private async Task WatchAsync(CmmsDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var maxRun = TimeSpan.FromHours(config.GetValue("Import:MaxRunHours", 8.0));
        var live = await Jobs(db).AsNoTracking().Where(j => j.Status == LegacyJobStatus.Starting || j.Status == LegacyJobStatus.Running)
            .Select(j => new { j.Id, j.Status, j.CreatedAt, j.StartedAt, j.HeartbeatAt, j.TaskArn }).ToListAsync(ct);
        foreach (var j in live)
        {
            var started = j.StartedAt ?? j.CreatedAt;
            if (j.Status == LegacyJobStatus.Running && now - started >= maxRun)
            {
                // Stopped first, so it stops writing before the next job may start.
                if (j.TaskArn is { } arn) await TryStopAsync(j.Id, arn, ct);
                if (await FailAsync(db, j.Id, j.Status, j.HeartbeatAt, LegacyImportTexts.TooLong, now, ct))
                    log.LogWarning("4CSQL job {JobId} ran for {Hours} hours and was stopped", j.Id, maxRun.TotalHours);
                continue;
            }
            var silentSince = j.Status == LegacyJobStatus.Starting ? started : j.HeartbeatAt ?? started;
            var limit = j.Status == LegacyJobStatus.Starting ? StartLimit : SilenceLimit;
            if (now - silentSince < limit) continue;
            // Only as it was read: a machine that beat, or finished, a moment ago keeps its own word.
            if (!await FailAsync(db, j.Id, j.Status, j.HeartbeatAt,
                    j.Status == LegacyJobStatus.Starting ? LegacyImportTexts.MachineNoStart : LegacyImportTexts.MachineSilent, now, ct)) continue;
            log.LogWarning("4CSQL job {JobId} failed: its machine {What}", j.Id, j.Status == LegacyJobStatus.Starting ? "didn't start" : "stopped answering");
            if (j.TaskArn is { } silent) await TryStopAsync(j.Id, silent, ct);
        }
    }

    /// <summary>
    /// Fails a job that still stands as it was read (in <paramref name="status"/>, with the same <paramref name="heartbeat"/>); true when it did. One
    /// that moved on meanwhile is looked at again at the next run.
    /// </summary>
    private static async Task<bool> FailAsync(CmmsDbContext db, Guid id, LegacyJobStatus status, DateTimeOffset? heartbeat, string error, DateTimeOffset now,
        CancellationToken ct) =>
        await Jobs(db).Where(j => j.Id == id && j.Status == status && j.HeartbeatAt == heartbeat)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, LegacyJobStatus.Failed).SetProperty(j => j.Error, error).SetProperty(j => j.FinishedAt, now), ct) == 1;

    /// <summary>The job's error when its machine didn't start: <see cref="LegacyImportTexts.MachineNoStart"/>, with the start's reason when it gave one (at most 1,000 characters).</summary>
    internal static string NoStartError(Exception e)
    {
        if (e is not ImportMachineStartException { Reason: { Length: > 0 } why }) return LegacyImportTexts.MachineNoStart;
        var text = $"{LegacyImportTexts.MachineNoStart} {string.Format(System.Globalization.CultureInfo.InvariantCulture, LegacyImportTexts.NoStartReason, why)}";
        return text.Length <= 1000 ? text : text[..999] + "…";
    }

    /// <summary>Step 2: jobs the console is stopping.</summary>
    private async Task StopStoppingAsync(CmmsDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var stopping = await Jobs(db).AsNoTracking().Where(j => j.Status == LegacyJobStatus.Stopping).Select(j => new { j.Id, j.TaskArn }).ToListAsync(ct);
        foreach (var j in stopping)
        {
            if (j.TaskArn is { } arn) await TryStopAsync(j.Id, arn, ct);
            if (await Jobs(db).Where(x => x.Id == j.Id && x.Status == LegacyJobStatus.Stopping)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, LegacyJobStatus.Stopped).SetProperty(x => x.FinishedAt, now), ct) == 1)
                log.LogInformation("4CSQL job {JobId} stopped", j.Id);
        }
    }

    /// <summary>Step 3: outside the night window, large imports whose night has passed wait for the next one (whether or not the queue is free now).</summary>
    private async Task PostponeMissedNightsAsync(CmmsDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var window = ImportWindow.From(config);
        if (LegacyImportRules.InWindow(now, window)) return;
        var next = LegacyImportRules.NextNight(now, window);
        var missed = await Jobs(db).AsNoTracking().Where(j => j.Status == LegacyJobStatus.Waiting && j.NotBefore <= now).Select(j => j.Id).ToListAsync(ct);
        foreach (var id in missed)
            if (await Jobs(db).Where(j => j.Id == id && j.Status == LegacyJobStatus.Waiting && j.NotBefore <= now)
                    .ExecuteUpdateAsync(s => s.SetProperty(j => j.NotBefore, next), ct) == 1)
                log.LogInformation("4CSQL job {JobId} missed the night window; it waits for the next one", id);
    }

    /// <summary>
    /// Step 3b (0.45.0, D16): inside the night window, a sync for each client in shadow sync that is active, not live and has a link, when no sync of
    /// it was created since the window opened and none of its jobs is open (the open one is waited for, and the client is looked at again at the next
    /// pass). A nightly sync starts as nobody (<see cref="NightlyStarter"/>, no operator) and never waits for the night: it is in it already.
    /// </summary>
    private async Task QueueNightlySyncsAsync(CmmsDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var window = ImportWindow.From(config);
        if (!LegacyImportRules.InWindow(now, window)) return;
        var clients = await ConsoleClientEndpoints.Clients(db).AsNoTracking().Where(t => t.ShadowSince != null && t.IsActive && t.WentLiveAt == null)
            .Join(db.LegacyLinks.IgnoreQueryFilters().AsNoTracking(), t => t.Id, l => l.TenantId, (t, l) => new { t.Id, LinkId = l.Id })
            .OrderBy(c => c.Id).ToListAsync(ct);
        foreach (var c in clients)
        {
            if (await Jobs(db).AnyAsync(j => j.TenantId == c.Id && LegacyImportRules.OpenStatuses.Contains(j.Status), ct)) continue;
            var last = await Jobs(db).Where(j => j.TenantId == c.Id && j.Kind == LegacyJobKind.Sync).MaxAsync(j => (DateTimeOffset?)j.CreatedAt, ct);
            if (!ShadowRules.NightlyDue(now, last, window)) continue;
            db.LegacyImportJobs.Add(new LegacyImportJob
            {
                TenantId = c.Id, LinkId = c.LinkId, Kind = LegacyJobKind.Sync, Status = LegacyJobStatus.Queued, StartedBy = NightlyStarter, OperatorId = null, CreatedAt = now,
            });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (Unique.Violated(e))
            {
                // A request queued a job for the client at this moment (the one-open-job index): its own turn comes first, ours at the next pass.
                db.ChangeTracker.Clear();
                continue;
            }
            log.LogInformation("4CSQL shadow client {ClientId}: nightly sync queued", c.Id);
        }
    }

    /// <summary>Step 4: the next job's turn, when no other is starting, running or stopping.</summary>
    private async Task StartNextAsync(CmmsDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        if (await Jobs(db).AnyAsync(j => j.Status == LegacyJobStatus.Starting || j.Status == LegacyJobStatus.Running || j.Status == LegacyJobStatus.Stopping, ct)) return;
        var next = await Jobs(db).AsNoTracking()
            .Where(j => j.Status == LegacyJobStatus.Queued || (j.Status == LegacyJobStatus.Waiting && j.NotBefore <= now))
            .OrderBy(j => j.CreatedAt).ThenBy(j => j.Id)
            .Select(j => new { j.Id, j.TenantId, j.Kind, j.StartedBy, j.OperatorId }).FirstOrDefaultAsync(ct);
        if (next is null) return;
        // Two app instances (a deploy) may get here at once: the lock lets one in at a time, and the update starts the job only if it is still
        // waiting and nothing else has started meanwhile.
        var won = await db.InTransactionAsync(async tk =>
        {
            var held = await db.Database.SqlQuery<int>(
                $"DECLARE @r int; EXEC @r = sp_getapplock @Resource = N'cmx-legacy-import-start', @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 15000; SELECT @r AS [Value]")
                .ToListAsync(tk);
            if (held is not [>= 0]) return false;
            return await Jobs(db).Where(j => j.Id == next.Id && (j.Status == LegacyJobStatus.Queued || j.Status == LegacyJobStatus.Waiting)
                    && !db.LegacyImportJobs.IgnoreQueryFilters().Any(o => o.Status == LegacyJobStatus.Starting || o.Status == LegacyJobStatus.Running || o.Status == LegacyJobStatus.Stopping))
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, LegacyJobStatus.Starting).SetProperty(j => j.StartedAt, now)
                    .SetProperty(j => j.HeartbeatAt, (DateTimeOffset?)null), tk) == 1;
        }, ct);
        if (!won) return;

        string? arn;
        try { arn = await machine.StartAsync(next.Id, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogError("4CSQL job {JobId}: the import machine didn't start ({Error})", next.Id, e.GetType().Name);
            // The start's own reason (ECS's words, or a missing setting; no client data) goes in the job's error, for the console; any other
            // failure's message could say anything, so only the usual words go there. The log keeps the type only.
            await FailAsync(db, next.Id, LegacyJobStatus.Starting, null, NoStartError(e), now, ct);
            return;
        }
        if (arn is not null) await Jobs(db).Where(j => j.Id == next.Id).ExecuteUpdateAsync(s => s.SetProperty(j => j.TaskArn, arn), ct);
        var client = await db.Tenants.AsNoTracking().Where(t => t.Id == next.TenantId).Select(t => t.Name).FirstOrDefaultAsync(ct);
        OperatorLog.Add(db, next.StartedBy, next.OperatorId, StartedAction, next.TenantId, client, new { jobId = next.Id, kind = next.Kind.ToString() });
        await db.SaveChangesAsync(ct);
        log.LogInformation("4CSQL job {JobId} ({Kind}) started", next.Id, next.Kind);
    }

    /// <summary>
    /// Step 6 (0.45.0, D18): the ended syncs of a client beyond its newest <see cref="SyncsKept"/> are deleted for good, announced ones only. Jobs of
    /// any other kind are never deleted.
    /// </summary>
    private async Task PruneSyncsAsync(CmmsDbContext db, CancellationToken ct)
    {
        IQueryable<LegacyImportJob> Ended() => Jobs(db).Where(j => j.Kind == LegacyJobKind.Sync && j.NotifiedAt != null
            && (j.Status == LegacyJobStatus.Done || j.Status == LegacyJobStatus.Failed || j.Status == LegacyJobStatus.Stopped));
        var heavy = await Ended().GroupBy(j => j.TenantId).Where(g => g.Count() > SyncsKept).Select(g => g.Key).ToListAsync(ct);
        foreach (var tenantId in heavy)
        {
            var old = await Ended().Where(j => j.TenantId == tenantId).OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id)
                .Skip(SyncsKept).Select(j => j.Id).ToListAsync(ct);
            var deleted = await Jobs(db).Where(j => old.Contains(j.Id)).ExecuteDeleteAsync(ct);
            log.LogInformation("4CSQL shadow client {ClientId}: {Count} old syncs deleted", tenantId, deleted);
        }
    }

    /// <summary>Step 5: the ended jobs nobody has been told about.</summary>
    private Task AnnounceAsync(IServiceProvider sp, CmmsDbContext db, DateTimeOffset now, CancellationToken ct) =>
        AnnounceEndedAsync(sp, db, config, log, now, tenantId: null, clientName: null, ct);

    /// <summary>
    /// Whether the sync that ended <c>Failed</c> at <paramref name="endedAt"/> makes a failing streak worth an e-mail now (D17,
    /// <see cref="ShadowRules.ShouldMailFailure"/>): judged by the client's last three ended syncs as of that sync, newest first, so a run that
    /// announces several at once mails for the one that made the second failure, not for each.
    /// </summary>
    private static async Task<bool> FailingStreakAsync(CmmsDbContext db, Guid tenantId, DateTimeOffset endedAt, CancellationToken ct) =>
        ShadowRules.ShouldMailFailure(await Jobs(db).AsNoTracking()
            .Where(j => j.TenantId == tenantId && j.Kind == LegacyJobKind.Sync && j.FinishedAt <= endedAt
                && (j.Status == LegacyJobStatus.Done || j.Status == LegacyJobStatus.Failed || j.Status == LegacyJobStatus.Stopped))
            .OrderByDescending(j => j.FinishedAt).ThenByDescending(j => j.Id).Select(j => j.Status).Take(3).ToListAsync(ct));

    /// <summary>
    /// Announces the checks and imports that have ended (done, failed or stopped) and not been announced: every client's, or only
    /// <paramref name="tenantId"/>'s. Each gets the operator log line <see cref="EndedAction"/> and an e-mail to the Owner who started it, together
    /// and once (<c>NotifiedAt</c>, set conditionally, so two callers announcing the same job add nothing). The scheduler does it at each pass;
    /// <see cref="ClientDeletionWorker"/> does it for the client it is deleting before the client's rows go, so a job that ended less than a pass
    /// before the delete is still announced. The client is named by its row (still there until its deletion ends), else its deletion record, else
    /// <paramref name="clientName"/>; for a client being deleted the e-mail links to the Deletions list (its page is gone). How many this call announced.
    /// </summary>
    public static async Task<int> AnnounceEndedAsync(IServiceProvider sp, CmmsDbContext db, IConfiguration settings, ILogger logger, DateTimeOffset now,
        Guid? tenantId, string? clientName, CancellationToken ct)
    {
        var ended = await Jobs(db).AsNoTracking()
            .Where(j => (j.Status == LegacyJobStatus.Done || j.Status == LegacyJobStatus.Failed || j.Status == LegacyJobStatus.Stopped) && j.NotifiedAt == null)
            .Where(j => tenantId == null || j.TenantId == tenantId)
            .OrderBy(j => j.FinishedAt).ThenBy(j => j.Id)
            .Select(j => new { j.Id, j.TenantId, j.Kind, j.Status, j.Error, j.StartedBy, j.OperatorId, j.FinishedAt }).ToListAsync(ct);
        if (ended.Count == 0) return 0;
        var outbox = sp.GetRequiredService<EmailOutbox>();
        var site = settings["App:PublicUrl"] is { Length: > 0 } url ? url.TrimEnd('/') : "";
        var announcedCount = 0;
        foreach (var j in ended)
        {
            var deletion = await db.ClientDeletions.AsNoTracking().Where(d => d.ClientId == j.TenantId).Select(d => d.ClientName).FirstOrDefaultAsync(ct);
            var client = await db.Tenants.AsNoTracking().Where(t => t.Id == j.TenantId).Select(t => t.Name).FirstOrDefaultAsync(ct)
                ?? deletion ?? (j.TenantId == tenantId ? clientName : null) ?? "";
            var link = deletion is not null ? $"{site}/operator/deletions" : $"{site}/operator/clients/{j.TenantId}";
            // D17: a sync or a test of the link sends no e-mail of its own. A sync that ends Failed as the second in a row mails the operator who
            // started shadow sync instead (once for each streak), when the client still has its link and its page.
            var own = j.Kind is not (LegacyJobKind.Sync or LegacyJobKind.TestLink);
            var whom = own ? j.OperatorId : j.Kind == LegacyJobKind.Sync && j.Status == LegacyJobStatus.Failed && await FailingStreakAsync(db, j.TenantId, j.FinishedAt ?? now, ct)
                ? await db.LegacyLinks.IgnoreQueryFilters().AsNoTracking().Where(l => l.TenantId == j.TenantId).Select(l => l.ShadowStartedById).FirstOrDefaultAsync(ct)
                : null;
            var to = whom is { } operatorId
                ? await db.Operators.AsNoTracking().Where(o => o.Id == operatorId && o.IsActive).Select(o => new { o.Email, o.FullName }).FirstOrDefaultAsync(ct)
                : null;
            EmailContent? mail = null;
            if (to is not null)
            {
                using (Translator.Use(Languages.English)) // the console is English only
                    mail = own ? EmailTemplates.LegacyJobEnded(client, j.Kind, j.Status, link, clientDeleted: deletion is not null)
                        : EmailTemplates.ShadowSyncFailing(client, j.Error, link);
            }
            // The line and the e-mail together, once: a second server (or the deletion worker) announcing the same job adds nothing.
            var announced = await db.InTransactionAsync(async tk =>
            {
                db.ChangeTracker.Clear();
                if (await Jobs(db).Where(x => x.Id == j.Id && x.NotifiedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.NotifiedAt, now), tk) == 0) return false;
                OperatorLog.Add(db, j.StartedBy, j.OperatorId, EndedAction, j.TenantId, client,
                    new { jobId = j.Id, kind = j.Kind.ToString(), status = j.Status.ToString(), error = j.Error });
                if (to is not null && mail is not null) await outbox.QueuePlatformAsync(db, own ? EmailEventKey : ShadowEmailEventKey, to.Email, to.FullName, mail, tk);
                await db.SaveChangesAsync(tk);
                return true;
            }, ct);
            if (!announced) continue;
            announcedCount++;
            logger.LogInformation("4CSQL job {JobId} ({Kind}) ended: {Status}", j.Id, j.Kind, j.Status);
        }
        return announcedCount;
    }
}
