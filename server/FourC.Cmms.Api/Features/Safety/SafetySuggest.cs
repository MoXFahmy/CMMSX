using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Safety;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Safety;

/// <summary>Exactly one of an asset, a work template or a work order.</summary>
public sealed record SuggestInput(Guid? AssetId, Guid? PmTaskId, Guid? WorkOrderId);

/// <summary>A hazard or a permit type the AI suggests, from the organization's own list, named in the reader's language.</summary>
public sealed record SuggestedItem(Guid Id, string Code, string Name, string Reason);

/// <summary>An existing isolation point the AI suggests.</summary>
public sealed record SuggestedPoint(Guid Id, string Code, string Where, string Reason);

/// <summary>A new isolation point the AI proposes (nothing is saved until a person ticks it).</summary>
public sealed record SuggestedNewPoint(string Where, EnergyType EnergyType, LockType LockType, VerifyMethod VerifyMethod, string Reason);

public sealed record SuggestionView(IReadOnlyList<SuggestedItem> Hazards, IReadOnlyList<SuggestedItem> PermitTypes, IReadOnlyList<SuggestedPoint> Points,
    IReadOnlyList<SuggestedNewPoint> NewPoints);

/// <summary>
/// AI suggestions for a safety plan (0.40.0): hazards, permit types and isolation points for an asset, a work template or a work order. The route only
/// answers; a person ticks rows and "Add ticked" saves them through the plan routes. A work template's plan holds no isolation points (C4), so no asset
/// and no points are sent for one and its answer's points are always empty. The plan's own permission guards it: <c>permits.manage</c> for an asset or
/// a template, <c>workorders.edit</c> for a work order.
/// </summary>
public static class SafetySuggest
{
    public const string ChooseOne = "Choose one asset, work template or work order.";
    public const string Refused = "The AI assistant couldn't suggest a safety plan.";
    public const int MaxHazards = 10, MaxPermitTypes = 3, MaxPoints = 10, MaxSentPoints = 50, MaxReason = 200, MaxSteps = 40;

    private const string Instructions = """
        You suggest safety precautions for maintenance work, for a maintenance planner to check. Answer only with the requested JSON.
        - hazards: codes from the organization's hazard list below that apply to this work, at most 10, most important first. Never invent a code.
        - permitTypes: codes from the permit type list below that this work needs, at most 3. Only when the work really needs one (for example hot work, confined space, work at height, excavation, electrical work). Never invent a code.
        - points: codes of the existing isolation points listed below that this work needs locked off, at most 10 together with newPoints. Empty when no points are listed.
        - newPoints: isolation points that are needed but not listed: where (a short place, such as "Main breaker of the pump panel"), the energy type, the lock type and how to check it is off. Empty when a listed point covers it, or when the work is a template.
        - reason: one short sentence for each, at most 200 characters, in English, using only what is given below.
        - Use only the asset, the task and the lists below. Do not make up facts about the asset. Prefer fewer, well-chosen rows over a long list.
        """;

    private static JsonObject EnumOf<T>() where T : struct, Enum =>
        new() { ["type"] = "string", ["enum"] = new JsonArray(System.Enum.GetNames<T>().Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()) };

    private static readonly JsonObject Schema = AiText.Obj(
        ("hazards", AiText.Arr(AiText.Obj(("code", AiText.Str()), ("reason", AiText.Str())))),
        ("permitTypes", AiText.Arr(AiText.Obj(("code", AiText.Str()), ("reason", AiText.Str())))),
        ("points", AiText.Arr(AiText.Obj(("code", AiText.Str()), ("reason", AiText.Str())))),
        ("newPoints", AiText.Arr(AiText.Obj(("where", AiText.Str()), ("energyType", EnumOf<EnergyType>()), ("lockType", EnumOf<LockType>()),
            ("verifyMethod", EnumOf<VerifyMethod>()), ("reason", AiText.Str())))));

    private sealed record Coded(string? Code, string? Reason);
    private sealed record NewPoint(string? Where, string? EnergyType, string? LockType, string? VerifyMethod, string? Reason);
    private sealed record Answer(List<Coded>? Hazards, List<Coded>? PermitTypes, List<Coded>? Points, List<NewPoint>? NewPoints);

