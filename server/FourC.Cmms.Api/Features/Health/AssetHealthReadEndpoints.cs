using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>What the person asked the ranked list (and its Excel file, and the asset-risk report) to hold. <see cref="Band"/> is the RISK band: low, medium, high or veryHigh.</summary>
public sealed record HealthListFilter(Guid? SiteId = null, Guid? CategoryId = null, string? Criticality = null, string? Band = null, int? Consequence = null, int? Likelihood = null, string? Search = null);

/// <summary>One line of the ranked list. <see cref="Band"/> is the health band (good, fair, poor, veryPoor, failing); <see cref="RiskBand"/> is low, medium, high or veryHigh. Health, likelihood and risk are null for an asset with no data.</summary>
public sealed record HealthListRow(Guid AssetId, string AssetNumber, string Name, string SiteName, string? CategoryName, Criticality Criticality, int Consequence, int? Health, string? Band,
    int? Likelihood, int? Risk, string? RiskBand, string? TopContributor, DateOnly? EndOfLife, decimal? Mrr, bool MrrFlag);

/// <summary>
/// The ranked list of current health rows (0.37.0): the one query behind the list, its Excel file and the asset-risk report, so they always agree.
/// It reads through the person's own site limits (the health tables are filtered by their asset) and never lifts them.
/// </summary>
internal static class HealthList
{
    internal const string BandMessage = "Choose a band from the list.";
    internal const int MaxPageSize = 100;
    internal const int MaxExport = 5000;

    /// <summary>The Excel file holds at most this many rows (<see cref="MaxExport"/>). Settable for tests only.</summary>
    internal static int ExportMost = MaxExport;

    /// <summary>Assets that carry a health score: not Disposed, not spare units. (Deleted ones are already out of every query.)</summary>
    internal static IQueryable<Asset> Scored(CmmsDbContext db) => db.Assets.Where(a => a.Status != AssetStatus.Disposed).Where(AssetEndpoints.NotSpareUnit);

    /// <summary>The assets in the scope of a site and a category (the map's "not scored" counts from here).</summary>
    internal static IQueryable<Asset> ScopeAssets(CmmsDbContext db, Guid? siteId, Guid? categoryId)
    {
        var assets = Scored(db);
        if (siteId is { } s) assets = assets.Where(a => a.SiteId == s);
        if (categoryId is { } c) assets = assets.Where(a => a.CategoryId == c);
        return assets;
    }

    /// <summary>The current rows of scored assets that match the filter. Rows of assets disposed or turned into spare units since the last run stay out.</summary>
    internal static IQueryable<AssetHealth> Rows(CmmsDbContext db, HealthListFilter f)
    {
        var assets = ScopeAssets(db, f.SiteId, f.CategoryId);
        if (f.Search.Clean() is { } term) assets = assets.Where(a => a.AssetNumber.Contains(term) || a.Name.Contains(term) || a.NameAr!.Contains(term));
        var q = db.AssetHealth.AsNoTracking().Where(h => assets.Any(a => a.Id == h.AssetId));
        var levels = (f.Criticality ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => Enum.TryParse<Criticality>(x, true, out var e) ? (Criticality?)e : null).OfType<Criticality>().ToList();
        if (levels.Count > 0) q = q.Where(h => levels.Contains(h.Criticality));
        if (RiskRange(f.Band) is var (low, high)) q = q.Where(h => h.Risk >= low && h.Risk <= high);
        if (f.Consequence is { } consequence) q = q.Where(h => h.Consequence == consequence);
        if (f.Likelihood is { } likelihood) q = q.Where(h => h.Likelihood == likelihood);
        return q;
    }

    /// <summary>The risk band's range of scores; null for no band; a name outside the four is refused.</summary>
    private static (int Low, int High)? RiskRange(string? band)
    {
        if (band.Clean() is not { } name) return null;
        if (name.Equals("low", StringComparison.OrdinalIgnoreCase)) return (1, 4);
        if (name.Equals("medium", StringComparison.OrdinalIgnoreCase)) return (5, 9);
        if (name.Equals("high", StringComparison.OrdinalIgnoreCase)) return (10, 14);
        if (name.Equals("veryHigh", StringComparison.OrdinalIgnoreCase)) return (15, 25);
        throw new DomainException(BandMessage);
    }

