using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Locations;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Rating an asset (0.37.0): consequence on four axes and the likelihood of failure give its level from the organization's matrix; replacement cost and
/// age adjustment feed its health. These saves take no row version (last write wins) and go through tracked saves, so the history log records them.
/// </summary>
public static class CriticalityEndpoints
{
    internal const string RatingMessage = "Choose a rating from 1 to 5.";
    internal const string AssetCountMessage = "Choose between 1 and 500 assets.";
    internal const string CostMessage = "Enter a cost of 0 or more.";
    internal const string AgeAdjustMessage = "Enter between −50 and 50 years.";
    private const decimal MaxCost = 999_999_999_999_999m; // what decimal(18,2) holds

    public sealed record AssessInput(int? Safety, int? Production, int? Cost, int? Environment, int? Likelihood);
    public sealed record BulkAssessInput(Guid[]? Ids, int? Safety, int? Production, int? Cost, int? Environment, int? Likelihood);
    public sealed record HealthInputsInput(decimal? ReplacementCost, decimal? AgeAdjustYears);

    public static void MapCriticalityEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/assets").WithTags("Asset health");

        g.MapPut("/{id:guid}/criticality", async (Guid id, AssessInput input, CmmsDbContext db, IServiceProvider sp, CancellationToken ct) =>
        {
            var v = CheckRatings(new Validator(), input.Safety, input.Production, input.Cost, input.Environment, input.Likelihood);
            if (!v.IsValid) return v.Problem();
            var asset = await db.Assets.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (asset is null) return Results.NotFound();
            Rate(asset, input.Safety, input.Production, input.Cost, input.Environment, input.Likelihood, await MatrixAsync(db, ct));
            await db.SaveChangesAsync(ct);
            await TryRefreshAsync(sp, db, [id], ct);
            return Results.Ok(new { Criticality = asset.Criticality, Assessed = Consequence.IsAssessed(asset), Consequence = Consequence.Of(asset) });
        }).RequirePermission(Permissions.AssetsEdit);

        // The same ratings for many assets: only those the person can see are changed (the others are left out silently and not counted).
        g.MapPost("/criticality/bulk", async (BulkAssessInput input, CmmsDbContext db, IServiceProvider sp, CancellationToken ct) =>
        {
            var ids = (input.Ids ?? []).Distinct().ToList();
            var v = new Validator().When(ids.Count is 0 or > Bulk.MaxRows, "ids", AssetCountMessage);
            CheckRatings(v, input.Safety, input.Production, input.Cost, input.Environment, input.Likelihood);
            if (!v.IsValid) return v.Problem();
            var assets = await db.Assets.Where(a => ids.Contains(a.Id)).ToListAsync(ct);
            var matrix = await MatrixAsync(db, ct);
            foreach (var a in assets) Rate(a, input.Safety, input.Production, input.Cost, input.Environment, input.Likelihood, matrix);
            await db.SaveChangesAsync(ct);
            await TryRefreshAsync(sp, db, assets.Select(a => a.Id).ToList(), ct);
            return Results.Ok(new { updated = assets.Count });
        }).RequirePermission(Permissions.AssetsEdit);

        g.MapPut("/{id:guid}/health-inputs", async (Guid id, HealthInputsInput input, CmmsDbContext db, IServiceProvider sp, CancellationToken ct) =>
        {
            var v = new Validator()
                .When(input.ReplacementCost is < 0 or > MaxCost, "replacementCost", CostMessage)
                .When(input.AgeAdjustYears is < -50 or > 50, "ageAdjustYears", AgeAdjustMessage);
            if (!v.IsValid) return v.Problem();
            var asset = await db.Assets.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (asset is null) return Results.NotFound();
            asset.ReplacementCost = input.ReplacementCost is { } cost ? Math.Round(cost, 2, MidpointRounding.AwayFromZero) : null;
            asset.AgeAdjustYears = input.AgeAdjustYears is { } years ? Math.Round(years, 2, MidpointRounding.AwayFromZero) : null;
            await db.SaveChangesAsync(ct);
            await TryRefreshAsync(sp, db, [id], ct);
            return Results.Ok(new { asset.ReplacementCost, asset.AgeAdjustYears });
        }).RequirePermission(Permissions.AssetsEdit);

        // "Calculate now" for one asset (for example one added since the last run). Unlike a save, this call is the work itself: when a run holds
        // the lock past its 30 s wait it says so.
        g.MapPost("/{id:guid}/health/refresh", async (Guid id, CmmsDbContext db, IServiceProvider sp, CancellationToken ct) =>
        {
            if (!await db.Assets.AnyAsync(a => a.Id == id, ct)) return Results.NotFound();
            var result = await AssetHealthService.RefreshAsync(sp, db.CurrentTenantId!.Value, [id], AssetHealthService.RefreshWait, ct)
                ?? throw new DomainException(AssetHealthService.AlreadyRunning, 409);
            return Results.Ok(result);
        }).RequirePermission(Permissions.AssetsEdit);
    }

    private static Validator CheckRatings(Validator v, int? safety, int? production, int? cost, int? environment, int? likelihood) => v
        .When(safety is < 1 or > 5, "safety", RatingMessage)
        .When(production is < 1 or > 5, "production", RatingMessage)
        .When(cost is < 1 or > 5, "cost", RatingMessage)
        .When(environment is < 1 or > 5, "environment", RatingMessage)
        .When(likelihood is < 1 or > 5, "likelihood", RatingMessage);

    /// <summary>Stores the ratings; an assessed asset's level becomes the matrix cell. Clearing every rating leaves the level as it is (now hand-set).</summary>
    private static void Rate(Asset a, int? safety, int? production, int? cost, int? environment, int? likelihood, IReadOnlyList<Criticality> matrix)
    {
        a.SafetyConsequence = (byte?)safety; a.ProductionConsequence = (byte?)production; a.CostConsequence = (byte?)cost;
        a.EnvironmentConsequence = (byte?)environment; a.FailureLikelihood = (byte?)likelihood;
        if (Consequence.IsAssessed(a)) a.Criticality = CriticalityMatrix.LevelOf(matrix, Consequence.Of(a), a.FailureLikelihood!.Value);
    }

    /// <summary>The organization's matrix (the default when none valid is stored).</summary>
    internal static async Task<IReadOnlyList<Criticality>> MatrixAsync(CmmsDbContext db, CancellationToken ct)
    {
        var matrix = (await db.Tenants.AsNoTracking().Where(t => t.Id == db.CurrentTenantId).Select(t => t.Settings).FirstAsync(ct)).Health?.Matrix;
        return CriticalityMatrix.IsValid(matrix) ? matrix! : CriticalityMatrix.Default;
    }

    /// <summary>
    /// Scores the changed assets right after their save commits. Never fails the request: a lock still busy after 15 s gives a null result, and any
    /// other failure is logged (type only); the saved change stands and the next run scores it.
    /// </summary>
    internal static async Task TryRefreshAsync(IServiceProvider sp, CmmsDbContext db, IReadOnlyCollection<Guid> assetIds, CancellationToken ct)
    {
        if (assetIds.Count == 0) return;
        try { await AssetHealthService.RefreshAsync(sp, db.CurrentTenantId!.Value, assetIds, AssetHealthService.SaveWait, ct); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(CriticalityEndpoints)).LogWarning("Asset health refresh failed after a save ({ExceptionType})", e.GetType().Name);
        }
    }
}
