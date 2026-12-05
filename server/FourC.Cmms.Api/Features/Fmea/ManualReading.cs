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

/// <summary>What a failed reader is failed with, and whether the worker tries it again.</summary>
internal sealed record FmeaFailure(string Key, bool Retry);

/// <summary>One ticked template of "Add ticked" on a manual reading: its code and name (a person's edits), the failure mode to link it to, and whether its steps get page numbers.</summary>
internal sealed record ManualAddRow(Guid ItemId, string Code, string Name, Guid? FailureModeId, bool PageNumbers = true);

/// <summary>
/// The AI reading of an OEM manual (0.39.0): the upload rule for a category's PDFs, the ask, the check of the answer, how a failure is classified and
/// "Add ticked". Claude writes only proposal items; a person ticks the templates to add, and only then are work templates made.
/// </summary>
internal static class ManualReading
{
    public const long MaxSize = 20 * 1024 * 1024;
    public const int MaxPages = 600, MaxTemplates = 15, MaxSteps = 25, MaxTokens = 32000;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(600);
    public const string Refused = "The AI assistant couldn't help with this manual.";
    public const string TooLarge = "This manual is larger than 20 MB. Upload the maintenance chapter on its own.";
    public const string NotAPdf = "Only PDF manuals can be added to a category.";
    public const string NothingTicked = "Tick at least one template to add.";
    public const string NoMode = "Choose a failure mode of this category.";
    public const string TooManyModeTasks = "A failure mode can have at most 5 tasks.";

    private const int MaxName = 200, MaxQuote = 300, MaxStepText = 500, MaxTrade = 100, MaxExisting = 50, MaxModeTasks = 5;

    // ---------------- Upload ----------------

    /// <summary>
    /// Why a file can't be added to a category, or null when it can: over 20 MB (checked before the general 25 MB rule, so a 30 MB manual gets this text),
    /// or not a PDF (by its type and by its first five bytes, <c>%PDF-</c>). The upload throws a <c>DomainException</c> with the text.
    /// </summary>
    internal static async Task<string?> RefusalAsync(IFormFile file, CancellationToken ct)
    {
        if (file.Length > MaxSize) return TooLarge;
        if (AttachmentEndpoints.ContentTypeOf(Path.GetFileName(file.FileName), file.ContentType) != "application/pdf") return NotAPdf;
        var head = new byte[5];
        await using var s = file.OpenReadStream();
        var read = 0;
        while (read < head.Length)
        {
            var n = await s.ReadAsync(head.AsMemory(read), ct);
            if (n == 0) break;
            read += n;
        }
        return read == head.Length && head.AsSpan().SequenceEqual("%PDF-"u8) ? null : NotAPdf;
    }

    // ---------------- The ask ----------------

    private const string Instructions =
        "You are a maintenance planner helping a maintenance team in Egypt turn an OEM manual into work templates. The manual is attached as a PDF. " +
        "Answer only with the requested JSON. Write in English.";

    private const string SharedContext = """
        What you are asked: read the attached manual and propose the maintenance work it prescribes as work templates. A work template is a reusable checklist: a name, how often it is done, and its steps.

        Rules:
        - Propose only maintenance work the manual prescribes: inspections, lubrication, cleaning, adjustments, replacements and tests, with the intervals the manual gives. Do not propose anything that is not in the manual. Do not guess an interval the manual does not give: use null.
        - One template for each interval and kind of work (for example "Weekly inspection" and "Annual bearing replacement" are two templates).
        - List the steps of a template in the manual's order. Each step is a short instruction a technician can follow.
        - Give at most 15 templates, and at most 25 steps for each template. The most important templates first.
        - page is the page's position in the PDF file, counting the first page of the file as 1. It is not the number printed on the page. Give the page where the template's work is described, and for each step the page where that step is. Use null when you are not sure of a page.
        - pageCount is the number of pages of the PDF file.
        - quote is a short quote from the manual (at most 300 characters) from that page, for each template, so a person can find it.
        - frequency is a whole number and unit is "day", "week", "month" or "year": the interval the manual gives. Both null when the manual gives none.
        - trade is the kind of craft that does the work (for example "Mechanical", "Electrical", "Lubrication"), or null.
        - estimatedHours is the hours one person needs for one run of the template, or null when the manual does not say.
        - A step has a text, a type ("check" for done or not, "number" for a reading, "text" for a note) and a unit (for number steps only, like "bar" or "C"; otherwise null).
        - Write everything in English, translating from the manual's language when it is not English.
        """;

    private static readonly string[] Units = ["day", "week", "month", "year"];
    private static readonly string[] StepTypes = ["check", "number", "text"];

