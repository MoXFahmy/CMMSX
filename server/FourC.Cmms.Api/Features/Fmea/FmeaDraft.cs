using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Api.Features.Ai.AiText;

namespace FourC.Cmms.Api.Features.Fmea;

/// <summary>
/// The AI draft of a category's failure modes (0.39.0): the facts about the category, the ask, the check of the answer and "Add ticked". Claude
/// writes only proposal items; a person ticks the modes to add, and only then are failure modes made.
/// </summary>
internal static class FmeaDraft
{
    public const int MaxModes = 12, MaxTasks = 3, MaxSteps = 10, MaxText = 300, MaxTokens = 32000;
    /// <summary>The whole call's cap: 600 s, as a manual reading's (a full draft can take minutes to write; it runs in the background, below the 15-minute stuck sweep).</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(600);
    public const string Refused = "The AI assistant couldn't draft failure modes for this category.";
    public const string NothingTicked = "Tick at least one failure mode to add.";
    public const string NotOpen = "This draft is no longer open.";
    public const string Stale = "This draft was changed by someone else. Reload it.";

    private const int MaxName = 200, MaxTaskText = 500, MaxHistory = 40, MaxModels = 10, HistoryYears = 3;

    /// <summary>What the prompt knows about a category. <c>Codes</c> use short keys ("c1", "c2"…) the answer must use, as <see cref="AiTranslate"/> does.</summary>
    internal sealed record DraftFacts(string CategoryName, string? Description, List<(string Name, string? Unit)> Specs, int AssetCount, List<(string? Manufacturer, string? Model, int Count)> Models,
        List<HistoryLine> History, List<(string Key, Guid Id, string Code, string Name)> Codes, List<string> ExistingModes);

    internal sealed record HistoryLine(string? Symptom, string? Cause, string? Remedy, int Count, decimal DowntimeHours);

    // ---------------- Facts ----------------

    /// <summary>
    /// The category's specification fields, counted assets, top models, three years of breakdowns on those assets (top 40 symptom/cause/remedy combinations),
    /// the usable cause codes and the modes it already has. Organization-wide (C14): the asset and work order queries lift the site filter, and only
    /// names and numbers leave them.
    /// </summary>
    internal static async Task<DraftFacts> FactsAsync(CmmsDbContext db, Guid categoryId, DateOnly today, TimeZoneInfo tz, CancellationToken ct)
    {
        // A category deleted while its draft waited (soft deletes included, by the filter) is a clean failure, not an error.
        var category = await db.AssetCategories.AsNoTracking().Where(c => c.Id == categoryId).Select(c => new { c.Name, c.Description }).FirstOrDefaultAsync(ct)
            ?? throw new FmeaFailedException(FmeaFailures.Refused);
        // As the nameplate reading does: a specification of every category (no categories listed) counts too.
        var specs = (await db.CustomFields.AsNoTracking().Where(c => c.EntityType == "Asset" && c.IsSpecification).OrderBy(c => c.SortOrder).ThenBy(c => c.Label).ToListAsync(ct))
            .Where(c => c.CategoryIds.Count == 0 || c.CategoryIds.Contains(categoryId)).Select(c => (c.Label, c.Unit)).ToList();

        var counted = FmeaHistory.Counted(db, categoryId);
        var assetCount = await counted.CountAsync(ct);
        var models = (await counted.GroupBy(a => new { a.Manufacturer, a.Model }).Select(g => new { g.Key.Manufacturer, g.Key.Model, Count = g.Count() })
            .OrderByDescending(m => m.Count).ThenBy(m => m.Manufacturer).ThenBy(m => m.Model).Take(MaxModels).ToListAsync(ct))
            .Select(m => (m.Manufacturer, m.Model, m.Count)).ToList();

        var from = DowntimeMath.Midnight(today.AddYears(-HistoryYears).AddDays(1), tz);
        var to = DowntimeMath.Midnight(today.AddDays(1), tz);
        var history = (await db.WorkOrders.AllSites().Where(FmeaHistory.Breakdown)
            .Where(w => w.CreatedAt >= from && w.CreatedAt < to && counted.Any(a => a.Id == w.AssetId))
            .GroupBy(w => new { Symptom = w.Symptom == null ? null : w.Symptom.Name, Cause = w.FailureCode == null ? null : w.FailureCode.Name, Remedy = w.Remedy == null ? null : w.Remedy.Name })
            .Select(g => new { g.Key.Symptom, g.Key.Cause, g.Key.Remedy, Count = g.Count(), Downtime = g.Sum(w => w.DowntimeHours ?? 0m) })
            .OrderByDescending(h => h.Count).ThenBy(h => h.Cause).ThenBy(h => h.Symptom).ThenBy(h => h.Remedy).Take(MaxHistory).ToListAsync(ct))
            .Select(h => new HistoryLine(h.Symptom, h.Cause, h.Remedy, h.Count, h.Downtime)).ToList();

        var codes = (await db.FailureCodes.AsNoTracking().Where(c => c.IsActive && !c.IsCatchAll).OrderBy(c => c.Code).Select(c => new { c.Id, c.Code, c.Name }).ToListAsync(ct))
            .Select((c, n) => ($"c{n + 1}", c.Id, c.Code, c.Name)).ToList();
        var existing = await db.FailureModes.AsNoTracking().Where(m => m.AssetCategoryId == categoryId).OrderBy(m => m.Sequence).Select(m => m.Name).ToListAsync(ct);
        return new DraftFacts(category.Name, category.Description, specs, assetCount, models, history, codes, existing);
    }

