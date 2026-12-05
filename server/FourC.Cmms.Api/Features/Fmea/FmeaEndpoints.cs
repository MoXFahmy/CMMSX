using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Pm;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Fmea;

/// <summary>One category on the FMEA's first screen: how many active failure modes it has, the worst RPN, and how many tasks became templates.</summary>
public sealed record FmeaCategoryRow(Guid Id, string Code, string Name, int Modes, int? HighestRpn, RpnBand? HighestBand, int High, int Severe, int TasksAdopted, int Tasks);

/// <summary>One failure mode of a category's list. <c>Codes</c> counts linked cause codes, <c>Breakdowns</c> the last 12 months' breakdowns on them (organization-wide).</summary>
public sealed record FailureModeRow(Guid Id, int Sequence, string Name, string? NameAr, int Severity, int Occurrence, int Detection, int Rpn, RpnBand Band, bool Severe,
    int Codes, int Breakdowns, int TasksAdopted, int Tasks, bool IsActive);

public sealed record FmeaListResponse(Guid CategoryId, string CategoryCode, string CategoryName, List<FailureModeRow> Rows);

/// <summary>A linked cause code; an inactive or deleted one is shown with <c>IsActive</c> false (the link stays).</summary>
public sealed record FailureModeCodeView(Guid Id, string Code, string Name, bool IsActive);

/// <summary>The work template a task became or was linked to. Null on the task when it has none or the template was deleted.</summary>
public sealed record FmeaTemplateLink(Guid Id, string Code, string Name);

public sealed record FailureModeTaskView(Guid Id, int Sequence, string Description, string? DescriptionAr, FmeaStrategy Strategy, int? Frequency, FrequencyUnit? Unit, Guid? TradeId,
    decimal? EstimatedHours, List<FmeaStep> Steps, FmeaTemplateLink? Template);

public sealed record FailureModeDetail(Guid Id, Guid AssetCategoryId, int Sequence, string Name, string? NameAr, string? Effect, string? Causes, string? Controls, int Severity, int Occurrence,
    int Detection, int Rpn, RpnBand Band, bool Severe, bool IsActive, FailureModeSource Source, List<FailureModeCodeView> Codes, List<FailureModeTaskView> Tasks, FmeaHistoryView History,
    string RowVersion);

/// <summary><c>FailureCodeIds</c> and <c>Tasks</c> replace what the mode had (left out = none). A saved mode's category does not change.</summary>
public sealed record FailureModeInput(Guid AssetCategoryId, string Name, string? NameAr, string? Effect, string? Causes, string? Controls, int Severity, int Occurrence, int Detection,
    bool IsActive = true, List<Guid>? FailureCodeIds = null, List<FailureModeTaskInput>? Tasks = null, string? RowVersion = null);

/// <summary>A task of a mode's input; <c>Id</c> of a saved task keeps its row (and the template it became); a task not sent back is removed.</summary>
public sealed record FailureModeTaskInput(Guid? Id, string Description, string? DescriptionAr, FmeaStrategy Strategy, int? Frequency, FrequencyUnit? Unit, Guid? TradeId,
    decimal? EstimatedHours, List<FmeaStep>? Steps);

public sealed record LinkedModesRow(Guid FailureCodeId, List<string> Modes);

/// <summary>
/// Failure modes and maintenance strategies (0.39.0): the categories with their FMEA state, a category's modes, one mode with its cause codes, tasks and
/// 12-month history, and the saves. Failure modes are organization-wide: no site filter; only the history counts lift it (see <see cref="FmeaHistory"/>).
/// </summary>
public static class FmeaEndpoints
{
    public const int MaxModes = 50, MaxCodes = 20, MaxTasks = 5, MaxSteps = 30, MaxName = 200, MaxText = 1000, MaxDescription = 500, MaxFrequency = 1000, MaxStepUnit = 20;
    /// <summary>The largest estimate the decimal(9,2) column holds.</summary>
    public const decimal MaxHours = 9_999_999.99m;
    internal const string Stale = "This failure mode was changed by someone else. Reload it.";