    private static JsonObject EnumOf(string[] values) => new() { ["type"] = "string", ["enum"] = new JsonArray(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()) };

    /// <summary>A new schema each time (a JSON node can belong to one request only). No maxItems or minimum: the limits live in the prompt and in <see cref="Validate"/>.</summary>
    private static JsonObject Schema() => Obj(("pageCount", Num()), ("templates", Arr(Obj(
        ("name", Str()), ("frequency", OrNull(Num())), ("unit", OrNull(EnumOf(Units))), ("trade", OrNull(Str())), ("estimatedHours", OrNull(Num())), ("page", OrNull(Num())), ("quote", OrNull(Str())),
        ("steps", Arr(Obj(("text", Str()), ("type", EnumOf(StepTypes)), ("unit", OrNull(Str())), ("page", OrNull(Num())))))))));

    internal static AiAsk BuildAsk(string categoryName, IReadOnlyList<string> existingTemplates, byte[] pdf)
    {
        var prompt = new StringBuilder()
            .Append("Asset category: ").Append(string.IsNullOrWhiteSpace(categoryName) ? "-" : Clip(categoryName, 200)).Append("\n\n")
            .Append("Work templates this category already has (do not propose the same work again):\n").Append(Lines(existingTemplates, n => Clip(n, MaxName))).ToString();
        return new AiAsk(AiFeature.ManualReading, Instructions, SharedContext, prompt, Schema(), AiEffort.Medium, MaxTokens, Documents: [new AiDocument(pdf, "application/pdf")], Timeout: Timeout);
    }

    // ---------------- The answer ----------------

    // The answer is read field by field: a field of the wrong type or out of range reads as absent, and the rest of its template survives.
    private static string? AsStr(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static decimal? AsDec(JsonNode? n)
    {
        try { return n is JsonValue v && v.TryGetValue<decimal>(out var d) ? d : null; }
        catch (Exception e) when (e is FormatException or InvalidOperationException or OverflowException) { return null; }
    }

    private static int? AsWhole(JsonNode? n, int min, int max) => AsDec(n) is { } d && d == Math.Floor(d) && d >= min && d <= max ? (int)d : null;

    /// <summary>A page counts only inside the document: 1 to the page count. Without a trusted page count no page is known.</summary>
    private static int? PageOf(JsonNode? n, int? pageCount) => pageCount is { } count ? AsWhole(n, 1, count) : null;

    /// <summary>
    /// Checks Claude's answer: a page count outside 1-600 is none, and then every page is unknown (as is any page outside 1..page count or missing); a step
    /// type outside check, number and text is a check; names, quotes and step texts clipped; a template with no name is dropped; a frequency below 1 or an
    /// unknown unit is dropped; templates and steps past the limits cut. A field of the wrong type is absent for that field only. An answer that isn't
    /// an object with a <c>templates</c> array gives no templates.
    /// </summary>
    internal static (int? PageCount, List<ManualTemplateDraft> Templates) Validate(string json)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException) { return (null, []); }
        if (root is not JsonObject o || o["templates"] is not JsonArray list) return (null, []);