    // ---------------- The ask ----------------

    private const string Instructions =
        "You are a reliability engineer helping a maintenance team in Egypt write the FMEA (failure mode and effects analysis) of one asset category. " +
        "Answer only with the requested JSON. Write in English.";

    private const string SharedContext = """
        What an FMEA is: a list of the ways assets of one category fail (failure modes). Each failure mode has its effect, its causes, the controls that exist today, and three ratings from 1 to 10: severity (S), occurrence (O) and detection (D). The risk priority number RPN = S x O x D (1 to 1,000) ranks the modes; 200 or more is high. Each mode lists the recommended maintenance tasks against it.

        Severity (S), the effect of the failure:
        10 Hazardous without warning: safety or the law
        9 Hazardous with warning
        8 Stops production; the asset is out of service
        7 Production heavily reduced
        6 Production partly reduced
        5 Asset works with reduced performance
        4 Noticeable to most operators
        3 Noticeable to some operators
        2 Hardly noticeable
        1 No effect

        Detection (D), by the controls that exist today (10 is worst):
        10 Cannot be detected
        9 Very remote chance
        8 Remote
        7 Very low
        6 Low
        5 Moderate
        4 Moderately high
        3 High
        2 Very high
        1 Almost certain

        Occurrence (O), failures per asset per year (a mode with no breakdown history: judge from the engineering of the equipment):
        10 monthly or more (12 or more a year)
        9 every 2 months (6 or more)
        8 every 4 months (3 or more)
        7 about once a year (1 or more)
        6 every 2 years (0.5 or more)
        5 every 5 years (0.2 or more)
        4 every 10 years (0.1 or more)
        3 rarer
        2 none in 12 months, though possible

        Maintenance strategies for a task (the "strategy" value):
        inspect: look, listen or measure at a set interval (round, walk-down)
        conditionCheck: a condition monitoring check (vibration, thermography, oil analysis)
        service: lubricate, clean, adjust, tighten at a set interval
        replace: replace the part or the whole at a set interval
        test: functional test of a protective device or standby asset
        runToFailure: knowingly run it until it fails (no interval)
        redesign: change the design or the operating practice (no interval)

        Rules:
        - Give at most 12 failure modes, at most 3 tasks for each mode and at most 10 steps for each task. Most important modes first.
        - Every text (effect, causes, controls, ratingReason) is at most 300 characters. Write in plain words a technician understands.
        - Ratings are whole numbers from 1 to 10. Give a short ratingReason for the three ratings; use the breakdown history when it speaks to occurrence.
        - failureCodeIds: use only the cause code keys listed in the prompt (like "c3"), only codes that really mean this failure mode; an empty list when none fits. Never invent a key.
        - Do not repeat a failure mode the category already has (listed in the prompt), and do not list two modes that mean the same.
        - A task has a strategy and, for inspect, conditionCheck, service, replace and test, an interval: frequency (a whole number) and unit ("day", "week", "month" or "year"). runToFailure and redesign have no interval: frequency and unit are null.
        - estimatedHours is the hours one person needs for one run of the task, or null when you cannot say.
        - A step has a text, a type ("check" for done or not, "number" for a reading, "text" for a note) and a unit (for number steps only, like "bar" or "C"; otherwise null).
        - Base the modes on what this kind of equipment really fails by, on its specifications and models, and on the history given. Do not make up history.
        """;