    /// <summary>The stored weights ("3,2,3,2,1,2,1,1"), or the defaults when the text is not eight numbers.</summary>
    internal static int[] WeightsOf(string weights)
    {
        var parts = (weights ?? "").Split(',');
        return parts.Length == HealthKeys.All.Count && parts.All(p => int.TryParse(p, out _)) ? parts.Select(int.Parse).ToArray() : new HealthSettings().Weights;
    }

    internal static HealthResult Combine(IReadOnlyList<byte?> scores, string weights) => HealthMath.Combine(scores, WeightsOf(weights));

    /// <summary>Ranked by risk (highest first), then health (lowest first), then asset number. Assets with no risk come last.</summary>
    internal static async Task<(int Total, List<HealthListRow> Rows)> QueryAsync(CmmsDbContext db, HealthListFilter f, int skip, int take, CancellationToken ct)
    {
        var q = Rows(db, f);
        var total = await q.CountAsync(ct);
        var flag = (await db.Tenants.AsNoTracking().Where(t => t.Id == db.CurrentTenantId).Select(t => t.Settings).FirstOrDefaultAsync(ct))?.Health?.MrrFlagPercent ?? new HealthSettings().MrrFlagPercent;
        var page = await (from h in q
                          join a in db.Assets on h.AssetId equals a.Id
                          orderby h.Risk descending, h.Health, a.AssetNumber, h.AssetId
                          select new
                          {
                              h.AssetId, a.AssetNumber, a.Name, a.NameAr, SiteName = a.Site!.Name, CategoryName = a.Category == null ? null : a.Category.Name,
                              CategoryNameAr = a.Category == null ? null : a.Category.NameAr, h.Criticality, h.Consequence, h.Health, h.Likelihood, h.Risk, h.Mrr, h.Weights, h.Facts,
                              h.AgeScore, h.PmScore, h.BreakdownsScore, h.ReadingsScore, h.BacklogScore, h.DowntimeScore, h.CostScore, h.StepsScore,
                          }).Skip(skip).Take(take).ToListAsync(ct);

        var rows = page.Select(r =>
        {
            var top = Combine([r.AgeScore, r.PmScore, r.BreakdownsScore, r.ReadingsScore, r.BacklogScore, r.DowntimeScore, r.CostScore, r.StepsScore], r.Weights).Losses.FirstOrDefault();
            return new HealthListRow(r.AssetId, r.AssetNumber, Bilingual.Pick(r.Name, r.NameAr), r.SiteName, r.CategoryName is null ? null : Bilingual.Pick(r.CategoryName, r.CategoryNameAr),
                r.Criticality, r.Consequence, r.Health, r.Health is { } health ? HealthMath.HealthBand(health) : null, r.Likelihood, r.Risk, r.Risk is { } risk ? HealthMath.RiskBand(risk) : null,
                top is { PointsLost: > 0 } ? top.Key : null, EndOfLifeOf(r.Facts), r.Mrr, r.Mrr is { } mrr && mrr >= flag);
        }).ToList();
        return (total, rows);
    }

    private static DateOnly? EndOfLifeOf(string facts)
    {
        try
        {
            return JsonNode.Parse(facts)?["endOfLife"]?.GetValue<string>() is { } text && DateOnly.TryParse(text, out var day) ? day : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return null; }
    }
}

/// <summary>
/// Reading asset health (0.37.0): one asset's trace, the risk heat map, the ranked list and its Excel file, the trend and the data-quality queues. All of it
/// reads the rows the daily run (or a refresh) stored, through the person's own site limits.
/// </summary>
public static class AssetHealthReadEndpoints
{
    internal const string QueueMessage = "Choose a queue from the list.";
    internal const int PageSize = 100;

    internal static readonly string[] Queues = ["no-install-date", "no-expected-life", "not-assessed", "missing-specifications", "below-what-stops"];

    private sealed record QueueRow(Guid AssetId, string AssetNumber, string Name, string SiteName);
    private sealed record TrendPoint(DateOnly Day, byte? Health, byte? Risk);