        var pageCount = AsWhole(o["pageCount"], 1, MaxPages);
        var templates = new List<ManualTemplateDraft>();
        foreach (var node in list)
        {
            if (templates.Count >= MaxTemplates) break;
            if (node is not JsonObject t) continue;
            var name = Clip(AsStr(t["name"]), MaxName);
            if (name.Length == 0) continue;
            var steps = new List<ManualStepDraft>();
            if (t["steps"] is JsonArray stepNodes)
                foreach (var sn in stepNodes)
                {
                    if (steps.Count >= MaxSteps) break;
                    if (sn is not JsonObject so) continue;
                    var text = Clip(AsStr(so["text"]), MaxStepText);
                    if (text.Length == 0) continue;
                    var type = AsStr(so["type"])?.Trim().ToLowerInvariant() switch { "number" => StepType.Number, "text" => StepType.Text, _ => StepType.Check };
                    steps.Add(new ManualStepDraft(text, type, type == StepType.Number && Clip(AsStr(so["unit"]), FmeaEndpoints.MaxStepUnit) is { Length: > 0 } unit ? unit : null, PageOf(so["page"], pageCount)));
                }
            var hours = AsDec(t["estimatedHours"]) is { } h && h >= 0 && h <= FmeaEndpoints.MaxHours ? Math.Round(h, 2) : (decimal?)null;
            templates.Add(new ManualTemplateDraft(name, AsWhole(t["frequency"], 1, FmeaEndpoints.MaxFrequency), UnitOf(AsStr(t["unit"])),
                Clip(AsStr(t["trade"]), MaxTrade) is { Length: > 0 } trade ? trade : null, hours, PageOf(t["page"], pageCount),
                Clip(AsStr(t["quote"]), MaxQuote) is { Length: > 0 } quote ? quote : null, steps));
        }
        return (pageCount, templates);
    }

    private static FrequencyUnit? UnitOf(string? s) => s?.Trim().ToLowerInvariant() switch
    {
        "day" => FrequencyUnit.Day, "week" => FrequencyUnit.Week, "month" => FrequencyUnit.Month, "year" => FrequencyUnit.Year, _ => null,
    };

    // ---------------- Failures ----------------

    /// <summary>
    /// How a failed reader is failed. A clean failure, a cut-off answer, an allowance used up, the AI off or not set up, and a request the API refuses
    /// for good are never tried again; everything else (a time-out, a 5xx, an overload, the AI service unreachable) is tried again by the worker's waits.
    /// </summary>
    internal static FmeaFailure Classify(Exception e, FmeaProposalKind kind)
    {
        if (e is FmeaFailedException failed) return new FmeaFailure(failed.Key, false);
        if (e is not AiProblem p) return new FmeaFailure(FmeaFailures.NoAnswer, true);
        if (p.CutOff) return new FmeaFailure(FmeaFailures.CutOff, false);
        if (p.Status == StatusCodes.Status429TooManyRequests) return new FmeaFailure(FmeaFailures.UsedUp, false);
        if (p.Status == StatusCodes.Status409Conflict)
            return new FmeaFailure(p.Message == AiService.NotSetUp ? FmeaFailures.NotSetUp : FmeaFailures.Off, false);
        if (p.RequestRefused)
        {
            if (kind != FmeaProposalKind.Manual) return new FmeaFailure(FmeaFailures.NoAnswer, false);
            var message = (p.ApiMessage ?? "").ToLowerInvariant();
            var tooLong = p.ApiStatus == 413
                || (p.ApiStatus == 400 && (message.Contains("too long") || message.Contains("too many pages") || (message.Contains("pages") && message.Contains("maximum"))));
            return new FmeaFailure(tooLong ? FmeaFailures.TooLong : FmeaFailures.Unreadable, false);
        }
        return new FmeaFailure(FmeaFailures.NoAnswer, true);
    }

    // ---------------- Read ----------------

    /// <summary>
    /// Reads the proposal's manual (an attachment on the category) and asks Claude for work templates (as the person who pressed, so the manual allowance and
    /// the call log are theirs), checked into Open <see cref="FmeaItemKind.Template"/> items in answer order. A manual that is gone is
    /// <see cref="FmeaFailures.FileMissing"/>, one over 20 MB <see cref="FmeaFailures.TooLong"/>; a refusal, an answer that isn't JSON or one with no
    /// usable template is <see cref="FmeaFailures.Refused"/>; every other failure is the <see cref="AiProblem"/> of the AI service, left to the caller to
    /// classify.
    /// </summary>
    internal static async Task<FmeaReadResult> ReadAsync(FmeaProposal p, FmeaReadContext c, CancellationToken ct)
    {
        // The proposal names its manual: a category can hold several PDFs.
        var attachment = p.AttachmentId is { } id
            ? await c.Db.Attachments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.EntityType == "AssetCategory" && a.EntityId == p.AssetCategoryId, ct)
            : null;
        if (attachment is null) throw new FmeaFailedException(FmeaFailures.FileMissing);
        if (attachment.Size > MaxSize) throw new FmeaFailedException(FmeaFailures.TooLong);
        var pdf = await ReadFileAsync(c, attachment.StorageKey, ct);

        // A category deleted while its reading waited (soft deletes included, by the filter) is a clean failure, not an error.
        var category = await c.Db.AssetCategories.AsNoTracking().Where(k => k.Id == p.AssetCategoryId).Select(k => k.Name).FirstOrDefaultAsync(ct)
            ?? throw new FmeaFailedException(FmeaFailures.Refused);
        var run = await c.Ai.RunAsync(AiFeature.ManualReading, null, null, null, BuildAsk(category, await ExistingTemplatesAsync(c.Db, p.AssetCategoryId, ct), pdf), ct, assetCategoryId: p.AssetCategoryId);
        if (run.Reply.Refused || run.Reply.Json is not { } json) throw new FmeaFailedException(FmeaFailures.Refused);
        // No JSON, no "templates", or nothing usable in it: a clean failure, not an empty review.
        var (pageCount, templates) = Validate(json);
        if (templates.Count == 0) throw new FmeaFailedException(FmeaFailures.Refused);
        var items = templates.Select((t, n) => new FmeaProposalItem
        {
            FmeaProposalId = p.Id, Sequence = n + 1, Kind = FmeaItemKind.Template, State = FmeaItemState.Open, PayloadJson = JsonSerializer.Serialize(t, FmeaProposals.PayloadJson),
        }).ToList();
        return new FmeaReadResult(items, pageCount, run.CallId, JsonSerializer.Serialize(new { pageCount, templates }, FmeaProposals.PayloadJson));
    }

    /// <summary>The file's bytes; a missing file is <see cref="FmeaFailures.FileMissing"/>, and one over 20 MB (whatever the record says) is <see cref="FmeaFailures.TooLong"/>.</summary>
    private static async Task<byte[]> ReadFileAsync(FmeaReadContext c, string key, CancellationToken ct)
    {
        await using var stream = await c.Files.OpenReadAsync(key, ct) ?? throw new FmeaFailedException(FmeaFailures.FileMissing);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int n;
        while ((n = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + n > MaxSize) throw new FmeaFailedException(FmeaFailures.TooLong);
            buffer.Write(chunk, 0, n);
        }
        return buffer.ToArray();
    }

    /// <summary>The names of the templates the category already uses: those its failure modes' tasks became and its category checklists.</summary>
    private static async Task<List<string>> ExistingTemplatesAsync(CmmsDbContext db, Guid categoryId, CancellationToken ct)
    {
        var fromModes = db.FailureModeTasks.Where(t => t.PmTaskId != null && db.FailureModes.Any(m => m.Id == t.FailureModeId && m.AssetCategoryId == categoryId)).Select(t => t.PmTaskId!.Value);
        var fromChecklists = db.AssetChecklists.Where(l => l.AssetCategoryId == categoryId).Select(l => l.PmTaskId);
        return await db.PmTasks.AsNoTracking().Where(t => fromModes.Contains(t.Id) || fromChecklists.Contains(t.Id)).OrderBy(t => t.Name).Select(t => t.Name).Distinct().Take(MaxExisting).ToListAsync(ct);
    }

    // ---------------- Add ticked ----------------

    /// <summary>
    /// Makes work templates of the ticked Open items of a Ready reading, through the same rules as a person's save (<c>ValidateTaskAsync</c> and
    /// <c>CreateTask</c>); one invalid row refuses the whole batch, and so do two rows with one code. A row may link its template to a failure mode of the
    /// category (a Service task with the template's interval; a mode holds 5 tasks at most, counting the batch's earlier rows). Everything is saved at once:
    /// the items become Added (with the template as <c>CreatedId</c>) and the reading Closed when no item is Open. 200 <c>{ created: [ids] }</c>. A second
    /// person adding the same reading at the same moment gets 409 (the reading's version is checked).
    /// </summary>
    internal static async Task<IResult> AddAsync(FmeaProposal p, IReadOnlyList<ManualAddRow> rows, CmmsDbContext db, CancellationToken ct)
    {
        if (p.Status != FmeaProposalStatus.Ready) return Results.Problem(title: Translator.T(FmeaProposalEndpoints.AlreadyHandled), statusCode: 409);
        var all = await db.FmeaProposalItems.Where(i => i.FmeaProposalId == p.Id).OrderBy(i => i.Sequence).ToListAsync(ct);
        var open = all.Where(i => i.Kind == FmeaItemKind.Template && i.State == FmeaItemState.Open).ToDictionary(i => i.Id);
        var picked = new List<(FmeaProposalItem Item, ManualAddRow Row, ManualTemplateDraft Draft)>();
        foreach (var r in rows)
            if (open.Remove(r.ItemId, out var item)) picked.Add((item, r, JsonSerializer.Deserialize<ManualTemplateDraft>(item.PayloadJson, FmeaProposals.PayloadJson)!));
        if (picked.Count == 0) return Results.Problem(title: Translator.T(NothingTicked), statusCode: 400);

        if (picked.GroupBy(x => (x.Row.Code ?? "").Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Key.Length > 0 && g.Count() > 1) is { } twice)
            return Refuse("code", $"Two templates have the code {twice.Key}.");

        var fileName = p.AttachmentId is { } aid ? await db.Attachments.AsNoTracking().Where(a => a.Id == aid).Select(a => a.FileName).FirstOrDefaultAsync(ct) : null;
        var trades = await db.Trades.AsNoTracking().OrderByDescending(t => t.IsActive).ThenBy(t => t.Code).Select(t => new { t.Id, t.Code, t.Name }).ToListAsync(ct);
        var inputs = picked.Select(x => Input(x.Row, x.Draft, fileName, trades.FirstOrDefault(t => Same(t.Code, x.Draft.Trade) || Same(t.Name, x.Draft.Trade))?.Id)).ToList();
        foreach (var input in inputs)
        {
            var v = await PmEndpoints.ValidateTaskAsync(input, null, db, ct);
            if (!v.IsValid) return v.Problem();
        }

        // The failure modes to link to: of this category, and holding no more than 5 tasks counting the batch's earlier rows.
        var modeIds = picked.Select(x => x.Row.FailureModeId).OfType<Guid>().Distinct().ToList();
        var next = new Dictionary<Guid, (int Count, int Sequence)>();
        if (modeIds.Count > 0)
        {
            var valid = await db.FailureModes.Where(m => modeIds.Contains(m.Id) && m.AssetCategoryId == p.AssetCategoryId).Select(m => m.Id).ToListAsync(ct);
            if (valid.Count != modeIds.Count) return Refuse("failureModeId", NoMode);
            var stored = await db.FailureModeTasks.Where(t => modeIds.Contains(t.FailureModeId)).GroupBy(t => t.FailureModeId)
                .Select(g => new { Id = g.Key, Count = g.Count(), Sequence = g.Max(t => t.Sequence) }).ToListAsync(ct);
            foreach (var id in modeIds) next[id] = stored.FirstOrDefault(s => s.Id == id) is { } s ? (s.Count, s.Sequence) : (0, 0);
            foreach (var g in picked.Where(x => x.Row.FailureModeId is not null).GroupBy(x => x.Row.FailureModeId!.Value))
                if (next[g.Key].Count + g.Count() > MaxModeTasks) return Refuse("failureModeId", TooManyModeTasks);
        }

        var created = new List<Guid>();
        for (var n = 0; n < picked.Count; n++)
        {
            var (item, row, draft) = picked[n];
            var template = PmEndpoints.CreateTask(db, inputs[n]);
            if (row.FailureModeId is { } mode)
            {
                var (count, sequence) = next[mode];
                next[mode] = (count + 1, sequence + 1);
                var interval = draft.Frequency is not null && draft.Unit is not null;
                db.FailureModeTasks.Add(new FailureModeTask
                {
                    FailureModeId = mode, Sequence = sequence + 1, Description = template.Name, Strategy = FmeaStrategy.Service,
                    Frequency = interval ? draft.Frequency : null, Unit = interval ? draft.Unit : null, PmTaskId = template.Id,
                });
            }
            item.State = FmeaItemState.Added;
            item.CreatedId = template.Id;
            created.Add(template.Id);
        }
        if (db.Entry(p).State == EntityState.Detached) db.Attach(p);
        if (all.All(i => i.State != FmeaItemState.Open)) p.Status = FmeaProposalStatus.Closed;
        // Its version is checked on this save, so two people adding the same reading at once can't both succeed.
        p.UpdatedAt = DateTimeOffset.UtcNow;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Results.Problem(title: Translator.T(FmeaProposalEndpoints.Changed), statusCode: 409); }
        return Results.Ok(new { created });
    }

    private static bool Same(string a, string? b) => b is not null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>A 400 with one error (a refusal of the whole batch).</summary>
    private static IResult Refuse(string field, string message)
    {
        var v = new Validator();
        v.Add(field, message);
        return v.Problem();
    }

    private static PmEndpoints.TaskInput Input(ManualAddRow row, ManualTemplateDraft d, string? fileName, Guid? tradeId)
    {
        var pages = d.Steps.Select(s => s.Page).Append(d.Page).OfType<int>().Distinct().Order().ToList();
        var source = fileName is null ? "From the manual" : $"From the manual “{fileName}”";
        var description = pages.Count == 0 ? $"{source}." : $"{source}, pages {string.Join(", ", pages.Select(n => n.ToString(CultureInfo.InvariantCulture)))}.";
        var steps = d.Steps.Select(s => new PmEndpoints.StepInput(
            row.PageNumbers && s.Page is { } page ? $"{s.Text} (p. {page.ToString(CultureInfo.InvariantCulture)})" : s.Text, s.Type, s.Type == StepType.Number ? s.Unit : null)).ToList();
        return new PmEndpoints.TaskInput(row.Code ?? "", row.Name ?? "", description, tradeId, d.EstimatedHours, null, null, StepDetails: steps, WorkType: WorkType.Preventive);
    }
}