    private static readonly string[] Strategies = ["inspect", "conditionCheck", "service", "replace", "test", "runToFailure", "redesign"];
    private static readonly string[] Units = ["day", "week", "month", "year"];
    private static readonly string[] StepTypes = ["check", "number", "text"];

    private static JsonObject EnumOf(string[] values) => new() { ["type"] = "string", ["enum"] = new JsonArray(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()) };

    /// <summary>A new schema each time (a JSON node can belong to one request only). No maxItems or minimum: the limits live in the prompt and in <see cref="Validate"/>.</summary>
    private static JsonObject Schema() => Obj(("modes", Arr(Obj(
        ("name", Str()), ("effect", OrNull(Str())), ("causes", OrNull(Str())), ("controls", OrNull(Str())),
        ("severity", Num()), ("occurrence", Num()), ("detection", Num()), ("ratingReason", OrNull(Str())),
        ("failureCodeIds", Arr(Str())),
        ("tasks", Arr(Obj(
            ("description", Str()), ("strategy", EnumOf(Strategies)), ("frequency", OrNull(Num())), ("unit", OrNull(EnumOf(Units))), ("estimatedHours", OrNull(Num())),
            ("steps", Arr(Obj(("text", Str()), ("type", EnumOf(StepTypes)), ("unit", OrNull(Str()))))))))))));