    public static void Map(RouteGroupBuilder api) =>
        api.MapPost("/safety/suggest", (SuggestInput input, CmmsDbContext db, AiService ai, HttpContext http, PermissionService perms, CancellationToken ct) =>
            AiEndpoints.Guard(() => SuggestAsync(input, db, ai, http, perms, ct))).WithTags("AI assistant").RequireAuthorization();

    private static async Task<IResult> SuggestAsync(SuggestInput input, CmmsDbContext db, AiService ai, HttpContext http, PermissionService perms, CancellationToken ct)
    {
        var ids = new[] { input.AssetId, input.PmTaskId, input.WorkOrderId }.Count(i => i is not null);
        if (ids != 1) return AiEndpoints.Problem(StatusCodes.Status400BadRequest, ChooseOne);
        var mine = await perms.GetAsync(Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!));
        if (!mine.Contains(input.WorkOrderId is null ? Permissions.PermitsManage : Permissions.WorkOrdersEdit)) return Results.Forbid();

        var subject = await SubjectAsync(db, input, ct);
        if (subject is null) return Results.NotFound();
        await ai.EnsureSwitchedOnAsync(ct);

        var hazards = await db.Hazards.AsNoTracking().Where(h => h.IsActive).OrderBy(h => h.Code).ToListAsync(ct);
        var types = await db.PermitTypes.AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.Sequence).ThenBy(t => t.Code).ToListAsync(ct);
        // A template's plan holds no points, so none are sent for one.
        var points = subject.AssetFacts is null ? [] : await PointsAsync(db, subject, ct);

        var ask = new AiAsk(AiFeature.SafetyPlan, Instructions, "", Prompt(subject, hazards, types, points), Schema, AiEffort.Low, 4000);
        var run = await ai.RunAsync(AiFeature.SafetyPlan, input.WorkOrderId, null, null, ask, ct);
        if (run.Reply.Refused || run.Reply.Json is null) return AiEndpoints.Problem(StatusCodes.Status422UnprocessableEntity, Refused);
        Answer? a;
        try { a = JsonSerializer.Deserialize<Answer>(run.Reply.Json, AiText.Read); }
        catch (JsonException) { a = null; }
        if (a is null) return AiEndpoints.Problem(StatusCodes.Status502BadGateway, AiService.NoAnswer);
        // A new point becomes an isolation point in the library, which only someone who may manage permits can add: nobody else is offered one.
        return Results.Ok(Check(a, hazards, types, points, subject.AssetFacts is not null, mine.Contains(Permissions.PermitsManage)));
    }

    // ---------------- What the suggestion is for ----------------

    private sealed record AssetFacts(string Name, string? Category, string? Maker, string? Model, string LocationPath, List<string> Specs, Guid SiteId, Guid? LocationId, Guid AssetId);

    private sealed record Subject(string Kind, string Title, string? Description, List<string> Steps, AssetFacts? AssetFacts);

    private static async Task<Subject?> SubjectAsync(CmmsDbContext db, SuggestInput input, CancellationToken ct)
    {
        if (input.PmTaskId is { } templateId)
        {
            var t = await db.PmTasks.AsNoTracking().Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == templateId, ct);
            return t is null ? null : new Subject("Work template", t.Name, t.Description, t.Steps.OrderBy(s => s.Sequence).Select(s => s.Description).ToList(), null);
        }
        if (input.WorkOrderId is { } woId)
        {
            var w = await db.WorkOrders.AsNoTracking().Where(x => x.Id == woId)
                .Select(x => new { x.Title, x.Description, x.AssetId, x.SiteId, x.LocationId }).FirstOrDefaultAsync(ct);
            if (w is null) return null;
            var steps = await db.WorkOrderTasks.AsNoTracking().Where(s => s.WorkOrderId == woId).OrderBy(s => s.Sequence).Select(s => s.Description).ToListAsync(ct);
            return new Subject("Work order", w.Title, w.Description, steps, await FactsAsync(db, w.AssetId, w.SiteId, w.LocationId, ct));
        }
        var asset = await db.Assets.AsNoTracking().Where(x => x.Id == input.AssetId).Select(x => new { x.Id, x.SiteId, x.LocationId }).FirstOrDefaultAsync(ct);
        return asset is null ? null : new Subject("Asset", "", null, [], await FactsAsync(db, asset.Id, asset.SiteId, asset.LocationId, ct));
    }

    /// <summary>The asset's facts (a work order without an asset still has its site and location, for the points).</summary>
    private static async Task<AssetFacts> FactsAsync(CmmsDbContext db, Guid? assetId, Guid siteId, Guid? workOrderLocation, CancellationToken ct)
    {
        var a = assetId is null ? null : await db.Assets.AsNoTracking().Where(x => x.Id == assetId)
            .Select(x => new { x.Name, Category = x.Category == null ? null : x.Category.Name, x.Manufacturer, x.Model, x.LocationId, x.CustomFields }).FirstOrDefaultAsync(ct);
        var locationId = a?.LocationId ?? workOrderLocation;
        var path = "";
        if (locationId is { } loc)
        {
            var p = await db.Locations.AllSites().AsNoTracking().Where(l => l.Id == loc).Select(l => l.Path).FirstOrDefaultAsync(ct);
            if (p is not null)
            {
                var pathIds = LocationEndpoints.PathIds(p).ToList();
                var names = await db.Locations.AllSites().AsNoTracking().Where(l => pathIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Name, ct);
                path = string.Join(" › ", pathIds.Select(id => names.GetValueOrDefault(id, "?")));
            }
        }
        var specs = new List<string>();
        if (a is { CustomFields.Count: > 0 })
        {
            var defs = await db.CustomFields.AsNoTracking().Where(d => d.EntityType == "Asset" && d.IsSpecification).OrderBy(d => d.SortOrder).ThenBy(d => d.Label).ToListAsync(ct);
            foreach (var d in defs)
                if (a.CustomFields.TryGetValue(d.Key, out var v) && !string.IsNullOrWhiteSpace(v))
                    specs.Add($"{AiText.Clip(d.Label, 100)}: {AiText.Clip(v, 100)}{(string.IsNullOrWhiteSpace(d.Unit) ? "" : " " + AiText.Clip(d.Unit, 20))}");
        }
        return new AssetFacts(a?.Name ?? "", a?.Category, a?.Manufacturer, a?.Model, path, specs, siteId, locationId, assetId ?? Guid.Empty);
    }

    /// <summary>Up to 50 active points of the asset's site that are at the asset, at its location or at one of the location's ancestors.</summary>
    private static async Task<List<IsolationPoint>> PointsAsync(CmmsDbContext db, Subject s, CancellationToken ct)
    {
        var f = s.AssetFacts!;
        var near = new List<Guid>();
        if (f.LocationId is { } loc)
        {
            var p = await db.Locations.AllSites().AsNoTracking().Where(l => l.Id == loc).Select(l => l.Path).FirstOrDefaultAsync(ct);
            if (p is not null) near = LocationEndpoints.PathIds(p).ToList();
        }
        var assetId = f.AssetId == Guid.Empty ? (Guid?)null : f.AssetId;
        return await db.IsolationPoints.AsNoTracking()
            .Where(x => x.IsActive && x.SiteId == f.SiteId && ((assetId != null && x.AssetId == assetId) || (x.LocationId != null && near.Contains(x.LocationId.Value))))
            .OrderBy(x => x.Code).Take(MaxSentPoints).ToListAsync(ct);
    }

    // ---------------- The question and the checked answer ----------------

    private static string Prompt(Subject s, List<Hazard> hazards, List<PermitType> types, List<IsolationPoint> points)
    {
        var b = new StringBuilder();
        if (s.AssetFacts is { } f)
        {
            b.Append("Asset:\n").Append($"Name: {AiText.Clip(f.Name, 200)}\n");
            if (!string.IsNullOrWhiteSpace(f.Category)) b.Append($"Category: {AiText.Clip(f.Category, 200)}\n");
            if (!string.IsNullOrWhiteSpace(f.Maker)) b.Append($"Maker: {AiText.Clip(f.Maker, 200)}\n");
            if (!string.IsNullOrWhiteSpace(f.Model)) b.Append($"Model: {AiText.Clip(f.Model, 200)}\n");
            if (f.LocationPath.Length > 0) b.Append($"Location: {AiText.Clip(f.LocationPath, 500)}\n");
            if (f.Specs.Count > 0) b.Append("Specifications:\n").Append(AiText.Lines(f.Specs, x => x)).Append('\n');
            b.Append('\n');
        }
        if (s.Kind != "Asset")
        {
            b.Append($"{s.Kind}: {AiText.Clip(s.Title, 300)}\n");
            if (!string.IsNullOrWhiteSpace(s.Description)) b.Append($"Description: {AiText.Clip(s.Description, 1500)}\n");
            b.Append("Steps:\n").Append(AiText.Lines(s.Steps.Take(MaxSteps), x => $"- {AiText.Clip(x, 300)}")).Append("\n\n");
        }
        b.Append("Hazards (code — name):\n").Append(AiText.Lines(hazards, h => $"{h.Code} — {h.Name}")).Append("\n\n")
         .Append("Permit types (code — name):\n").Append(AiText.Lines(types, t => $"{t.Code} — {t.Name}")).Append("\n\n");
        if (s.AssetFacts is not null)
            b.Append("Isolation points near the asset (code — where — energy, lock):\n")
             .Append(AiText.Lines(points, p => $"{p.Code} — {AiText.Clip(p.Where, 300)} — {p.EnergyType}, {p.LockType}")).Append('\n');
        else
            b.Append("This is a work template: answer with hazards and permit types only; points and newPoints must be empty.\n");
        return b.ToString();
    }

    /// <summary>
    /// The answer cut to what the organization has: unknown codes dropped, repeats ignored, at most 10 hazards, 3 types and 10 points together, reasons of
    /// 200. New points only for a reader who may add them (<paramref name="newPointsAllowed"/>), each place once (trimmed, any case), and none that names
    /// a point already in the list by its code or place.
    /// </summary>
    private static SuggestionView Check(Answer a, List<Hazard> hazards, List<PermitType> types, List<IsolationPoint> points, bool pointsAllowed, bool newPointsAllowed)
    {
        static string Key(string? code) => (code ?? "").Trim().ToUpperInvariant();
        static string Reason(string? r) => AiText.Clip(r, MaxReason);

        var hazardByCode = hazards.GroupBy(h => Key(h.Code)).ToDictionary(g => g.Key, g => g.First());
        var typeByCode = types.GroupBy(t => Key(t.Code)).ToDictionary(g => g.Key, g => g.First());
        var pointByCode = points.GroupBy(p => Key(p.Code)).ToDictionary(g => g.Key, g => g.First());

        var hazardRows = (a.Hazards ?? []).Where(x => hazardByCode.ContainsKey(Key(x.Code))).DistinctBy(x => Key(x.Code)).Take(MaxHazards)
            .Select(x => { var h = hazardByCode[Key(x.Code)]; return new SuggestedItem(h.Id, h.Code, Bilingual.Pick(h.Name, h.NameAr), Reason(x.Reason)); }).ToList();
        var typeRows = (a.PermitTypes ?? []).Where(x => typeByCode.ContainsKey(Key(x.Code))).DistinctBy(x => Key(x.Code)).Take(MaxPermitTypes)
            .Select(x => { var t = typeByCode[Key(x.Code)]; return new SuggestedItem(t.Id, t.Code, Bilingual.Pick(t.Name, t.NameAr), Reason(x.Reason)); }).ToList();
        if (!pointsAllowed) return new SuggestionView(hazardRows, typeRows, [], []);

        var pointRows = (a.Points ?? []).Where(x => pointByCode.ContainsKey(Key(x.Code))).DistinctBy(x => Key(x.Code)).Take(MaxPoints)
            .Select(x => { var p = pointByCode[Key(x.Code)]; return new SuggestedPoint(p.Id, p.Code, Bilingual.Pick(p.Where, p.WhereAr), Reason(x.Reason)); }).ToList();
        var known = points.SelectMany(p => new[] { p.Code, p.Where, p.WhereAr }).Select(Key).Where(k => k.Length > 0).ToHashSet();
        var fresh = (newPointsAllowed ? a.NewPoints ?? [] : []).Where(x => !string.IsNullOrWhiteSpace(x.Where) && !known.Contains(Key(x.Where)))
            .DistinctBy(x => Key(x.Where)).Take(MaxPoints - pointRows.Count)
            .Select(x => new SuggestedNewPoint(AiText.Clip(x.Where, 300), Parse(x.EnergyType, EnergyType.Other), Parse(x.LockType, LockType.Other), Parse(x.VerifyMethod, VerifyMethod.Other), Reason(x.Reason)))
            .ToList();
        return new SuggestionView(hazardRows, typeRows, pointRows, fresh);
    }

    private static T Parse<T>(string? s, T fallback) where T : struct, Enum => System.Enum.TryParse<T>(s, true, out var v) && System.Enum.IsDefined(v) ? v : fallback;
}
