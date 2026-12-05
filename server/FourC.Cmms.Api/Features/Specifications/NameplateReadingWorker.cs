using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FourC.Cmms.Api.Features.Specifications;

/// <summary>
/// Reads queued nameplate readings with Claude (0.32.0, spec section 4 "Reading in the background"): one at a time on this server, and on
/// every server at once without two taking the same reading. Every <c>Nameplate:PollMilliseconds</c> (2 seconds by default) it frees readings
/// left in Reading for <see cref="Stuck"/> by a server that stopped, then claims the oldest due one and reads it as the organization and
/// person who pressed (source "Nameplate", their site limits). Off when <c>Nameplate:AutoRun</c> is false. A singleton, like the code check
/// worker, so tests can run it. Logs carry the reading's id and exception type names only: never photos, plate text or proposals.
/// </summary>
public sealed class NameplateReadingWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<NameplateReadingWorker> log) : BackgroundService
{
    /// <summary>A reading left in Reading this long was left by a server that stopped; it goes back to Queued (not counted as a try).</summary>
    public static readonly TimeSpan Stuck = TimeSpan.FromMinutes(10);

    /// <summary>How long a reading waits after its first, second and third "no answer" (ruling R14); a fourth fails it.</summary>
    public static readonly TimeSpan[] Waits = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(8)];

    private static readonly string[] PhotoTypes = ["image/jpeg", "image/png", "image/webp"];

    private readonly SemaphoreSlim _one = new(1, 1);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!config.GetValue("Nameplate:AutoRun", true)) return;
        var poll = TimeSpan.FromMilliseconds(Math.Max(50, config.GetValue("Nameplate:PollMilliseconds", 2000)));
        while (!stop.IsCancellationRequested)
        {
            try { while (await RunNextAsync(stop)) { } }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError("Nameplate worker pass failed ({Error})", ex.GetType().Name);
            }
            try { await Task.Delay(poll, stop); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Frees stuck readings, then claims the oldest due queued reading and reads it; false when there was none to claim.</summary>
    public async Task<bool> RunNextAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var services = scope.ServiceProvider;
            var options = services.GetRequiredService<DbContextOptions<CmmsDbContext>>();
            NameplateReading? reading;
            await using (var root = new CmmsDbContext(options, new FixedTenantContext(null)))
            {
                var freed = await FreeStuckAsync(root, DateTimeOffset.UtcNow, ct);
                if (freed > 0) log.LogWarning("Nameplate worker put {Count} stuck reading(s) back in the queue", freed);
                reading = await ClaimNextAsync(root, DateTimeOffset.UtcNow, ct);
            }
            if (reading is null) return false;
            await ReadAsync(services, options, reading, ct);
            return true;
        }
        finally { _one.Release(); }
    }

    /// <summary>Readings in Reading since before <see cref="Stuck"/> ago: their server stopped, so they go back to Queued, due now.</summary>
    private static Task<int> FreeStuckAsync(CmmsDbContext root, DateTimeOffset now, CancellationToken ct)
    {
        var before = now - Stuck;
        return root.NameplateReadings.IgnoreQueryFilters()
            .Where(r => !r.IsDeleted && r.Status == NameplateStatus.Reading && (r.StartedAt == null || r.StartedAt < before))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, NameplateStatus.Queued).SetProperty(r => r.NextTryAt, (DateTimeOffset?)null), ct);
    }

    /// <summary>
    /// Takes the oldest due Queued reading of any organization (drafts, finished and waiting readings are never taken): the one that has waited
    /// longest since it was queued or last tried. The update is conditional (still Queued and due), so of two servers only one gets it. It is
    /// saved as Reading before Claude is asked; a loser moves on to the next. (The same pattern as <c>CodeCheckRunWorker</c>; an atomic update
    /// on the status does what comparing the row version would, and also fails when the reading was discarded meanwhile.)
    /// </summary>
    private static async Task<NameplateReading?> ClaimNextAsync(CmmsDbContext root, DateTimeOffset now, CancellationToken ct)
    {
        var due = root.NameplateReadings.IgnoreQueryFilters().Where(r => !r.IsDeleted && r.Status == NameplateStatus.Queued && (r.NextTryAt == null || r.NextTryAt <= now));
        var ids = await due.OrderBy(r => r.NextTryAt ?? r.CreatedAt).ThenBy(r => r.CreatedAt).ThenBy(r => r.Id).Select(r => r.Id).Take(20).ToListAsync(ct);
        foreach (var id in ids)
        {
            var claimed = await due.Where(r => r.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, NameplateStatus.Reading).SetProperty(r => r.StartedAt, now), ct);
            if (claimed == 1) return await root.NameplateReadings.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == id, ct);
        }
        return null;
    }

    /// <summary>
    /// Reads a claimed reading in its organization's context as the person who pressed, then records the result. A reading discarded (or cleaned
    /// up) meanwhile keeps its state: the result is dropped. Never throws except when the server is stopping, which puts the reading back in the queue.
    /// </summary>
    private async Task ReadAsync(IServiceProvider services, DbContextOptions<CmmsDbContext> options, NameplateReading reading, CancellationToken ct)
    {
        // The person's own site limits apply to what the reading looks at; saving the result is not limited by them.
        var open = new FixedTenantContext(reading.TenantId, reading.RequestedById, reading.RequestedByName, "Nameplate");
        try
        {
            var limits = reading.RequestedById is { } userId ? await services.GetRequiredService<AccessService>().GetAsync(userId, ct) : UserAccess.Everything;
            var ctx = new FixedTenantContext(reading.TenantId, reading.RequestedById, reading.RequestedByName, "Nameplate", limits.SiteIds, limits.Branches?.Select(b => b.Path).ToList());
            var apply = await DoAsync(services, options, ctx, reading, ct);
            await FinishAsync(options, open, reading.Id, apply);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            log.LogWarning("Nameplate reading {ReadingId} stopped with the server", reading.Id);
            await FinishAsync(options, open, reading.Id, r => (r.Status, r.StartedAt) = (NameplateStatus.Queued, null));
            throw;
        }
        catch (Exception e)
        {
            // Nothing above should throw; if something does, the reading must not stay Reading until the sweep: it is tried again like "no answer".
            log.LogError("Nameplate reading {ReadingId} failed ({Error})", reading.Id, e.GetType().Name);
            await FinishAsync(options, open, reading.Id, NoAnswer(null));
        }
    }

    /// <summary>The photos and the category's fields, then Claude; returns what to write on the reading (its Ready proposal, a clean failure, or a retry).</summary>
    private async Task<Action<NameplateReading>> DoAsync(IServiceProvider services, DbContextOptions<CmmsDbContext> options, FixedTenantContext ctx, NameplateReading reading,
        CancellationToken ct)
    {
        await using var db = new CmmsDbContext(options, ctx);
        var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == reading.AssetId, ct);
        if (asset is null) return Fail(NameplateFailures.Unreadable, null);

        var fields = (await db.CustomFields.AsNoTracking().Where(c => c.EntityType == "Asset" && c.IsSpecification).ToListAsync(ct))
            .Where(c => c.CategoryIds.Count == 0 || (asset.CategoryId is { } category && c.CategoryIds.Contains(category)))
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Label, StringComparer.Ordinal).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();

        var photos = await LoadPhotosAsync(db, services.GetRequiredService<IFileStorage>(), reading.Id, ct);
        if (photos is null) return Fail(NameplateFailures.Unreadable, null); // no photo, or a file gone: if it was discarded, the result is dropped anyway

        AiRun run;
        try
        {
            var ai = new AiService(db, ctx, services.GetRequiredService<IAiClient>(), services.GetRequiredService<IOptions<AiOptions>>(), services.GetRequiredService<ILogger<AiService>>());
            run = await ai.RunAsync(AiFeature.Nameplate, null, null, partId: null, NameplateReader.BuildAsk(fields, photos), ct);
        }
        catch (AiProblem p) when (p.Status is StatusCodes.Status409Conflict) { return Fail(NameplateFailures.Off, p.CallId); }
        catch (AiProblem p) when (p.Status is StatusCodes.Status429TooManyRequests) { return Fail(NameplateFailures.UsedUp, p.CallId); }
        // Claude's API refused the request itself (a photo over its size limit, say): the same photos would be refused again, so no retries.
        catch (AiProblem p) when (p.RequestRefused) { return Fail(NameplateFailures.Refused, p.CallId); }
        // 0.39.0: the answer stopped at the token limit. The same photos and limit would be cut off again, so no retries: it fails as unreadable,
        // as a truncated answer did before (the call is on record as Failed with its billed tokens, not counted against the allowance).
        catch (AiProblem p) when (p.CutOff) { return Fail(NameplateFailures.Unreadable, p.CallId); }
        catch (AiProblem p) { return NoAnswer(p.CallId); }
        catch (AiUnavailableException) { return NoAnswer(null); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("Nameplate reading {ReadingId} could not be asked ({Error})", reading.Id, e.GetType().Name);
            return NoAnswer(null);
        }

        var transcript = run.Reply.Refused ? null : NameplateReader.Parse(run.Reply.Json, fields.Select(f => f.Key).ToList());
        if (transcript is null) return Fail(NameplateFailures.Unreadable, run.CallId);
        if (!transcript.PlateFound) return Fail(NameplateFailures.NoPlate, run.CallId);

        string json;
        try
        {
            var mains = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == reading.TenantId, ct)).Settings.MainsFrequency;
            var proposal = NameplateProposal.Build(transcript, Snapshot(asset), fields, await CatalogAsync(db, ct), mains);
            json = NameplateProposalJson.Serialize(proposal);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError("Nameplate reading {ReadingId} could not be turned into a proposal ({Error})", reading.Id, e.GetType().Name);
            return Fail(NameplateFailures.Unreadable, run.CallId);
        }
        return r =>
        {
            r.Status = NameplateStatus.Ready;
            r.ProposalJson = json;
            r.Failure = null;
            r.AiCallId = run.CallId;
            r.ReadAt = DateTimeOffset.UtcNow;
            r.NextTryAt = null;
        };
    }

    /// <summary>The reading's photos in the order they were sent, or null when there is none or a file is missing or isn't a type Claude takes.</summary>
    private static async Task<List<AiImage>?> LoadPhotosAsync(CmmsDbContext db, IFileStorage storage, Guid readingId, CancellationToken ct)
    {
        var rows = await db.Attachments.AsNoTracking().Where(a => a.NameplateReadingId == readingId).OrderBy(a => a.CreatedAt).ThenBy(a => a.Id)
            .Select(a => new { a.StorageKey, a.ContentType }).ToListAsync(ct);
        if (rows.Count == 0) return null;
        var photos = new List<AiImage>(rows.Count);
        foreach (var row in rows)
        {
            if (!PhotoTypes.Contains(row.ContentType, StringComparer.OrdinalIgnoreCase)) return null;
            await using var stream = await storage.OpenReadAsync(row.StorageKey, ct);
            if (stream is null) return null;
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes, ct);
            photos.Add(new AiImage(bytes.ToArray(), row.ContentType.ToLowerInvariant()));
        }
        return photos;
    }

    private static AssetSnapshot Snapshot(Asset a) => new(a.BrandId, a.ModelId, a.Manufacturer, a.Model, a.SerialNumber, a.CustomFields, a.NameplateText);

    /// <summary>The organization's active brands, and each one's active models.</summary>
    private static async Task<BrandCatalog> CatalogAsync(CmmsDbContext db, CancellationToken ct)
    {
        var brands = await db.Brands.AsNoTracking().Where(b => b.IsActive).Select(b => new { b.Id, b.Name }).ToListAsync(ct);
        var models = await db.BrandModels.AsNoTracking().Where(m => m.IsActive).Select(m => new { m.BrandId, m.Id, m.Name }).ToListAsync(ct);
        return new BrandCatalog(brands.Select(b => (b.Id, b.Name)).ToList(),
            models.GroupBy(m => m.BrandId).ToDictionary(g => g.Key, g => (IReadOnlyList<(Guid Id, string Name)>)g.Select(m => (m.Id, m.Name)).ToList()));
    }

    private static Action<NameplateReading> Fail(string reason, Guid? callId) => r =>
    {
        r.Status = NameplateStatus.Failed;
        r.Failure = reason;
        r.ProposalJson = null;
        r.NextTryAt = null;
        if (callId is not null) r.AiCallId = callId;
    };

    /// <summary>"No answer" (ruling R14): the first three go back to the queue (tries 1, 2, 3; waits 30 seconds, 2 and 8 minutes); the next one fails.</summary>
    private static Action<NameplateReading> NoAnswer(Guid? callId) => r =>
    {
        if (callId is not null) r.AiCallId = callId;
        if (r.Tries >= Waits.Length)
        {
            r.Status = NameplateStatus.Failed;
            r.Failure = NameplateFailures.NoAnswer;
            r.NextTryAt = null;
            return;
        }
        r.Tries++;
        r.Status = NameplateStatus.Queued;
        r.NextTryAt = DateTimeOffset.UtcNow + Waits[r.Tries - 1];
    };

    /// <summary>
    /// Writes the result on the reading if it is still Reading and unchanged since it was read (a reading discarded or cleaned up meanwhile
    /// stays so). Saved like any change, as the person who pressed, so the activity log shows it. Never throws: a failure to record is logged,
    /// and the reading is freed by the sweep after 10 minutes.
    /// </summary>
    private async Task FinishAsync(DbContextOptions<CmmsDbContext> options, ITenantContext ctx, Guid id, Action<NameplateReading> apply)
    {
        try
        {
            await using var db = new CmmsDbContext(options, ctx);
            var reading = await db.NameplateReadings.FirstOrDefaultAsync(r => r.Id == id, CancellationToken.None);
            if (reading is null || reading.Status != NameplateStatus.Reading)
            {
                log.LogInformation("Nameplate reading {ReadingId} was no longer being read; its result was dropped", id);
                return;
            }
            apply(reading);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateConcurrencyException)
        {
            log.LogInformation("Nameplate reading {ReadingId} changed while it was being read; its result was dropped", id);
        }
        catch (Exception e)
        {
            log.LogError("Nameplate reading {ReadingId} could not be recorded ({Error})", id, e.GetType().Name);
        }
    }
}