    public static void Map(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/failure-modes").WithTags("Failure modes");

        g.MapGet("/categories", (string? search, string? sort, CmmsDbContext db, CancellationToken ct) => CategoriesAsync(db, search, sort, ct))
            .RequirePermission(Permissions.AssetsView);

        g.MapGet("/", async (Guid? categoryId, string? band, bool? inactive, CmmsDbContext db, CancellationToken ct) =>
        {
            if (categoryId is not { } category) return Results.Problem(title: Translator.T("Choose a category."), statusCode: 400);
            var range = Range(band);
            if (band.Clean() is not null && range is null) return Results.Problem(title: Translator.T(HealthList.BandMessage), statusCode: 400);
            var header = await db.AssetCategories.AsNoTracking().Where(c => c.Id == category).Select(c => new { c.Code, c.Name, c.NameAr }).FirstOrDefaultAsync(ct);
            if (header is null) return Results.NotFound();
            var modes = db.FailureModes.AsNoTracking().Where(m => m.AssetCategoryId == category);
            if (inactive != true) modes = modes.Where(m => m.IsActive);
            if (range is var (low, high)) modes = modes.Where(m => m.Rpn >= low && m.Rpn <= high);
            var rows = await modes.OrderByDescending(m => m.Rpn).ThenBy(m => m.Name).Select(m => new
            {
                m.Id, m.Sequence, m.Name, m.NameAr, m.Severity, m.Occurrence, m.Detection, m.Rpn, m.IsActive,
                Codes = m.Codes.Count, Tasks = m.Tasks.Count, Adopted = m.Tasks.Count(t => t.PmTaskId != null && db.PmTasks.Any(p => p.Id == t.PmTaskId)),
            }).ToListAsync(ct);
            var (from, to, _) = await FmeaHistory.WindowAsync(db, ct);
            var breakdowns = await FmeaHistory.BreakdownsByModeAsync(db, rows.Select(r => r.Id).ToList(), from, to, ct);
            return Results.Ok(new FmeaListResponse(category, header.Code, Bilingual.Pick(header.Name, header.NameAr), rows.Select(r => new FailureModeRow(r.Id, r.Sequence, r.Name, r.NameAr,
                r.Severity, r.Occurrence, r.Detection, r.Rpn, FmeaMath.Band(r.Rpn), FmeaMath.Severe(r.Severity), r.Codes, breakdowns.GetValueOrDefault(r.Id), r.Adopted, r.Tasks, r.IsActive)).ToList()));
        }).RequirePermission(Permissions.AssetsView);

        // The editor's history line while the cause codes are being changed.
        g.MapGet("/history", async (Guid? categoryId, string? codeIds, CmmsDbContext db, CancellationToken ct) =>
        {
            if (categoryId is not { } category) return Results.Problem(title: Translator.T("Choose a category."), statusCode: 400);
            if (!await db.AssetCategories.AnyAsync(c => c.Id == category, ct)) return Results.NotFound();
            var codes = (codeIds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(c => Guid.TryParse(c, out var id) ? id : (Guid?)null)
                .OfType<Guid>().Take(MaxCodes * 5).ToList();
            return Results.Ok(await FmeaHistory.HistoryAsync(db, category, codes, ct));
        }).RequirePermission(Permissions.AssetsView);

        g.MapGet("/{id:guid}", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
            await DetailAsync(db, id, ct) is { } detail ? Results.Ok(detail) : Results.NotFound()).RequirePermission(Permissions.AssetsView);

        g.MapPost("/", async (FailureModeInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var v = await ValidateAsync(input, null, db, ct);
            if (!v.IsValid) return v.Problem();
            var m = new FailureMode { Name = input.Name.Trim(), Sequence = await NextSequenceAsync(db, input.AssetCategoryId, ct) };
            m.AssetCategoryId = input.AssetCategoryId;
            Apply(db, m, input);
            db.FailureModes.Add(m);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/failure-modes/{m.Id}", new { id = m.Id });
        }).RequirePermission(Permissions.FmeaManage);

        g.MapPut("/{id:guid}", async (Guid id, FailureModeInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var m = await db.FailureModes.Include(x => x.Codes).Include(x => x.Tasks).AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m is null) return Results.NotFound();
            var v = await ValidateAsync(input, id, db, ct);
            if (!v.IsValid) return v.Problem();
            if (input.RowVersion is not null) db.Entry(m).Property(x => x.RowVersion).OriginalValue = input.RowVersion.ToVersion();
            Apply(db, m, input);
            // Codes and tasks are rows of their own: an edit that only changes them leaves the mode row unchanged to EF, so the save marks it
            // here (its RowVersion is then checked, and a stale edit gets 409).
            m.UpdatedAt = DateTimeOffset.UtcNow;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Problem(title: Translator.T(Stale), statusCode: 409); }
            return Results.Ok(new { id = m.Id });
        }).RequirePermission(Permissions.FmeaManage);

