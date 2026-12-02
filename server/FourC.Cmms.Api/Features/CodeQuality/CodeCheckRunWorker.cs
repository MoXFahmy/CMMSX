using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.CodeQuality;

/// <summary>
/// Does queued past check runs (0.31.0) through <see cref="PastCodeCheck.RunAsync"/>: one at a time on this server, and one per organization
/// at a time. Every <c>CodeCheck:PollMilliseconds</c> (5 seconds by default) it fails runs left <c>Running</c> for <see cref="Stale"/> by a
/// server that stopped, then claims and does the queued ones, oldest first. Off when <c>CodeCheck:AutoRun</c> is false. A singleton, like the
/// export worker, so tests can run it.
/// </summary>
public sealed class CodeCheckRunWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<CodeCheckRunWorker> log) : BackgroundService
{
    /// <summary>A run still running after this long was left by a server that stopped (ruling R5); a single server never takes this long.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromHours(2);

    /// <summary>The error of a run its server left behind, or stopped while shutting down.</summary>
    public const string Stopped = "Stopped";

    private readonly SemaphoreSlim _one = new(1, 1);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!config.GetValue("CodeCheck:AutoRun", true)) return;
        var poll = TimeSpan.FromMilliseconds(Math.Max(50, config.GetValue("CodeCheck:PollMilliseconds", 5000)));
        while (!stop.IsCancellationRequested)
        {
            try { while (await RunNextAsync(stop)) { } }
            // The type only: a database failure's message can carry the server's address.
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError("Code check worker pass failed ({Error})", ex.GetType().Name);
            }
            try { await Task.Delay(poll, stop); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Fails stale runs, then claims the oldest queued run and does it; false when there was none to claim.</summary>
    public async Task<bool> RunNextAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
            CodeCheckRun? run;
            await using (var root = new CmmsDbContext(options, new FixedTenantContext(null)))
            {
                var stopped = await FailStaleAsync(root, DateTimeOffset.UtcNow, ct);
                if (stopped > 0) log.LogWarning("Code check worker failed {Count} run(s) left running", stopped);
                run = await ClaimNextAsync(root, DateTimeOffset.UtcNow, ct);
            }
            if (run is null) return false;
            await DoAsync(options, run, ct);
            return true;
        }
        finally { _one.Release(); }
    }

    /// <summary>Runs still <c>Running</c> that started more than <see cref="Stale"/> ago: their server stopped, so they failed (and another can start).</summary>
    private static Task<int> FailStaleAsync(CmmsDbContext root, DateTimeOffset now, CancellationToken ct)
    {
        var before = now - Stale;
        return root.CodeCheckRuns.IgnoreQueryFilters()
            .Where(r => !r.IsDeleted && r.Status == CodeCheckRunStatus.Running && (r.StartedAt == null || r.StartedAt < before))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, CodeCheckRunStatus.Failed).SetProperty(r => r.Error, Stopped).SetProperty(r => r.FinishedAt, now), ct);
    }

    /// <summary>
    /// Takes the oldest queued run of an organization with no run going. The update is conditional (still queued, and still no other run of the
    /// organization running), so of two servers only one gets a run, and an organization never has two running.
    /// </summary>
    private static async Task<CodeCheckRun?> ClaimNextAsync(CmmsDbContext root, DateTimeOffset now, CancellationToken ct)
    {
        var runs = root.CodeCheckRuns.IgnoreQueryFilters().Where(r => !r.IsDeleted);
        var busy = runs.Where(r => r.Status == CodeCheckRunStatus.Running).Select(r => r.TenantId);
        var queued = await runs.Where(r => r.Status == CodeCheckRunStatus.Queued && !busy.Contains(r.TenantId))
            .OrderBy(r => r.RequestedAt).ThenBy(r => r.Id).Select(r => r.Id).Take(20).ToListAsync(ct);
        foreach (var id in queued)
        {
            var claimed = await runs.Where(r => r.Id == id && r.Status == CodeCheckRunStatus.Queued && !busy.Contains(r.TenantId))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, CodeCheckRunStatus.Running).SetProperty(r => r.StartedAt, now), ct);
            if (claimed == 1) return await runs.AsNoTracking().SingleAsync(r => r.Id == id, ct);
        }
        return null;
    }

    /// <summary>
    /// Does a claimed run in its organization's context (as the person who asked, source "CodeCheck"), then records Done with the totals, or
    /// Failed with the exception's type name. The ending is saved like any change, so the activity log shows it.
    /// </summary>
    private async Task DoAsync(DbContextOptions<CmmsDbContext> options, CodeCheckRun run, CancellationToken ct)
    {
        CmmsDbContext Context() => new(options, new FixedTenantContext(run.TenantId, run.RequestedById, run.RequestedByName, "CodeCheck"));
        try
        {
            (int Total, Dictionary<CodeCheckReason, int> Counts) result;
            await using (var db = Context())
                result = await PastCodeCheck.RunAsync(db, run.Mode, run.StartedAt ?? DateTimeOffset.UtcNow, ct);
            await EndAsync(Context, run.Id, r => (r.Status, r.Total, r.Counts) = (CodeCheckRunStatus.Done, result.Total, result.Counts));
        }
        catch (Exception e)
        {
            var stopping = e is OperationCanceledException && ct.IsCancellationRequested;
            if (stopping) log.LogWarning("Code check run {RunId} stopped with the server", run.Id);
            else log.LogError("Code check run {RunId} of organization {TenantId} failed ({Error})", run.Id, run.TenantId, e.GetType().Name);
            var error = stopping ? Stopped : e.GetType().Name;
            await EndAsync(Context, run.Id, r => (r.Status, r.Error) = (CodeCheckRunStatus.Failed, error.Length > 200 ? error[..200] : error));
            if (stopping) throw;
        }
    }

    /// <summary>Ends a run that is still running (one failed as stale meanwhile stays failed). Never throws: a failure to record is logged.</summary>
    private async Task EndAsync(Func<CmmsDbContext> context, Guid runId, Action<CodeCheckRun> end)
    {
        try
        {
            await using var db = context();
            var run = await db.CodeCheckRuns.FirstOrDefaultAsync(r => r.Id == runId && r.Status == CodeCheckRunStatus.Running, CancellationToken.None);
            if (run is null)
            {
                log.LogWarning("Code check run {RunId} was no longer running when it ended", runId);
                return;
            }
            end(run);
            run.FinishedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception e)
        {
            log.LogError("Code check run {RunId} could not be ended ({Error})", runId, e.GetType().Name);
        }
    }
}
