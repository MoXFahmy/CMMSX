using System.Diagnostics;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FourC.Cmms.Api.Features.Ai;

/// <summary>This month's allowance as a page shows it: <c>renewsOn</c> is the organization's local date the next month starts.</summary>
public sealed record AiStatus(bool Configured, bool Enabled, int Ceiling, int Limit, int Used, DateOnly RenewsOn, AiReadingsStatus Readings);

/// <summary>Which allowance a feature counts against (0.32.0): the shared monthly one, or the nameplate readings' own.</summary>
public enum AiPool { Shared, Nameplate }

/// <summary>
/// The nameplate readings' allowance (0.32.0). <c>Available</c> = the server has a key, AI is on, the limit isn't 0 and this month's
/// readings aren't used up; the Read nameplate button shows only then.
/// </summary>
public sealed record AiReadingsStatus(bool Available, int Ceiling, int Limit, int Used, DateOnly RenewsOn);

/// <summary>An AI press that can't go ahead or didn't work; the endpoint answers with the status and the (translated) message.</summary>
public sealed class AiProblem(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
    /// <summary>The call-log row this refusal or failure was written to (0.32.0), when there is one; none when nothing was logged (AI off, not set up).</summary>
    public Guid? CallId { get; init; }
    /// <summary>Claude's API refused the request itself (0.32.0, <see cref="AiRequestRefusedException"/>): the same request would be refused again.</summary>
    public bool RequestRefused { get; init; }
}

/// <summary>Claude's answer to one press, and the call-log row it was written to.</summary>
public sealed record AiRun(AiReply Reply, Guid CallId);

/// <summary>The AI assistant's switch, allowance and call log (0.15.0).</summary>
public sealed class AiService(CmmsDbContext db, ITenantContext ctx, IAiClient client, IOptions<AiOptions> options, ILogger<AiService> log)
{
    public const string NotSetUp = "AI isn't set up on this server.";
    public const string SwitchedOff = "The AI assistant is off for this organization.";
    public const string UsedUp = "This month's AI allowance ({0}) is used up. It renews on {1}.";
    public const string ReadingsOff = "Nameplate readings are off for this organization.";
    public const string ReadingsUsedUp = "This month's nameplate readings ({0}) are used up. They renew on {1}.";
    public const string NoAnswer = "The AI assistant didn't answer. Try again in a moment.";

    /// <summary>A place held for a call longer than this is treated as abandoned and stops counting.</summary>
    public static readonly TimeSpan PendingCounts = TimeSpan.FromMinutes(5);

    public AiOptions Options => options.Value;

    /// <summary>The organization's limit under the server's ceiling (an empty limit is the ceiling).</summary>
    public static int EffectiveLimit(int? limit, int ceiling) => Math.Max(0, Math.Min(limit ?? ceiling, ceiling));