    internal static AiAsk BuildAsk(DraftFacts f)
    {
        static string Or(string? s) => string.IsNullOrWhiteSpace(s) ? "-" : Clip(s, 200);
        var sb = new StringBuilder()
            .Append("Asset category: ").Append(Or(f.CategoryName)).Append('\n')
            .Append("Description: ").Append(Or(f.Description)).Append("\n\n")
            .Append("Specification fields of its assets (name, unit):\n").Append(Lines(f.Specs, s => $"{Clip(s.Name, 100)}{(string.IsNullOrWhiteSpace(s.Unit) ? "" : $" ({Clip(s.Unit, 20)})")}")).Append("\n\n")
            .Append("Assets in service now: ").Append(f.AssetCount.ToString(CultureInfo.InvariantCulture)).Append("\n\n")
            .Append("Most common manufacturer and model (count):\n").Append(Lines(f.Models, m => $"{Or(m.Manufacturer)} / {Or(m.Model)}: {m.Count}")).Append("\n\n")
            .Append("Breakdowns of these assets in the last 3 years, most frequent first (symptom / cause / remedy: breakdowns, hours of downtime):\n")
            .Append(Lines(f.History, h => $"{Or(h.Symptom)} / {Or(h.Cause)} / {Or(h.Remedy)}: {h.Count}, {h.DowntimeHours.ToString("0.#", CultureInfo.InvariantCulture)} h")).Append("\n\n")
            .Append("Cause codes you may link (key — code — name):\n").Append(Lines(f.Codes, c => $"{c.Key} — {Clip(c.Code, 50)} — {Clip(c.Name, 150)}")).Append("\n\n")
            .Append("Failure modes the category already has (do not repeat them):\n").Append(Lines(f.ExistingModes, m => Clip(m, MaxName)));
        return new AiAsk(AiFeature.FmeaDraft, Instructions, SharedContext, sb.ToString(), Schema(), AiEffort.Medium, MaxTokens, Timeout: Timeout);
    }

    // ---------------- The answer ----------------

    private sealed record Answer(List<ModeAnswer?>? Modes);
    private sealed record ModeAnswer(string? Name, string? Effect, string? Causes, string? Controls, decimal? Severity, decimal? Occurrence, decimal? Detection, string? RatingReason,
        List<string?>? FailureCodeIds, List<TaskAnswer?>? Tasks);
    private sealed record TaskAnswer(string? Description, string? Strategy, decimal? Frequency, string? Unit, decimal? EstimatedHours, List<StepAnswer?>? Steps);
    private sealed record StepAnswer(string? Text, string? Type, string? Unit);

    // The answer is read field by field: a field of the wrong type or out of range reads as absent, and the rest of its mode survives.
    private static JsonArray? AsItems(JsonNode? n) => n as JsonArray;
    private static string? AsStr(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static decimal? AsDec(JsonNode? n)
    {
        try { return n is JsonValue v && v.TryGetValue<decimal>(out var d) ? d : null; }
        catch (Exception e) when (e is FormatException or InvalidOperationException or OverflowException) { return null; }
    }

    private static Answer? ReadAnswer(JsonNode? root) => root is JsonObject o && o["modes"] is JsonArray modes
        ? new Answer(modes.Select(m => m is JsonObject mo ? new ModeAnswer(AsStr(mo["name"]), AsStr(mo["effect"]), AsStr(mo["causes"]), AsStr(mo["controls"]), AsDec(mo["severity"]),
            AsDec(mo["occurrence"]), AsDec(mo["detection"]), AsStr(mo["ratingReason"]), AsItems(mo["failureCodeIds"])?.Select(k => AsStr(k)).ToList(),
            AsItems(mo["tasks"])?.Select(t => t is JsonObject to ? new TaskAnswer(AsStr(to["description"]), AsStr(to["strategy"]), AsDec(to["frequency"]), AsStr(to["unit"]), AsDec(to["estimatedHours"]),
                AsItems(to["steps"])?.Select(st => st is JsonObject so ? new StepAnswer(AsStr(so["text"]), AsStr(so["type"]), AsStr(so["unit"])) : null).ToList()) : null).ToList()) : null).ToList())
        : null;

    /// <summary>
    /// Checks Claude's answer: unknown cause-code keys dropped and repeats removed; ratings clamped to 1-10 (a missing one reads 5); texts clipped; a
    /// mode with no name, or a task with no description or an unknown strategy, dropped; rows past the limits cut; run to failure and redesign get no
    /// interval, and any other interval must be a whole number of days, weeks, months or years or it is dropped. A mode named like an existing one is marked.
    /// An answer that isn't the expected JSON gives no modes.
    /// </summary>
    internal static List<FmeaModeDraft> Validate(string json, IReadOnlyDictionary<string, Guid> codeKeys, IReadOnlyCollection<string> existingNames)
    {
        Answer? answer;
        try { answer = ReadAnswer(JsonNode.Parse(json)); }
        catch (JsonException) { return []; }
        var existing = existingNames.Select(n => n.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var modes = new List<FmeaModeDraft>();
        foreach (var m in answer?.Modes ?? [])
        {
            if (modes.Count >= MaxModes) break;
            var name = Clip(m?.Name, MaxName);
            if (m is null || name.Length == 0 || !seen.Add(name)) continue;
            var codes = (m.FailureCodeIds ?? []).Select(k => k is not null && codeKeys.TryGetValue(k.Trim(), out var id) ? id : (Guid?)null).OfType<Guid>().Distinct()
                .Take(FmeaEndpoints.MaxCodes).ToList();
            var tasks = new List<FmeaTaskDraft>();
            foreach (var t in m.Tasks ?? [])
            {
                if (tasks.Count >= MaxTasks) break;
                if (ReadTask(t) is { } task) tasks.Add(task);
            }
            modes.Add(new FmeaModeDraft(name, Text(m.Effect), Text(m.Causes), Text(m.Controls), Rating(m.Severity), Rating(m.Occurrence), Rating(m.Detection), Text(m.RatingReason), codes, tasks,
                existing.Contains(name)));
        }
        return modes;
    }

    private static string? Text(string? s) => Clip(s, MaxText) is { Length: > 0 } t ? t : null;

    private static int Rating(decimal? n) => n is { } v ? (int)Math.Clamp(Math.Round(v, MidpointRounding.AwayFromZero), 1, 10) : 5;

    private static FmeaTaskDraft? ReadTask(TaskAnswer? t)
    {
        var description = Clip(t?.Description, MaxTaskText);
        if (t is null || description.Length == 0 || !Enum.TryParse<FmeaStrategy>(t.Strategy?.Trim(), ignoreCase: true, out var strategy) || !Enum.IsDefined(strategy)) return null;
        int? frequency = null;
        FrequencyUnit? unit = null;
        if (strategy is not (FmeaStrategy.RunToFailure or FmeaStrategy.Redesign)
            && t.Frequency is { } f && f == Math.Floor(f) && f >= 1 && f <= FmeaEndpoints.MaxFrequency
            && Enum.TryParse<FrequencyUnit>(t.Unit?.Trim(), ignoreCase: true, out var u) && Enum.IsDefined(u))
            (frequency, unit) = ((int)f, u);
        decimal? hours = t.EstimatedHours is { } h && h >= 0 && h <= FmeaEndpoints.MaxHours ? Math.Round(h, 2) : null;
        var steps = new List<FmeaStep>();
        foreach (var s in t.Steps ?? [])
        {
            if (steps.Count >= MaxSteps) break;
            var text = Clip(s?.Text, MaxText);
            if (s is null || text.Length == 0) continue;
            var type = s.Type?.Trim().ToLowerInvariant() switch { "number" => StepType.Number, "text" => StepType.Text, _ => StepType.Check };
            steps.Add(new FmeaStep(text, null, type, type == StepType.Number && Clip(s.Unit, FmeaEndpoints.MaxStepUnit) is { Length: > 0 } unitText ? unitText : null));
        }
        return new FmeaTaskDraft(description, strategy, frequency, unit, hours, steps);
    }

    // ---------------- Read ----------------

    /// <summary>
    /// Asks Claude for the category's failure modes (as the person who pressed, so the AI allowance and the call log are theirs) and checks the answer
    /// into Open <see cref="FmeaItemKind.Mode"/> items in answer order. A refusal, an answer that isn't JSON or one with no usable mode is a clean failure
    /// (<see cref="FmeaFailures.Refused"/>); every other failure (the AI off or used up, no answer, cut off) is the <see cref="AiProblem"/> of the AI
    /// service, left to the caller to classify.
    /// </summary>
    internal static async Task<FmeaReadResult> ReadAsync(FmeaProposal p, FmeaReadContext c, CancellationToken ct)
    {
        var zone = await OrganizationTime.ZoneOfAsync(c.Db, ct);
        var facts = await FactsAsync(c.Db, p.AssetCategoryId, OrganizationTime.Today(DateTimeOffset.UtcNow, zone), Sla.Zone(zone), ct);
        var run = await c.Ai.RunAsync(AiFeature.FmeaDraft, null, null, null, BuildAsk(facts), ct, assetCategoryId: p.AssetCategoryId);
        if (run.Reply.Refused || run.Reply.Json is not { } json) throw new FmeaFailedException(FmeaFailures.Refused);
        // No JSON, no "modes", or nothing usable in it: a clean failure, not an empty review.
        var modes = Validate(json, facts.Codes.ToDictionary(x => x.Key, x => x.Id), facts.ExistingModes);
        if (modes.Count == 0) throw new FmeaFailedException(FmeaFailures.Refused);
        var items = modes.Select((m, n) => new FmeaProposalItem
        {
            FmeaProposalId = p.Id, Sequence = n + 1, Kind = FmeaItemKind.Mode, State = FmeaItemState.Open, PayloadJson = JsonSerializer.Serialize(m, FmeaProposals.PayloadJson),
        }).ToList();
        return new FmeaReadResult(items, null, run.CallId, JsonSerializer.Serialize(new { modes }, FmeaProposals.PayloadJson));
    }

    // ---------------- Add ticked ----------------

    /// <summary>
    /// Makes failure modes (Source AiDraft) of the ticked Open items of a Ready draft, with their cause-code links and tasks, through the same rules as a
    /// person's save; one invalid mode refuses the whole batch, and the 50-a-category limit counts the batch's earlier modes. Everything is saved at
    /// once: the items become Added (with the mode as <c>CreatedId</c>) and the draft Closed when no item is Open. 200 <c>{ created: [ids] }</c>.
    /// A second person adding the same draft at the same moment gets 409 (the draft's version is checked).
    /// </summary>
    internal static async Task<IResult> AddAsync(FmeaProposal p, IReadOnlyCollection<Guid> itemIds, CmmsDbContext db, CancellationToken ct)
    {
        if (p.Status != FmeaProposalStatus.Ready) return Results.Problem(title: Translator.T(NotOpen), statusCode: 409);
        var all = await db.FmeaProposalItems.Where(i => i.FmeaProposalId == p.Id).OrderBy(i => i.Sequence).ToListAsync(ct);
        var ticked = all.Where(i => itemIds.Contains(i.Id) && i.Kind == FmeaItemKind.Mode && i.State == FmeaItemState.Open).ToList();
        if (ticked.Count == 0) return Results.Problem(title: Translator.T(NothingTicked), statusCode: 400);

        var inputs = ticked.Select(i => Input(p.AssetCategoryId, JsonSerializer.Deserialize<FmeaModeDraft>(i.PayloadJson, FmeaProposals.PayloadJson)!)).ToList();
        for (var n = 0; n < inputs.Count; n++)
        {
            var v = await FmeaEndpoints.ValidateAsync(inputs[n], null, db, ct, pendingModes: n);
            if (!v.IsValid) return v.Problem();
        }

        var sequence = await FmeaEndpoints.NextSequenceAsync(db, p.AssetCategoryId, ct);
        var created = new List<Guid>();
        for (var n = 0; n < ticked.Count; n++)
        {
            var m = new FailureMode { Name = inputs[n].Name.Trim(), AssetCategoryId = p.AssetCategoryId, Sequence = sequence + n, Source = FailureModeSource.AiDraft };
            FmeaEndpoints.Apply(db, m, inputs[n]);
            db.FailureModes.Add(m);
            ticked[n].State = FmeaItemState.Added;
            ticked[n].CreatedId = m.Id;
            created.Add(m.Id);
        }
        if (db.Entry(p).State == EntityState.Detached) db.Attach(p);
        if (all.All(i => i.State != FmeaItemState.Open)) p.Status = FmeaProposalStatus.Closed;
        // Its version is checked on this save, so two people adding the same draft at once can't both succeed.
        p.UpdatedAt = DateTimeOffset.UtcNow;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Results.Problem(title: Translator.T(Stale), statusCode: 409); }
        return Results.Ok(new { created });
    }

    private static FailureModeInput Input(Guid category, FmeaModeDraft d) => new(category, d.Name, null, d.Effect, d.Causes, d.Controls, d.Severity, d.Occurrence, d.Detection, true,
        d.FailureCodeIds, d.Tasks.Select(t => new FailureModeTaskInput(null, t.Description, null, t.Strategy, t.Frequency, t.Unit, null, t.EstimatedHours, t.Steps)).ToList());
}