    public static void MapAssetHealthReadEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/assets/{id:guid}/health", async (Guid id, HttpContext http, CmmsDbContext db, PermissionService permissions, CancellationToken ct) =>
        {
            var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
            if (asset is null) return Results.NotFound();
            // Only a scored asset shows a row: one disposed or made a spare unit since the last run has none.
            var scored = HealthList.Scored(db);
            var row = await db.AssetHealth.AsNoTracking().Where(h => h.AssetId == id && scored.Any(a => a.Id == h.AssetId)).FirstOrDefaultAsync(ct);
            if (row is null) return Results.Ok(new { asOf = (DateOnly?)null });

            var money = Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var me) && (await permissions.GetAsync(me)).Contains(Permissions.WorkOrdersView);
            var flag = (await db.Tenants.AsNoTracking().Where(t => t.Id == db.CurrentTenantId).Select(t => t.Settings).FirstAsync(ct)).Health?.MrrFlagPercent ?? new HealthSettings().MrrFlagPercent;
            var from = row.Day.AddDays(-364);
            var trend = await db.AssetHealthDays.AsNoTracking().Where(d => d.AssetId == id && d.Day >= from && d.Day <= row.Day).OrderBy(d => d.Day)
                .Select(d => new TrendPoint(d.Day, d.Health, d.Risk)).ToListAsync(ct);
            return Results.Ok(Detail(asset, row, trend, money, flag));
        }).RequirePermission(Permissions.AssetsView).WithTags("Asset health");

        var g = api.MapGroup("/asset-health").WithTags("Asset health");

        g.MapGet("/map", async (Guid? siteId, Guid? categoryId, CmmsDbContext db, CancellationToken ct) =>
        {
            var filter = new HealthListFilter(siteId, categoryId);
            var cells = await HealthList.Rows(db, filter).Where(h => h.Risk != null).GroupBy(h => new { h.Consequence, h.Likelihood }).Select(x => new { x.Key.Consequence, x.Key.Likelihood, Count = x.Count() }).ToListAsync(ct);
            var counts = cells.ToDictionary(c => ((int)c.Consequence, (int)c.Likelihood!.Value), c => c.Count);
            var grid = new List<object>(25);
            for (var likelihood = 1; likelihood <= 5; likelihood++)
                for (var consequence = 1; consequence <= 5; consequence++)
                    grid.Add(new { consequence, likelihood, count = counts.GetValueOrDefault((consequence, likelihood)) });
            int InBand(int low, int high) => cells.Where(c => c.Consequence * c.Likelihood!.Value >= low && c.Consequence * c.Likelihood!.Value <= high).Sum(c => c.Count);
            var scored = cells.Sum(c => c.Count);
            var assets = await HealthList.ScopeAssets(db, siteId, categoryId).CountAsync(ct);
            var asOf = await db.AssetHealth.AsNoTracking().MaxAsync(h => (DateOnly?)h.Day, ct);
            return Results.Ok(new
            {
                asOf, cells = grid, bands = new { low = InBand(1, 4), medium = InBand(5, 9), high = InBand(10, 14), veryHigh = InBand(15, 25) },
                notScored = Math.Max(0, assets - scored),
            });
        }).RequirePermission(Permissions.AssetsView);

        g.MapGet("/list", async (Guid? siteId, Guid? categoryId, string? criticality, string? band, int? consequence, int? likelihood, string? search, int? page, int? pageSize,
            CmmsDbContext db, CancellationToken ct) =>
        {
            var size = Math.Clamp(pageSize ?? 25, 1, HealthList.MaxPageSize);
            var number = Math.Max(1, page ?? 1);
            var (total, rows) = await HealthList.QueryAsync(db, new HealthListFilter(siteId, categoryId, criticality, band, consequence, likelihood, search), (number - 1) * size, size, ct);
            return Results.Ok(new { total, rows });
        }).RequirePermission(Permissions.AssetsView);

        g.MapGet("/list.xlsx", async (Guid? siteId, Guid? categoryId, string? criticality, string? band, int? consequence, int? likelihood, string? search, HttpContext http, CmmsDbContext db,
            CancellationToken ct) =>
        {
            var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
            var tz = TimeZoneInfo.TryFindSystemTimeZoneById(settings.TimeZone ?? "UTC", out var found) ? found : TimeZoneInfo.Utc;
            var (total, rows) = await HealthList.QueryAsync(db, new HealthListFilter(siteId, categoryId, criticality, band, consequence, likelihood, search), 0, HealthList.ExportMost, ct);
            if (total > rows.Count) http.Response.Headers[ListExport.TruncatedHeader] = "true"; // as every list's export says it was cut
            var export = rows.Select(r => (object)new ExportRow(r.AssetNumber, r.Name, r.SiteName, r.CategoryName, r.Criticality, r.Consequence, r.Health, r.Band is { } hb ? HealthBandWord(hb) : null,
                r.Likelihood, r.Risk, r.RiskBand is { } rb ? RiskBandWord(rb) : null, r.TopContributor is { } c ? ContributorWord(c) : null, r.EndOfLife, r.Mrr, r.MrrFlag)).ToList();
            IReadOnlyList<ExportColumn> columns =
            [
                new("assetNumber", Translator.T("Asset number")), new("name", Translator.T("Name")), new("site", Translator.T("Site")), new("category", Translator.T("Category")),
                new("level", Translator.T("Level")), new("consequence", Translator.T("Consequence")), new("health", Translator.T("Health")), new("healthBand", Translator.T("Health band")),
                new("likelihood", Translator.T("Likelihood")), new("risk", Translator.T("Risk")), new("riskBand", Translator.T("Risk band")),
                new("biggestContributor", Translator.T("Biggest contributor")), new("endOfLife", Translator.T("End of life")),
                new("mrr", Translator.T("Maintenance cost to replacement cost (%)")), new("replaceOrRepair", Translator.T("Replace or repair flag")),
            ];
            var bytes = TableExport.Xlsx(Translator.T("Asset health"), columns, TableExport.Rows(export, columns, tz, settings));
            return Results.File(bytes, ListExport.XlsxType, $"asset-health-{DateTime.UtcNow:yyyyMMdd-HHmm}.xlsx");
        }).RequirePermission(Permissions.AssetsView);

        g.MapGet("/trend", async (int? days, Guid? siteId, CmmsDbContext db, CancellationToken ct) =>
        {
            var span = Math.Clamp(days ?? 90, 7, 365);
            var today = OrganizationTime.Today(DateTimeOffset.UtcNow, await OrganizationTime.ZoneOfAsync(db, ct));
            var from = today.AddDays(-(span - 1));
            // Always through the assets, which carry the deleted and site filters: a deleted asset's stored days stay, but out of the trend.
            var q = db.AssetHealthDays.AsNoTracking().Where(d => d.Day >= from && d.Day <= today)
                .Where(d => db.Assets.Any(a => a.Id == d.AssetId && (siteId == null || a.SiteId == siteId)));
            var rows = await q.GroupBy(d => d.Day).Select(x => new
            {
                Day = x.Key, Low = x.Count(d => d.Risk != null && d.Risk <= 4), Medium = x.Count(d => d.Risk >= 5 && d.Risk <= 9), High = x.Count(d => d.Risk >= 10 && d.Risk <= 14),
                VeryHigh = x.Count(d => d.Risk >= 15), Average = x.Average(d => (double?)d.Health),
            }).OrderBy(x => x.Day).ToListAsync(ct);
            return Results.Ok(rows.Select(r => new { day = r.Day, low = r.Low, medium = r.Medium, high = r.High, veryHigh = r.VeryHigh, averageHealth = r.Average is { } a ? Math.Round(a, 1) : (double?)null }));
        }).RequirePermission(Permissions.AssetsView);

        g.MapGet("/quality", async (string? queue, int? page, CmmsDbContext db, CancellationToken ct) =>
        {
            var chosen = queue.Clean();
            if (chosen is not null && !Queues.Contains(chosen)) throw new DomainException(QueueMessage);
            var number = Math.Max(1, page ?? 1);

            var counts = new Dictionary<string, int>();
            var held = new Dictionary<string, List<QueueRow>>();
            foreach (var (name, test) in SqlQueues)
                counts[name] = await Active(db).CountAsync(test, ct);
            var specs = await MissingSpecificationsAsync(db, ct);
            var below = await BelowWhatStopsAsync(db, ct);
            held["missing-specifications"] = specs;
            held["below-what-stops"] = below;

            List<QueueRow> rows = [];
            if (chosen is not null && SqlQueues.TryGetValue(chosen, out var wanted))
                rows = (await Active(db).Where(wanted).OrderBy(a => a.AssetNumber).ThenBy(a => a.Id).Skip((number - 1) * PageSize).Take(PageSize)
                    .Select(a => new { a.Id, a.AssetNumber, a.Name, a.NameAr, SiteName = a.Site!.Name }).ToListAsync(ct))
                    .Select(a => new QueueRow(a.Id, a.AssetNumber, Bilingual.Pick(a.Name, a.NameAr), a.SiteName)).ToList();
            else if (chosen is not null) rows = held[chosen].Skip((number - 1) * PageSize).Take(PageSize).ToList();

            return Results.Ok(new
            {
                counts = new
                {
                    noInstallDate = counts["no-install-date"], noExpectedLife = counts["no-expected-life"], notAssessed = counts["not-assessed"],
                    missingSpecifications = specs.Count, belowWhatStops = below.Count,
                },
                rows = rows.Select(r => new { assetId = r.AssetId, assetNumber = r.AssetNumber, name = r.Name, siteName = r.SiteName }),
            });
        }).RequirePermission(Permissions.AssetsView);
    }

    // ---------------- One asset ----------------

    private static object Detail(Asset asset, AssetHealth row, List<TrendPoint> trend, bool money, int flag)
    {
        var facts = (JsonNode.Parse(row.Facts) as JsonObject) ?? [];
        static double? Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
        var scores = new[] { row.AgeScore, row.PmScore, row.BreakdownsScore, row.ReadingsScore, row.BacklogScore, row.DowntimeScore, row.CostScore, row.StepsScore };
        var weights = HealthList.WeightsOf(row.Weights);
        var lost = HealthList.Combine(scores, row.Weights).Losses.ToDictionary(l => l.Key, l => l.PointsLost);
        var c1 = Num(facts["cost"]?["c1"]);
        var c0 = Num(facts["cost"]?["c0"]);
        double? ratio = c0 is > 0 ? Math.Round((c1 ?? 0) / c0.Value, 3) : null;

        var contributors = HealthKeys.All.Select((key, i) =>
        {
            JsonNode? f;
            if (key == "cost")
            {
                // The ratio r is for everyone; the money behind it only for people who may see costs.
                var own = new JsonObject { ["ratio"] = ratio };
                if (money) { own["c1"] = c1; own["c0"] = c0; }
                f = own;
            }
            else f = facts[key]?.DeepClone();
            return new { key, score = (int?)scores[i], weight = weights[i], pointsLost = Math.Round(lost.GetValueOrDefault(key), 4), facts = f };
        }).OrderByDescending(c => c.pointsLost).ToList(); // a stable sort: equal losses keep the contributor order

        var body = new Dictionary<string, object?>
        {
            ["asOf"] = row.Day,
            ["health"] = row.Health,
            ["band"] = row.Health is { } h ? HealthMath.HealthBand(h) : null,
            ["likelihood"] = row.Likelihood,
            ["consequence"] = row.Consequence,
            ["consequenceSource"] = Consequence.IsAssessed(asset) ? "assessment" : "level",
            ["risk"] = row.Risk,
            ["riskBand"] = row.Risk is { } r ? HealthMath.RiskBand(r) : null,
            ["contributors"] = contributors,
            ["assessment"] = new
            {
                safety = asset.SafetyConsequence, production = asset.ProductionConsequence, cost = asset.CostConsequence, environment = asset.EnvironmentConsequence,
                likelihood = asset.FailureLikelihood, assessed = Consequence.IsAssessed(asset), criticality = asset.Criticality,
            },
            ["effectiveAge"] = facts["age"]?["effectiveAge"]?.DeepClone(),
            ["expectedLife"] = facts["age"]?["expectedLife"]?.DeepClone(),
            ["endOfLife"] = facts["endOfLife"]?.DeepClone(),
            ["mrr"] = row.Mrr,
            ["mrrSource"] = facts["replacementSource"]?.DeepClone(),
            ["mrrFlag"] = row.Mrr is { } m && m >= flag,
        };
        if (money) body["money"] = new { c1, c0, replacementCost = facts["replacementCost"]?.DeepClone() };
        body["trend"] = trend.Select(t => new { day = t.Day, health = t.Health, risk = t.Risk }).ToList();
        return body;
    }

    // ---------------- Words for the Excel file ----------------

    internal static string HealthBandWord(string band) => band switch
    {
        "good" => Translator.T("Good"), "fair" => Translator.T("Fair"), "poor" => Translator.T("Poor"), "veryPoor" => Translator.T("Very poor"), _ => Translator.T("Failing"),
    };

    internal static string RiskBandWord(string band) => band switch
    {
        "low" => Translator.T("Low"), "medium" => Translator.T("Medium"), "high" => Translator.T("High"), _ => Translator.T("Very high"),
    };

    internal static string ContributorWord(string key) => key switch
    {
        "age" => Translator.T("Age"), "pm" => Translator.T("PM"), "breakdowns" => Translator.T("Breakdowns"), "readings" => Translator.T("Readings"),
        "backlog" => Translator.T("Backlog"), "downtime" => Translator.T("Downtime"), "cost" => Translator.T("Cost"), _ => Translator.T("Checklist steps"),
    };

    private sealed record ExportRow(string AssetNumber, string Name, string Site, string? Category, Criticality Level, int Consequence, int? Health, string? HealthBand, int? Likelihood,
        int? Risk, string? RiskBand, string? BiggestContributor, DateOnly? EndOfLife, decimal? Mrr, bool ReplaceOrRepair);

    // ---------------- Data-quality queues ----------------

    /// <summary>The assets the queues look at: not Disposed, not spare units.</summary>
    private static IQueryable<Asset> Active(CmmsDbContext db) => HealthList.Scored(db).AsNoTracking();

    /// <summary>The queues the database decides.</summary>
    private static readonly Dictionary<string, Expression<Func<Asset, bool>>> SqlQueues = new()
    {
        ["no-install-date"] = a => a.CommissionedOn == null,
        // The same life the calculation uses: the asset's own, else its category's. None, or not above 0, gives no age score.
        ["no-expected-life"] = a => (a.ExpectedLifeYears ?? (a.Category == null ? null : a.Category.ExpectedLifeYears)) == null
                                    || (a.ExpectedLifeYears ?? (a.Category == null ? null : a.Category.ExpectedLifeYears)) <= 0,
        // The opposite of Consequence.IsAssessed: a likelihood and at least one rated axis.
        ["not-assessed"] = a => a.FailureLikelihood == null
                                || (a.SafetyConsequence == null && a.ProductionConsequence == null && a.CostConsequence == null && a.EnvironmentConsequence == null),
    };

    /// <summary>
    /// Assets whose category has specification fields (a field with no category applies to every category, as everywhere else) with at least one empty value.
    /// The values sit in a JSON column, so this part is decided in memory over the assets those fields can touch.
    /// </summary>
    private static async Task<List<QueueRow>> MissingSpecificationsAsync(CmmsDbContext db, CancellationToken ct)
    {
        var defs = await db.CustomFields.AsNoTracking().Where(c => c.EntityType == "Asset" && c.IsSpecification).ToListAsync(ct);
        if (defs.Count == 0) return [];
        var assets = Active(db);
        if (defs.All(d => d.CategoryIds.Count > 0))
        {
            var categories = defs.SelectMany(d => d.CategoryIds).Distinct().ToList();
            assets = assets.Where(a => a.CategoryId != null && categories.Contains(a.CategoryId.Value));
        }
        var rows = await assets.Select(a => new { a.Id, a.AssetNumber, a.Name, a.NameAr, SiteName = a.Site!.Name, a.CategoryId, a.CustomFields }).ToListAsync(ct);
        return rows.Where(a => defs.Any(d => (d.CategoryIds.Count == 0 || (a.CategoryId is { } cat && d.CategoryIds.Contains(cat))) && string.IsNullOrWhiteSpace(a.CustomFields.GetValueOrDefault(d.Key))))
            .OrderBy(a => a.AssetNumber, StringComparer.Ordinal).ThenBy(a => a.Id)
            .Select(a => new QueueRow(a.Id, a.AssetNumber, Bilingual.Pick(a.Name, a.NameAr), a.SiteName)).ToList();
    }

    /// <summary>
    /// Assets with no live backup whose own consequence is lower than the highest of what stops with them. Only assets with a feeds or drives link leaving
    /// them can stop anything, so the walk is for those alone: the link graph is read once and each walk is in memory.
    /// </summary>
    private static async Task<List<QueueRow>> BelowWhatStopsAsync(CmmsDbContext db, CancellationToken ct)
    {
        var graph = await AssetLinks.LoadGraphAsync(db, ct);
        var candidates = graph.Sources.Where(id => graph.BackedUpBy(id).Count == 0).ToList();
        var found = new List<QueueRow>();
        foreach (var part in candidates.Chunk(1000))
        {
            var ids = part.ToList();
            foreach (var a in await Active(db).Include(a => a.Site).Where(a => ids.Contains(a.Id)).ToListAsync(ct))
            {
                var stops = (await AssetLinks.StopsAsync(db, graph, a.Id, ct)).Stops;
                if (stops.Count > 0 && stops.Max(s => s.Consequence) > Consequence.Of(a))
                    found.Add(new QueueRow(a.Id, a.AssetNumber, Bilingual.Pick(a.Name, a.NameAr), a.Site!.Name));
            }
        }
        return found.OrderBy(r => r.AssetNumber, StringComparer.Ordinal).ThenBy(r => r.AssetId).ToList();
    }
}