    /// <summary>The organization's month around <paramref name="now"/>: start and end as instants, and the local date it renews.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End, DateOnly RenewsOn) Month(TimeZoneInfo tz, DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(now, tz);
        var first = new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var next = first.AddMonths(1);
        return (new DateTimeOffset(first, tz.GetUtcOffset(first)), new DateTimeOffset(next, tz.GetUtcOffset(next)), DateOnly.FromDateTime(next));
    }

    public static TimeZoneInfo Zone(string? id) => TimeZoneInfo.TryFindSystemTimeZoneById(id ?? "UTC", out var tz) ? tz : TimeZoneInfo.Utc;

    /// <summary>The pool a feature counts against: nameplate readings have their own, everything else shares one (0.32.0).</summary>
    public static AiPool PoolOf(AiFeature f) => f == AiFeature.Nameplate ? AiPool.Nameplate : AiPool.Shared;

    /// <summary>The pool's server ceiling and this organization's limit under it (an empty limit is the ceiling).</summary>
    private (int Ceiling, int Limit) LimitOf(AiPool pool, TenantSettings s)
    {
        var o = options.Value;
        var ceiling = Math.Max(0, pool == AiPool.Nameplate ? o.NameplateCeiling : o.MonthlyCeiling);
        return (ceiling, EffectiveLimit(pool == AiPool.Nameplate ? s.AiNameplateLimit : s.AiMonthlyLimit, ceiling));
    }

    /// <summary>Calls of one pool counted this month: answered and refused, plus places held for calls still waiting on Claude.</summary>
    public async Task<int> UsedAsync(AiPool pool, DateTimeOffset start, DateTimeOffset end, DateTimeOffset now, CancellationToken ct)
    {
        var stale = now - PendingCounts;
        var readings = pool == AiPool.Nameplate;
        return await db.AiCalls.CountAsync(c => c.CreatedAt >= start && c.CreatedAt < end && (c.Feature == AiFeature.Nameplate) == readings
            && (c.Result == AiResult.Answered || c.Result == AiResult.Refused || (c.Result == AiResult.Pending && c.CreatedAt > stale)), ct);
    }

    public async Task<AiStatus> StatusAsync(CancellationToken ct)
    {
        var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
        var now = DateTimeOffset.UtcNow;
        var month = Month(Zone(settings.TimeZone), now);
        var (ceiling, limit) = LimitOf(AiPool.Shared, settings);
        return new AiStatus(client.Configured, settings.AiEnabled, ceiling, limit,
            await UsedAsync(AiPool.Shared, month.Start, month.End, now, ct), month.RenewsOn, await ReadingsAsync(settings, month, now, ct));
    }

    /// <summary>The nameplate readings' allowance this month (0.32.0).</summary>
    public async Task<AiReadingsStatus> ReadingsStatusAsync(CancellationToken ct)
    {
        var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
        var now = DateTimeOffset.UtcNow;
        return await ReadingsAsync(settings, Month(Zone(settings.TimeZone), now), now, ct);
    }

    private async Task<AiReadingsStatus> ReadingsAsync(TenantSettings settings, (DateTimeOffset Start, DateTimeOffset End, DateOnly RenewsOn) month, DateTimeOffset now, CancellationToken ct)
    {
        var (ceiling, limit) = LimitOf(AiPool.Nameplate, settings);
        var used = await UsedAsync(AiPool.Nameplate, month.Start, month.End, now, ct);
        return new AiReadingsStatus(client.Configured && settings.AiEnabled && limit > 0 && used < limit, ceiling, limit, used, month.RenewsOn);
    }

    /// <summary>
    /// Refuses with the switched-off answer when the organization's AI switch is off, as <see cref="RunAsync"/> does; for an answer saved
    /// earlier, which is not served once the switch is off either (0.38.0).
    /// </summary>
    public async Task EnsureSwitchedOnAsync(CancellationToken ct)
    {
        var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
        if (!settings.AiEnabled) throw new AiProblem(StatusCodes.Status409Conflict, SwitchedOff);
    }

    /// <summary>US dollars for a reply's tokens at the server's prices.</summary>
    public static decimal Cost(AiReply r, AiOptions o) => Math.Round(
        (r.InputTokens * o.InputPrice + r.OutputTokens * o.OutputPrice + r.CacheReadTokens * o.CacheReadPrice + r.CacheWriteTokens * o.CacheWritePrice) / 1_000_000m, 6);

    /// <summary>
    /// Asks Claude once, if the switch is on, the server has a key and the month's allowance isn't used up. The check and a place in
    /// the call log are taken under a lock per organization (so two presses at once can't pass the limit); Claude is called outside
    /// it, and the row is finished with the answer, the tokens and the cost. A call that fails before an answer doesn't count.
    /// </summary>
    public async Task<AiRun> RunAsync(AiFeature feature, Guid? workOrderId, Guid? workRequestId, Guid? partId, AiAsk ask, CancellationToken ct)
    {
        if (!client.Configured) throw new AiProblem(StatusCodes.Status409Conflict, NotSetUp);
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct);
        var settings = tenant.Settings;
        if (!settings.AiEnabled) throw new AiProblem(StatusCodes.Status409Conflict, SwitchedOff);
        var o = options.Value;
        var pool = PoolOf(feature);
        var (_, limit) = LimitOf(pool, settings);
        if (pool == AiPool.Nameplate && limit == 0) throw new AiProblem(StatusCodes.Status409Conflict, ReadingsOff);
        var call = new AiCall
        {
            TenantId = tenant.Id, UserId = ctx.UserId, UserName = (ctx.UserName ?? "").Length > 200 ? ctx.UserName![..200] : ctx.UserName ?? "",
            Feature = feature, WorkOrderId = workOrderId, WorkRequestId = workRequestId, PartId = partId, Model = o.Model, Result = AiResult.Pending,
        };
        var renews = await db.InTransactionAsync(async token =>
        {
            // One lock per pool, so a busy readings queue never holds up the shared allowance's check.
            var resource = pool == AiPool.Nameplate ? $"ai-nameplate:{tenant.Id}" : $"ai:{tenant.Id}";
            await db.Database.ExecuteSqlAsync($"DECLARE @r int; EXEC @r = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000; IF @r < 0 THROW 51000, 'The AI allowance lock timed out.', 1;", token);
            var now = DateTimeOffset.UtcNow;
            var month = Month(Zone(settings.TimeZone), now);
            call.CreatedAt = now;
            if (await UsedAsync(pool, month.Start, month.End, now, token) >= limit) call.Result = AiResult.OverLimit;
            db.AiCalls.Add(call);
            await db.SaveChangesAsync(token);
            return month.RenewsOn;
        }, ct);
        if (call.Result == AiResult.OverLimit)
            throw new AiProblem(StatusCodes.Status429TooManyRequests, string.Format(pool == AiPool.Nameplate ? ReadingsUsedUp : UsedUp, limit, Translator.Date(renews))) { CallId = call.Id };

        var watch = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, o.TimeoutSeconds)));
        try
        {
            var reply = await client.AskAsync(ask, timeout.Token);
            call.Result = reply.Refused ? AiResult.Refused : AiResult.Answered;
            call.Model = Clip(reply.Model, 100) is { Length: > 0 } m ? m : o.Model;
            (call.InputTokens, call.OutputTokens, call.CacheReadTokens, call.CacheWriteTokens) = (reply.InputTokens, reply.OutputTokens, reply.CacheReadTokens, reply.CacheWriteTokens);
            call.EstimatedCost = Cost(reply, o);
            return new AiRun(reply, call.Id);
        }
        catch (Exception e) when (e is AiUnavailableException or OperationCanceledException or TimeoutException)
        {
            call.Result = AiResult.Failed;
            log.LogWarning(e, "AI call failed ({Feature})", feature);
            if (ct.IsCancellationRequested) throw;
            throw new AiProblem(StatusCodes.Status502BadGateway, NoAnswer) { CallId = call.Id, RequestRefused = e is AiRequestRefusedException };
        }
        finally
        {
            call.DurationMs = (int)Math.Min(int.MaxValue, watch.ElapsedMilliseconds);
            await db.SaveChangesAsync(CancellationToken.None); // the row is finished even when the person has gone
        }
    }

    private static string Clip(string? s, int max) => s is null ? "" : s.Length > max ? s[..max] : s;
}