        // Soft delete: the mode goes, the templates and PMs made from its tasks stay.
        g.MapDelete("/{id:guid}", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var m = await db.FailureModes.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (m is null) return Results.NotFound();
            db.FailureModes.Remove(m);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.FmeaManage);

        // "Make template and PMs" from a task, and the assets its dialog offers.
        FmeaAdopt.Map(g);

        // The AI's proposals (0.39.0): ask for a draft or a manual reading, then review what the worker made of it.
        FmeaProposalEndpoints.Map(g);

        // The cause-code settings tab shows which modes each cause code is linked to. Work-order viewers see cause codes, so they see these names too.
        api.MapGroup("/failure-codes").WithTags("Failure modes").MapGet("/linked-modes", (CmmsDbContext db, CancellationToken ct) => LinkedModesAsync(db, ct))
            .RequirePermission(Permissions.WorkOrdersView);
    }

    /// <summary>The RPN range of a band name (high, medium, low), null for none or an unknown name.</summary>
    private static (int Low, int High)? Range(string? band) => band.Clean()?.ToLowerInvariant() switch
    {
        "high" => (200, int.MaxValue),
        "medium" => (100, 199),
        "low" => (0, 99),
        _ => null,
    };

    private static async Task<List<FmeaCategoryRow>> CategoriesAsync(CmmsDbContext db, string? search, string? sort, CancellationToken ct)
    {
        var categories = db.AssetCategories.AsNoTracking().Where(c => c.IsActive);
        if (search.Clean() is { } term) categories = categories.Where(c => c.Code.Contains(term) || c.Name.Contains(term) || (c.NameAr != null && c.NameAr.Contains(term)));
        var list = await categories.Select(c => new { c.Id, c.Code, c.Name, c.NameAr }).ToListAsync(ct);
        var modes = (await db.FailureModes.AsNoTracking().Where(m => m.IsActive).GroupBy(m => m.AssetCategoryId).Select(g => new
        {
            Category = g.Key, Modes = g.Count(), Highest = g.Max(m => m.Rpn), High = g.Count(m => m.Rpn >= 200), Severe = g.Count(m => m.Severity >= 9),
        }).ToListAsync(ct)).ToDictionary(x => x.Category);
        var tasks = db.FailureModeTasks.AsNoTracking().Join(db.FailureModes.Where(m => m.IsActive), t => t.FailureModeId, m => m.Id, (t, m) => new { t.PmTaskId, m.AssetCategoryId });
        var all = (await tasks.GroupBy(t => t.AssetCategoryId).Select(g => new { Category = g.Key, Count = g.Count() }).ToListAsync(ct)).ToDictionary(x => x.Category, x => x.Count);
        // A task counts as adopted while its template exists (a soft-deleted template reads as none).
        var adopted = (await tasks.Where(t => t.PmTaskId != null && db.PmTasks.Any(p => p.Id == t.PmTaskId)).GroupBy(t => t.AssetCategoryId)
            .Select(g => new { Category = g.Key, Count = g.Count() }).ToListAsync(ct)).ToDictionary(x => x.Category, x => x.Count);

        var rows = list.Select(c =>
        {
            modes.TryGetValue(c.Id, out var m);
            return new FmeaCategoryRow(c.Id, c.Code, Bilingual.Pick(c.Name, c.NameAr), m?.Modes ?? 0, m?.Highest, m is null ? null : FmeaMath.Band(m.Highest), m?.High ?? 0, m?.Severe ?? 0,
                adopted.GetValueOrDefault(c.Id), all.GetValueOrDefault(c.Id));
        });
        return string.Equals(sort, "name", StringComparison.OrdinalIgnoreCase)
            ? rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList()
            : rows.OrderBy(r => r.HighestRpn is null).ThenByDescending(r => r.HighestRpn).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static async Task<FailureModeDetail?> DetailAsync(CmmsDbContext db, Guid id, CancellationToken ct)
    {
        var m = await db.FailureModes.AsNoTracking().Include(x => x.Codes).Include(x => x.Tasks).AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return null;
        // Linked codes stay when a code is made inactive or deleted: they are listed too, greyed.
        var codeIds = m.Codes.Select(c => c.FailureCodeId).ToList();
        var codes = await db.FailureCodes.IgnoreQueryFilters().AsNoTracking().Where(c => c.TenantId == db.CurrentTenantId && codeIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Code, c.Name, c.NameAr, c.IsActive, c.IsDeleted }).ToListAsync(ct);
        var templateIds = m.Tasks.Where(t => t.PmTaskId != null).Select(t => t.PmTaskId!.Value).ToList();
        // The template's own filter hides a soft-deleted one.
        var templates = templateIds.Count == 0 ? [] : await db.PmTasks.AsNoTracking().Where(t => templateIds.Contains(t.Id))
            .Select(t => new { t.Id, t.Code, t.Name, t.NameAr }).ToDictionaryAsync(t => t.Id, ct);
        var history = await FmeaHistory.HistoryAsync(db, m.AssetCategoryId, codeIds, ct);
        return new FailureModeDetail(m.Id, m.AssetCategoryId, m.Sequence, m.Name, m.NameAr, m.Effect, m.Causes, m.Controls, m.Severity, m.Occurrence, m.Detection, m.Rpn, FmeaMath.Band(m.Rpn),
            FmeaMath.Severe(m.Severity), m.IsActive, m.Source,
            codes.OrderBy(c => c.Code).Select(c => new FailureModeCodeView(c.Id, c.Code, Bilingual.Pick(c.Name, c.NameAr), c.IsActive && !c.IsDeleted)).ToList(),
            m.Tasks.OrderBy(t => t.Sequence).Select(t => new FailureModeTaskView(t.Id, t.Sequence, t.Description, t.DescriptionAr, t.Strategy, t.Frequency, t.Unit, t.TradeId, t.EstimatedHours,
                FmeaSteps.Read(t.StepsJson), t.PmTaskId is { } p && templates.TryGetValue(p, out var tpl) ? new FmeaTemplateLink(tpl.Id, tpl.Code, Bilingual.Pick(tpl.Name, tpl.NameAr)) : null)).ToList(),
            history, Convert.ToBase64String(m.RowVersion));
    }

    private static async Task<List<LinkedModesRow>> LinkedModesAsync(CmmsDbContext db, CancellationToken ct)
    {
        var rows = await (from link in db.FailureModeCodes
                          join m in db.FailureModes on link.FailureModeId equals m.Id
                          join c in db.AssetCategories on m.AssetCategoryId equals c.Id
                          where m.IsActive
                          select new { link.FailureCodeId, Category = c.Name, CategoryAr = c.NameAr, Mode = m.Name, ModeAr = m.NameAr }).AsNoTracking().ToListAsync(ct);
        return rows.Select(r => (r.FailureCodeId, Name: $"{Bilingual.Pick(r.Category, r.CategoryAr)}: {Bilingual.Pick(r.Mode, r.ModeAr)}"))
            .GroupBy(r => r.FailureCodeId)
            .Select(g => new LinkedModesRow(g.Key, g.Select(r => r.Name).Order(StringComparer.CurrentCultureIgnoreCase).ToList())).ToList();
    }

    /// <summary>A new mode's place in its category: after the highest sequence ever used there (deleted modes included).</summary>
    internal static async Task<int> NextSequenceAsync(CmmsDbContext db, Guid categoryId, CancellationToken ct) =>
        (await db.FailureModes.IgnoreQueryFilters().Where(m => m.TenantId == db.CurrentTenantId && m.AssetCategoryId == categoryId).MaxAsync(m => (int?)m.Sequence, ct) ?? 0) + 1;

    /// <summary>
    /// The save rules (also used for modes added from an AI draft). A saved mode (<paramref name="id"/>) keeps its category. A cause code already linked
    /// stays when sent back, even if it is inactive or deleted now; a new link must be an active, non-catch-all code of the organization.
    /// <paramref name="pendingModes"/>: modes of the same category already made in the same unsaved batch (AI draft), counted against the limit of 50.
    /// </summary>
    internal static async Task<Validator> ValidateAsync(FailureModeInput i, Guid? id, CmmsDbContext db, CancellationToken ct, int pendingModes = 0)
    {
        var v = new Validator();
        var self = id ?? Guid.Empty;
        Guid? category = id is null ? i.AssetCategoryId : await db.FailureModes.Where(m => m.Id == self).Select(m => (Guid?)m.AssetCategoryId).FirstOrDefaultAsync(ct);
        if (category is not { } c || c == Guid.Empty || !await db.AssetCategories.AnyAsync(x => x.Id == c, ct)) v.Add("assetCategoryId", "Choose a category.");
        else if (await db.FailureModes.CountAsync(m => m.AssetCategoryId == c && m.Id != self, ct) + pendingModes >= MaxModes) v.Add("assetCategoryId", "A category can have at most 50 failure modes.");

        if (string.IsNullOrWhiteSpace(i.Name)) v.Add("name", "Give the failure mode a name.");
        else if (i.Name.Trim().Length > MaxName) v.Add("name", "The name can be at most 200 characters.");
        if ((i.NameAr?.Trim().Length ?? 0) > MaxName) v.Add("nameAr", "The name can be at most 200 characters.");
        foreach (var (field, text) in new[] { ("effect", i.Effect), ("causes", i.Causes), ("controls", i.Controls) })
            if ((text?.Trim().Length ?? 0) > MaxText) v.Add(field, "Effect, causes and controls can be at most 1,000 characters each.");
        foreach (var (field, rating) in new[] { ("severity", i.Severity), ("occurrence", i.Occurrence), ("detection", i.Detection) })
            if (rating is < 1 or > 10) v.Add(field, "Ratings are whole numbers from 1 to 10.");

        var wanted = (i.FailureCodeIds ?? []).Distinct().ToList();
        if (wanted.Count > MaxCodes) v.Add("failureCodeIds", "A failure mode can link at most 20 cause codes.");
        else if (wanted.Count > 0)
        {
            var linked = id is null ? [] : await db.FailureModeCodes.Where(l => l.FailureModeId == self).Select(l => l.FailureCodeId).ToListAsync(ct);
            var fresh = wanted.Except(linked).ToList();
            if (fresh.Count > 0)
            {
                var found = await db.FailureCodes.Where(x => fresh.Contains(x.Id)).Select(x => new { x.Id, x.IsActive, x.IsCatchAll }).ToListAsync(ct);
                if (found.Any(x => x.IsCatchAll)) v.Add("failureCodeIds", "A catch-all cause can't be linked: it says nothing about how something failed.");
                if (fresh.Any(f => found.FirstOrDefault(x => x.Id == f) is not { IsActive: true })) v.Add("failureCodeIds", "This cause code was removed.");
            }
        }

        var tasks = i.Tasks ?? [];
        if (tasks.Count > MaxTasks) v.Add("tasks", "A failure mode can have at most 5 tasks.");
        for (var n = 0; n < tasks.Count; n++)
        {
            var t = tasks[n];
            var at = $"tasks[{n}]";
            if (string.IsNullOrWhiteSpace(t.Description)) v.Add($"{at}.description", "Describe the task.");
            else if (t.Description.Trim().Length > MaxDescription) v.Add($"{at}.description", "A task description can be at most 500 characters.");
            if ((t.DescriptionAr?.Trim().Length ?? 0) > MaxDescription) v.Add($"{at}.descriptionAr", "A task description can be at most 500 characters.");
            if ((t.Steps?.Count ?? 0) > MaxSteps) v.Add($"{at}.steps", "A task can have at most 30 steps.");
            if (!Enum.IsDefined(t.Strategy)) v.Add($"{at}.strategy", "Choose what the task does.");
            if (t.TradeId is { } trade && !await db.Trades.AnyAsync(x => x.Id == trade, ct)) v.Add($"{at}.tradeId", "Unknown trade.");
            if (t.EstimatedHours < 0) v.Add($"{at}.estimatedHours", "Estimate cannot be negative.");
            else if (t.EstimatedHours > MaxHours) v.Add($"{at}.estimatedHours", "The estimate is too large.");
            if (t.Unit is { } u && !Enum.IsDefined(u)) v.Add($"{at}.frequency", "The interval must be at least 1.");
            for (var k = 0; k < (t.Steps?.Count ?? 0); k++)
            {
                var st = t.Steps![k];
                if (!Enum.IsDefined(st.Type)) v.Add($"{at}.steps[{k}].type", "Choose what each step asks for.");
                if ((st.Unit?.Trim().Length ?? 0) > MaxStepUnit) v.Add($"{at}.steps[{k}].unit", "A step unit can be at most 20 characters.");
            }
            if (t.Strategy is FmeaStrategy.RunToFailure or FmeaStrategy.Redesign)
            {
                if (t.Frequency is not null || t.Unit is not null) v.Add($"{at}.frequency", "Run to failure and redesign tasks have no interval.");
            }
            else if (t.Frequency is not null || t.Unit is not null)
            {
                if (t.Frequency is null or < 1 || t.Unit is null) v.Add($"{at}.frequency", "The interval must be at least 1.");
                else if (t.Frequency > MaxFrequency) v.Add($"{at}.frequency", "Frequency must be between 1 and 1000.");
            }
        }
        return v;
    }

    /// <summary>
    /// Writes the input onto the mode (already validated): the cause-code links and the tasks replace what was there. A returned task <c>Id</c> keeps its row
    /// and its template; the others are new, and tasks not returned are removed. Task sequences follow the input order from 1. A mode that is new
    /// (not yet saved) gets its category and sequence from the caller; <c>m.Codes</c> and <c>m.Tasks</c> of a saved mode must be loaded.
    /// </summary>
    internal static void Apply(CmmsDbContext db, FailureMode m, FailureModeInput i)
    {
        m.Name = i.Name.Trim();
        m.NameAr = i.NameAr.Clean();
        m.Effect = i.Effect.Clean();
        m.Causes = i.Causes.Clean();
        m.Controls = i.Controls.Clean();
        m.Severity = (byte)i.Severity;
        m.Occurrence = (byte)i.Occurrence;
        m.Detection = (byte)i.Detection;
        m.IsActive = i.IsActive;
        if (m.Source == 0) m.Source = FailureModeSource.Manual;

        var wanted = (i.FailureCodeIds ?? []).Distinct().ToList();
        foreach (var gone in m.Codes.Where(c => !wanted.Contains(c.FailureCodeId)).ToList()) db.FailureModeCodes.Remove(gone);
        foreach (var code in wanted.Where(w => m.Codes.All(c => c.FailureCodeId != w)))
        {
            // New rows already have ids, so EF would take them for existing ones: they are new.
            var link = new FailureModeCode { FailureModeId = m.Id, FailureCodeId = code };
            m.Codes.Add(link);
            db.Entry(link).State = EntityState.Added;
        }

        var saved = m.Tasks.ToDictionary(t => t.Id);
        var kept = new HashSet<Guid>();
        var sequence = 0;
        foreach (var t in i.Tasks ?? [])
        {
            FailureModeTask row;
            if (t.Id is { } tid && saved.TryGetValue(tid, out var found)) { row = found; kept.Add(tid); }
            else
            {
                row = new FailureModeTask { FailureModeId = m.Id, Description = "" };
                m.Tasks.Add(row);
                db.Entry(row).State = EntityState.Added;
            }
            row.Sequence = ++sequence;
            row.Description = t.Description.Trim();
            row.DescriptionAr = t.DescriptionAr.Clean();
            row.Strategy = t.Strategy;
            var none = t.Strategy is FmeaStrategy.RunToFailure or FmeaStrategy.Redesign;
            row.Frequency = none ? null : t.Frequency;
            row.Unit = none || t.Frequency is null ? null : t.Unit;
            row.TradeId = t.TradeId;
            row.EstimatedHours = t.EstimatedHours;
            row.StepsJson = FmeaSteps.Write((t.Steps ?? []).Where(s => !string.IsNullOrWhiteSpace(s.Description))
                .Select(s => new FmeaStep(s.Description.Trim(), s.DescriptionAr.Clean(), s.Type, s.Unit.Clean())).ToList());
        }
        foreach (var gone in saved.Values.Where(t => !kept.Contains(t.Id))) db.FailureModeTasks.Remove(gone);
    }
}
