using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FourC.Cmms.Api.Features.Fmea;

/// <summary>
/// Makes the AI's FMEA proposals in the background (0.39.0, spec "Worker"): two lanes, drafts and manual readings, each its own loop taking one
/// proposal at a time on this server, so a draft never waits behind a long manual; on every server at once without two taking the same proposal.
/// Every <c>Fmea:PollMilliseconds</c> (2 seconds by default) a lane frees its proposals left in Reading for <see cref="Stuck"/> by a server that
/// stopped, then claims its oldest due one and reads it as the organization and person who pressed (source "Fmea", their site limits), so the AI
/// call names them on the usage page. Off when <c>Fmea:AutoRun</c> is false. A singleton, like the nameplate worker, so tests can run it. Logs carry
/// the proposal's id and exception type names only: never a manual's bytes, a prompt or an answer.
/// </summary>
public sealed class FmeaProposalWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<FmeaProposalWorker> log) : BackgroundService
{
    /// <summary>A proposal in Reading this long was left by a server that stopped (above the manual's 600-second whole-call cap); it goes back to the queue.</summary>
    public static readonly TimeSpan Stuck = TimeSpan.FromMinutes(15);

    /// <summary>How long a proposal waits after its first, second and third "no answer"; a fourth fails it.</summary>
    public static readonly TimeSpan[] Waits = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(8)];

    private static readonly FmeaProposalKind[] Lanes = [FmeaProposalKind.Draft, FmeaProposalKind.Manual];

    private readonly Dictionary<FmeaProposalKind, SemaphoreSlim> _one = Lanes.ToDictionary(lane => lane, _ => new SemaphoreSlim(1, 1));

    protected override Task ExecuteAsync(CancellationToken stop)
    {
        if (!config.GetValue("Fmea:AutoRun", true)) return Task.CompletedTask;
        var poll = TimeSpan.FromMilliseconds(Math.Max(50, config.GetValue("Fmea:PollMilliseconds", 2000)));
        return Task.WhenAll(Lanes.Select(lane => LaneAsync(lane, poll, stop)));
    }

    /// <summary>One lane's loop: reads while there are due proposals, then waits a poll.</summary>
    private async Task LaneAsync(FmeaProposalKind lane, TimeSpan poll, CancellationToken stop)
    {
        await Task.Yield();
        while (!stop.IsCancellationRequested)
        {
            try { while (await RunNextAsync(lane, stop)) { } }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                log.LogError("FMEA proposal worker pass failed ({Lane}, {Error})", lane, ex.GetType().Name);
            }
            try { await Task.Delay(poll, stop); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Frees the lane's stuck proposals, then claims its oldest due queued proposal and reads it; false when there was none to claim.</summary>
    public async Task<bool> RunNextAsync(FmeaProposalKind lane, CancellationToken ct)
    {
        var one = _one[lane];
        await one.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var services = scope.ServiceProvider;
            var options = services.GetRequiredService<DbContextOptions<CmmsDbContext>>();
            FmeaProposal? proposal;
            await using (var root = new CmmsDbContext(options, new FixedTenantContext(null)))
            {
                await FreeStuckAsync(root, lane, DateTimeOffset.UtcNow, ct);
                proposal = await ClaimNextAsync(root, lane, DateTimeOffset.UtcNow, ct);
            }
            if (proposal is null) return false;
            await ReadAsync(services, options, proposal, ct);
            return true;
        }
        finally { one.Release(); }
    }

    /// <summary>Frees the stuck proposals of both lanes (each lane also frees its own before it claims).</summary>
    public async Task FreeStuckAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        await using var root = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(null));
        foreach (var lane in Lanes) await FreeStuckAsync(root, lane, DateTimeOffset.UtcNow, ct);
    }

    /// <summary>
    /// Proposals in Reading since before <see cref="Stuck"/> ago: their server stopped. The stopped try counts (the claim counted it, and the API billed
    /// it), so one on its last try fails as "no answer" (it can be tried again by hand) and the others go back to the queue, due now.
    /// </summary>
    private async Task FreeStuckAsync(CmmsDbContext root, FmeaProposalKind lane, DateTimeOffset now, CancellationToken ct)
    {
        var before = now - Stuck;
        var tries = Waits.Length;
        var stuck = root.FmeaProposals.IgnoreQueryFilters()
            .Where(p => !p.IsDeleted && p.Kind == lane && p.Status == FmeaProposalStatus.Reading && (p.StartedAt == null || p.StartedAt < before));
        var failed = await stuck.Where(p => p.Attempts > tries).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.Status, FmeaProposalStatus.Failed).SetProperty(p => p.Error, FmeaFailures.NoAnswer)
            .SetProperty(p => p.NextTryAt, (DateTimeOffset?)null).SetProperty(p => p.StartedAt, (DateTimeOffset?)null), ct);
        var freed = await stuck.Where(p => p.Attempts <= tries).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.Status, FmeaProposalStatus.Queued)
            .SetProperty(p => p.NextTryAt, (DateTimeOffset?)null).SetProperty(p => p.StartedAt, (DateTimeOffset?)null), ct);
        if (freed + failed > 0) log.LogWarning("FMEA proposal worker freed {Freed} and failed {Failed} stuck proposal(s) ({Lane})", freed, failed, lane);
    }

    /// <summary>
    /// Takes the lane's oldest due Queued proposal of any organization: the one that has waited longest since it was queued or last tried. One
    /// conditional update (still Queued and due) moves it to Reading, stamps <c>StartedAt</c> and counts the try, so of two servers only one gets it;
    /// a loser moves on to the next. (The nameplate worker's pattern.)
    /// </summary>
    private static async Task<FmeaProposal?> ClaimNextAsync(CmmsDbContext root, FmeaProposalKind lane, DateTimeOffset now, CancellationToken ct)
    {
        var due = root.FmeaProposals.IgnoreQueryFilters()
            .Where(p => !p.IsDeleted && p.Kind == lane && p.Status == FmeaProposalStatus.Queued && (p.NextTryAt == null || p.NextTryAt <= now));
        var ids = await due.OrderBy(p => p.NextTryAt ?? p.CreatedAt).ThenBy(p => p.CreatedAt).ThenBy(p => p.Id).Select(p => p.Id).Take(20).ToListAsync(ct);
        foreach (var id in ids)
        {
            var claimed = await due.Where(p => p.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.Status, FmeaProposalStatus.Reading).SetProperty(p => p.StartedAt, now).SetProperty(p => p.Attempts, p => p.Attempts + 1), ct);
            if (claimed == 1) return await root.FmeaProposals.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == id, ct);
        }
        return null;
    }

    /// <summary>
    /// Reads a claimed proposal in its organization's context as the person who pressed, then records the result. Never throws except when the server is
    /// stopping, which puts the proposal back in the queue with the stopped try uncounted.
    /// </summary>
    private async Task ReadAsync(IServiceProvider services, DbContextOptions<CmmsDbContext> options, FmeaProposal proposal, CancellationToken ct)
    {
        // The person's own site limits apply to what the reader looks at; saving the result is not limited by them.
        var open = new FixedTenantContext(proposal.TenantId, proposal.RequestedById, proposal.RequestedByName, "Fmea");
        try
        {
            var limits = proposal.RequestedById is { } userId ? await services.GetRequiredService<AccessService>().GetAsync(userId, ct) : UserAccess.Everything;
            var ctx = new FixedTenantContext(proposal.TenantId, proposal.RequestedById, proposal.RequestedByName, "Fmea", limits.SiteIds,
                limits.Branches?.Select(b => b.Path).ToList());
            var apply = await DoAsync(services, options, ctx, proposal, ct);
            await FinishAsync(options, open, proposal, apply);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            log.LogWarning("FMEA proposal {ProposalId} stopped with the server", proposal.Id);
            await FinishAsync(options, open, proposal, (_, p) =>
            {
                p.Status = FmeaProposalStatus.Queued;
                p.StartedAt = null;
                p.Attempts = Math.Max(0, p.Attempts - 1);
            });
            throw;
        }
        catch (Exception e)
        {
            // Nothing above should throw; if something does, the proposal must not stay Reading until the sweep: it is tried again like "no answer".
            log.LogError("FMEA proposal {ProposalId} failed ({Error})", proposal.Id, e.GetType().Name);
            await FinishAsync(options, open, proposal, Failure(new FmeaFailure(FmeaFailures.NoAnswer, true), null));
        }
    }

    /// <summary>Runs the proposal's reader; returns what to write on it (Ready with its items, Closed when there are none, a failure or a retry).</summary>
    private async Task<Action<CmmsDbContext, FmeaProposal>> DoAsync(IServiceProvider services, DbContextOptions<CmmsDbContext> options, FixedTenantContext ctx,
        FmeaProposal proposal, CancellationToken ct)
    {
        await using var db = new CmmsDbContext(options, ctx);
        FmeaReadResult result;
        try
        {
            var ai = new AiService(db, ctx, services.GetRequiredService<IAiClient>(), services.GetRequiredService<IOptions<AiOptions>>(), services.GetRequiredService<ILogger<AiService>>());
            var read = new FmeaReadContext(db, ai, services.GetRequiredService<IFileStorage>());
            result = proposal.Kind == FmeaProposalKind.Manual ? await ManualReading.ReadAsync(proposal, read, ct) : await FmeaDraft.ReadAsync(proposal, read, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            if (e is not FmeaFailedException and not AiProblem) log.LogWarning("FMEA proposal {ProposalId} could not be read ({Error})", proposal.Id, e.GetType().Name);
            return Failure(ManualReading.Classify(e, proposal.Kind), (e as AiProblem)?.CallId);
        }
        return (db2, p) =>
        {
            // Added through the set: an item with its id already set, found only through the navigation, would be taken for a stored row.
            db2.FmeaProposalItems.AddRange(result.Items);
            p.Status = result.Items.Count == 0 ? FmeaProposalStatus.Closed : FmeaProposalStatus.Ready;
            p.AiCallId = result.AiCallId;
            p.PageCount = result.PageCount;
            p.AnswerJson = result.AnswerJson;
            p.Error = null;
            p.NextTryAt = null;
        };
    }

    /// <summary>
    /// A failure: one that may pass (no answer) goes back to the queue while <c>Attempts</c> ≤ <see cref="Waits"/>' length, due after
    /// <c>Waits[Attempts − 1]</c>; any other, or a fourth "no answer", fails the proposal with its key.
    /// </summary>
    private static Action<CmmsDbContext, FmeaProposal> Failure(FmeaFailure failure, Guid? callId) => (_, p) =>
    {
        if (callId is not null) p.AiCallId = callId;
        if (failure.Retry && p.Attempts <= Waits.Length)
        {
            p.Status = FmeaProposalStatus.Queued;
            p.Error = null;
            p.NextTryAt = DateTimeOffset.UtcNow + Waits[Math.Clamp(p.Attempts - 1, 0, Waits.Length - 1)];
            return;
        }
        p.Status = FmeaProposalStatus.Failed;
        p.Error = failure.Key;
        p.NextTryAt = null;
    };

    /// <summary>
    /// Writes the result on the proposal if it is still in the claim this run made: Reading, with the <c>StartedAt</c> and <c>Attempts</c> the claim
    /// stamped (one deleted meanwhile stays so). A proposal the sweep freed and another server claimed again has a new <c>StartedAt</c>, so this run's
    /// result is dropped and the other server's stands. Saved like any change, as the person who pressed, so the activity log shows it. Never throws: a
    /// failure to record is logged, and the sweep frees the proposal after 15 minutes.
    /// </summary>
    private async Task FinishAsync(DbContextOptions<CmmsDbContext> options, ITenantContext ctx, FmeaProposal claimed, Action<CmmsDbContext, FmeaProposal> apply)
    {
        var id = claimed.Id;
        try
        {
            await using var db = new CmmsDbContext(options, ctx);
            var proposal = await db.FmeaProposals.FirstOrDefaultAsync(p => p.Id == id, CancellationToken.None);
            if (proposal is null || proposal.Status != FmeaProposalStatus.Reading || proposal.StartedAt != claimed.StartedAt || proposal.Attempts != claimed.Attempts)
            {
                log.LogInformation("FMEA proposal {ProposalId} was no longer being read; its result was dropped", id);
                return;
            }
            apply(db, proposal);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateConcurrencyException)
        {
            log.LogInformation("FMEA proposal {ProposalId} changed while it was being read; its result was dropped", id);
        }
        catch (Exception e)
        {
            log.LogError("FMEA proposal {ProposalId} could not be recorded ({Error})", id, e.GetType().Name);
        }
    }
}
