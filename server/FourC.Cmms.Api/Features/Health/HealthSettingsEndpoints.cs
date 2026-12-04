using System.Text.Json;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>Settings › Asset health (0.37.0): contributor weights, the criticality matrix and the replace-or-repair threshold.</summary>
public static class HealthSettingsEndpoints
{
    internal const string NoWeight = "Give at least one contributor a weight.";
    internal const string WeightRange = "Weights run from 0 to 10.";
    internal const string MatrixShape = "The matrix needs 25 cells, each a level.";
    internal const string MrrRange = "Enter between 1 and 500 per cent.";
    private const int Batch = 500;

    public sealed record HealthSettingsInput(int[]? Weights, List<Criticality>? Matrix, int? MrrFlagPercent);

    public static void MapHealthSettingsEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/settings/health").WithTags("Settings");

        g.MapGet("/", async (CmmsDbContext db, CancellationToken ct) =>
        {
            var h = (await db.Tenants.AsNoTracking().Where(t => t.Id == db.CurrentTenantId).Select(t => t.Settings).FirstAsync(ct)).Health ?? new();
            return Results.Ok(new { h.Weights, h.Matrix, h.MrrFlagPercent });
        }).RequirePermission(Permissions.SettingsManage);

        // Saves, then re-levels the assessed assets and recalculates the whole organization in the same request. When another recalculation holds the
        // lock, or the recalculation fails, the save still stands and `recalculated` is null (Recalculate now, or the next daily run, catches up).
        g.MapPut("/", async (HealthSettingsInput input, CmmsDbContext db, ITenantContext ctx, IServiceProvider sp, CancellationToken ct) =>
        {
            var v = new Validator()
                .When(input.Weights is not { Length: 8 } || input.Weights.Any(w => w is < 0 or > 10), "weights", WeightRange)
                .When(input.Weights is { Length: 8 } w0 && w0.All(w => w is >= 0 and <= 10) && w0.All(w => w == 0), "weights", NoWeight)
                .When(!CriticalityMatrix.IsValid(input.Matrix), "matrix", MatrixShape)
                .When(input.MrrFlagPercent is null or < 1 or > 500, "mrrFlagPercent", MrrRange);
            if (!v.IsValid) return v.Problem();

            var t = await db.Tenants.FirstAsync(x => x.Id == db.CurrentTenantId, ct);
            var copy = JsonSerializer.Deserialize<TenantSettings>(JsonSerializer.Serialize(t.Settings))!;
            copy.Health = new HealthSettings { Weights = [.. input.Weights!], Matrix = [.. input.Matrix!], MrrFlagPercent = input.MrrFlagPercent!.Value };
            if (SettingsDiff.Changes(t.Settings, copy, keep: "health") is { Count: > 0 } changed)
                AuditLog.Event(db, "Tenant", t.Id, "SettingsChanged", changed);
            t.Settings = copy;
            await db.SaveChangesAsync(ct);

            var tenantId = t.Id;
            // The save has committed: the work after it is not tied to the request, so a proxy that gives up waiting never leaves levels half
            // re-levelled. Every save re-levels (only assets whose level differs are written), so one stopped half way by a crash is finished by the next.
            var after = CancellationToken.None;
            var relevelled = await RelevelAsync(sp, tenantId, ctx.UserId, ctx.UserName, copy.Health.Matrix, after);
            var recalculated = await AssetHealthService.TryRecalculateOrgAsync(sp, tenantId, ctx.UserId, ctx.UserName, after);
            return Results.Ok(new { relevelled, recalculated });
        }).RequirePermission(Permissions.SettingsManage);
    }

    /// <summary>
    /// Re-derives the level of every assessed asset from <paramref name="matrix"/> through tracked updates (so the history log shows each change and
    /// who made it), in batches of 500. Runs for the whole organization, whatever sites the person can see. Returns how many levels changed.
    /// </summary>
    internal static async Task<int> RelevelAsync(IServiceProvider sp, Guid tenantId, Guid? userId, string? userName, IReadOnlyList<Criticality> matrix, CancellationToken ct)
    {
        await using var db = new CmmsDbContext(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenantId, userId, userName, source: "Settings"));
        var changed = 0;
        var last = Guid.Empty;
        while (true)
        {
            var batch = await db.Assets
                .Where(a => a.Id.CompareTo(last) > 0 && a.FailureLikelihood != null
                    && (a.SafetyConsequence != null || a.ProductionConsequence != null || a.CostConsequence != null || a.EnvironmentConsequence != null))
                .OrderBy(a => a.Id).Take(Batch).ToListAsync(ct);
            if (batch.Count == 0) return changed;
            foreach (var a in batch)
            {
                var level = CriticalityMatrix.LevelOf(matrix, Consequence.Of(a), a.FailureLikelihood!.Value);
                if (a.Criticality == level) continue;
                a.Criticality = level;
                changed++;
            }
            await db.SaveChangesAsync(ct);
            last = batch[^1].Id;
            db.ChangeTracker.Clear();
        }
    }
}
