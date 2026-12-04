using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.Json;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.StockOptimisation;

/// <summary>A proposal: the recommendations by id, or the list's filter ("all in this view"), never both; and a note.</summary>
public sealed record StockChangeInput(List<Guid>? RecommendationIds, StockFilter? Filter, string? Note);

/// <summary>Why a change is rejected (required, at most 500 characters).</summary>
public sealed record StockChangeReason(string? Reason);

/// <summary>One line of a change: the level's four when proposed (<see cref="Old"/>) and the recommended four (<see cref="New"/>), and what approving did.</summary>
public sealed record StockChangeLineView(Guid Id, Guid StockLevelId, Guid PartId, string PartNumber, string PartName, Guid StoreId, string StoreName, StockFour Old, StockFour New,
    StockLevelChangeResult Result, decimal ValueBefore, decimal ValueAfter, decimal? StockoutsBefore, decimal? StockoutsAfter);

/// <summary>A page of a change's lines (100 a page) and how many the reader sees in all.</summary>
public sealed record StockChangeLinePage(int Total, IReadOnlyList<StockChangeLineView> Rows);

/// <summary>A stock level change as the list shows it. <see cref="LineCount"/> is every line, including those in stores the reader can't see.</summary>
public record StockChangeSummary
{
    public Guid Id { get; init; }
    public string Number { get; init; } = "";
    public StockLevelChangeStatus Status { get; init; }
    public Guid ProposedById { get; init; }
    public string ProposedByName { get; init; } = "";
    public DateTimeOffset ProposedAt { get; init; }
    public Guid? DecidedById { get; init; }
    public string? DecidedByName { get; init; }
    public DateTimeOffset? DecidedAt { get; init; }
    public string? Note { get; init; }
    public string? RejectReason { get; init; }
    public int LineCount { get; init; }
}

/// <summary>One change with a page of the lines the reader can see.</summary>
public sealed record StockChangeView : StockChangeSummary
{
    public StockChangeView(StockChangeSummary summary) : base(summary) { }
    public StockChangeLinePage Lines { get; init; } = new(0, []);
}

/// <summary>
/// Stock level changes (0.38.0, design §8): the only way recommended numbers reach <see cref="StockLevel"/>. A storekeeper proposes a batch of
/// recommendations (by id or by the list's filter); someone else with "Approve stock level changes" approves it, and each level takes the
/// recommended four only if it still holds the four it had when proposed. With approval switched off, proposing applies at once.
/// <para>Site rule: a person proposes only levels they can see (the recommendations are filtered by store), sees a change when any of its lines
/// is in their stores, and approves or rejects only a change whose every line is.</para>
/// </summary>
public static class StockLevelChangeEndpoints
{
    internal const int MaxLines = 5000;
    internal const int PageSize = 100;
    private const int Chunk = 1000;
    private const string Sequence = "StockLevelChange", Prefix = "SLC-";

    internal const string IdsOrFilter = "Send recommendation ids or a filter, not both.";
    internal const string NoteTooLong = "Keep the note to 500 characters.";
    internal const string NothingToChange = "None of the chosen levels has a recommended change.";
    internal const string TooMany = "A change can hold at most 5,000 levels. Narrow the list first.";
    internal const string TooManyToApprove = "A change of more than 5,000 levels can't be approved.";
    internal const string NotWaiting = "This change isn't waiting for approval.";
    internal const string OwnApprove = "You can't approve your own change.";
    internal const string OwnReject = "You can't reject your own change. Withdraw it instead.";
    internal const string NotAllVisible = "Some levels in this change are at sites you can't see.";
    internal const string GiveReason = "Give a reason.";
    internal const string ReasonTooLong = "Keep the reason to 500 characters.";
    internal const string OnlyProposer = "Only the person who proposed this change can withdraw it.";

    private static Guid UserId(HttpContext http) => Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    // ---------------- Proposing ----------------

    /// <summary>What a recommendation brings to a line: its level, its new four, its after figures and what the before figures are worked out from.</summary>
    private sealed record Candidate(Guid Id, Guid StockLevelId, Guid PartId, Guid StoreId, decimal Min, decimal Reorder, decimal Max, decimal ReorderQuantity,
        decimal ValueAfter, decimal? StockoutsAfter, decimal DailyUse, decimal DailySpread, decimal LeadTimeDays, decimal LeadTimeSpread, LeadTimeSource LeadTimeSource,
        int LeadTimeSamples, string Facts);

    /// <summary>Every recommendation the reader sees whose numbers differ from its level's live four (the list's "changes only").</summary>
    private static readonly StockFilter Changes = new(null, null, null, null, null, null, true);

    /// <summary>Rows with numbers; New and NotEnoughHistory have none and are never proposed.</summary>
    private static IQueryable<StockRecommendation> WithNumbers(IQueryable<StockRecommendation> q) =>
        q.Where(r => r.Kind != StockKind.New && r.Kind != StockKind.NotEnoughHistory
            && r.MinLevel != null && r.ReorderLevel != null && r.MaxLevel != null && r.ReorderQuantity != null);

    private static IQueryable<Candidate> Select(IQueryable<StockRecommendation> q) => q.Select(r => new Candidate(r.Id, r.StockLevelId, r.PartId, r.StoreId,
        r.MinLevel ?? 0m, r.ReorderLevel ?? 0m, r.MaxLevel ?? 0m, r.ReorderQuantity ?? 0m, r.ValueAfter, r.StockoutsAfter, r.DailyUse, r.DailySpread,
        r.LeadTimeDays, r.LeadTimeSpread, r.LeadTimeSource, r.LeadTimeSamples, r.Facts));

    /// <summary>
    /// The recommendations a proposal names: the list's own query for a filter (with "changes only", so its rows are the list's less the ones
    /// with nothing to change), at most one more than <see cref="MaxLines"/> so too many can be told; or the given ids, through the same filter.
    /// </summary>
    private static async Task<List<Candidate>> CandidatesAsync(CmmsDbContext db, List<Guid> ids, StockFilter? filter, CancellationToken ct)
    {
        if (filter is not null)
            return await Select(WithNumbers(StockOptimisationReadEndpoints.Query(db, filter with { ChangesOnly = true }))).Take(MaxLines + 1).ToListAsync(ct);
        var found = new List<Candidate>();
        foreach (var chunk in ids.Chunk(Chunk))
            found.AddRange(await Select(WithNumbers(StockOptimisationReadEndpoints.Filtered(db, Changes)).Where(r => chunk.Contains(r.Id))).ToListAsync(ct));
        return found;
    }

    /// <summary>
    /// The lines, from the levels as they are now: a level removed since the calculation, or already at its recommended four, gives none.
    /// The old four are the level's live four, and the before figures are worked out again from them (the after figures are the calculation's).
    /// </summary>
    private static async Task<List<StockLevelChangeLine>> LinesAsync(CmmsDbContext db, List<Candidate> candidates, CancellationToken ct)
    {
        var live = new Dictionary<Guid, (decimal Min, decimal Reorder, decimal Max, decimal ReorderQuantity, decimal OnHand)>();
        foreach (var chunk in candidates.Select(c => c.StockLevelId).Distinct().Chunk(Chunk))
            foreach (var l in await db.StockLevels.AsNoTracking().Where(l => chunk.Contains(l.Id))
                         .Select(l => new { l.Id, l.MinLevel, l.ReorderLevel, l.MaxLevel, l.ReorderQuantity, l.QuantityOnHand }).ToListAsync(ct))
                live[l.Id] = (l.MinLevel, l.ReorderLevel, l.MaxLevel, l.ReorderQuantity, l.QuantityOnHand);
        var lines = new List<StockLevelChangeLine>();
        foreach (var c in candidates)
        {
            if (!live.TryGetValue(c.StockLevelId, out var now)) continue;
            if (now.Min == c.Min && now.Reorder == c.Reorder && now.Max == c.Max && now.ReorderQuantity == c.ReorderQuantity) continue;
            var unitCost = StockOptimisationReadEndpoints.FactsOf(c.Facts).UnitCost;
            var before = StockMath.Outlook(new Levels(now.Min, now.Reorder, now.Max, now.ReorderQuantity), c.DailyUse,
                new LeadTime(c.LeadTimeDays, c.LeadTimeSpread, c.LeadTimeSource, c.LeadTimeSamples), c.DailySpread, now.OnHand, unitCost);
            lines.Add(new StockLevelChangeLine
            {
                StockLevelId = c.StockLevelId, PartId = c.PartId, StoreId = c.StoreId,
                OldMin = now.Min, OldReorder = now.Reorder, OldMax = now.Max, OldReorderQuantity = now.ReorderQuantity,
                NewMin = c.Min, NewReorder = c.Reorder, NewMax = c.Max, NewReorderQuantity = c.ReorderQuantity,
                ValueBefore = before.AverageValue, StockoutsBefore = before.StockoutsPerYear, ValueAfter = c.ValueAfter, StockoutsAfter = c.StockoutsAfter,
            });
        }
        return lines;
    }

    /// <summary>
    /// The number of a Proposed change that already holds one of <paramref name="levelIds"/>, or null. The lines are read with UPDLOCK and
    /// HOLDLOCK on their (TenantId, StockLevelId) index, so the ranges stay locked until the proposal commits: a second proposal of the same
    /// level waits here and then finds the first one's line.
    /// </summary>
    private static async Task<string?> HeldByAsync(CmmsDbContext db, Guid tenant, IEnumerable<Guid> levelIds, CancellationToken ct)
    {
        var numbers = new List<string>();
        foreach (var chunk in levelIds.Chunk(Chunk))
        {
            var json = JsonSerializer.Serialize(chunk);
            numbers.AddRange(await db.Database.SqlQuery<string>($"""
                SELECT c.Number AS Value
                FROM StockLevelChangeLines l WITH (UPDLOCK, HOLDLOCK, INDEX(IX_StockLevelChangeLines_TenantId_StockLevelId))
                JOIN StockLevelChanges c ON c.Id = l.ChangeId
                WHERE l.TenantId = {tenant} AND c.Status = {(int)StockLevelChangeStatus.Proposed} AND c.IsDeleted = 0
                  AND l.StockLevelId IN (SELECT CAST([value] AS uniqueidentifier) FROM OPENJSON({json}))
                """).ToListAsync(ct));
        }
        return numbers.Order(StringComparer.Ordinal).FirstOrDefault();
    }

    private static async Task<IResult> ProposeAsync(StockChangeInput input, HttpContext http, CmmsDbContext db, ITenantContext ctx, CancellationToken ct)
    {
        var ids = input.RecommendationIds?.Distinct().ToList() ?? [];
        if (ids.Count > 0 && input.Filter is not null) throw new DomainException(IdsOrFilter);
        var note = input.Note.Clean();
        if (note is { Length: > 500 }) throw new DomainException(NoteTooLong);
        if (ids.Count > MaxLines) throw new DomainException(TooMany);
        var me = UserId(http);
        var tenant = db.CurrentTenantId!.Value;
        var id = await db.InTransactionAsync(async tk =>
        {
            db.ChangeTracker.Clear();
            var candidates = ids.Count == 0 && input.Filter is null ? new List<Candidate>() : await CandidatesAsync(db, ids, input.Filter, tk);
            if (candidates.Count > MaxLines) throw new DomainException(TooMany);
            var lines = await LinesAsync(db, candidates, tk);
            if (lines.Count == 0) throw new DomainException(NothingToChange);
            // The number first: its sequence row stays locked until this commits, so the organization's proposals queue here one at a time
            // (a refused proposal gives its number back when it rolls back).
            var number = await Numbering.NextAsync(db, Sequence, Prefix, 6,
                n => db.StockLevelChanges.AllSites().AnyAsync(c => c.Number == n, tk),
                p => db.StockLevelChanges.AllSites().Where(c => c.Number.StartsWith(p)).Select(c => c.Number).ToListAsync(tk), tk);
            if (await HeldByAsync(db, tenant, lines.Select(l => l.StockLevelId), tk) is { } other) throw new DomainException($"Already in change {other}.", 409);

            var now = DateTimeOffset.UtcNow;
            var change = new StockLevelChange { Number = number, ProposedById = me, ProposedByName = ctx.UserName ?? "", ProposedAt = now, Note = note, LineCount = lines.Count, Lines = lines };
            db.StockLevelChanges.Add(change);
            await db.SaveChangesAsync(tk);
            var stock = (await db.Tenants.AsNoTracking().Where(t => t.Id == tenant).Select(t => t.Settings).FirstAsync(tk)).Stock ?? new();
            if (!stock.NeedsApproval) await ApplyAsync(db, change, change.Lines, me, ctx.UserName, now, tk); // decided by the proposer
            return change.Id;
        }, ct);
        return Results.Created($"/api/stock-level-changes/{id}", await ViewAsync(db, id, 1, ct));
    }

    // ---------------- Applying ----------------

    /// <summary>
    /// Applies <paramref name="lines"/> through tracked levels, so the field audit records each one as a part edit by the person applying. The levels are
    /// locked first (no edit can slip in between the check and the save). A level takes the new four only if it still holds all of the old four
    /// (else SkippedChanged); a level removed since is SkippedGone. One summary event records the change.
    /// </summary>
    private static async Task ApplyAsync(CmmsDbContext db, StockLevelChange change, IReadOnlyList<StockLevelChangeLine> lines, Guid me, string? name, DateTimeOffset now,
        CancellationToken ct)
    {
        var tenant = db.CurrentTenantId!.Value;
        var levels = new Dictionary<Guid, StockLevel>();
        foreach (var chunk in lines.Select(l => l.StockLevelId).Distinct().Chunk(Chunk))
        {
            var json = JsonSerializer.Serialize(chunk);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT Id FROM StockLevels WITH (UPDLOCK, ROWLOCK) WHERE TenantId = {tenant} AND Id IN (SELECT CAST([value] AS uniqueidentifier) FROM OPENJSON({json}))", ct);
            foreach (var level in await db.StockLevels.Where(l => chunk.Contains(l.Id)).ToListAsync(ct)) levels[level.Id] = level;
        }
        int applied = 0, skipped = 0;
        foreach (var line in lines)
        {
            if (!levels.TryGetValue(line.StockLevelId, out var level))
            {
                line.Result = StockLevelChangeResult.SkippedGone;
                skipped++;
            }
            else if (level.MinLevel == line.OldMin && level.ReorderLevel == line.OldReorder && level.MaxLevel == line.OldMax && level.ReorderQuantity == line.OldReorderQuantity)
            {
                level.MinLevel = line.NewMin; level.ReorderLevel = line.NewReorder; level.MaxLevel = line.NewMax; level.ReorderQuantity = line.NewReorderQuantity;
                line.Result = StockLevelChangeResult.Applied;
                applied++;
            }
            else
            {
                line.Result = StockLevelChangeResult.SkippedChanged;
                skipped++;
            }
        }
        Decide(change, StockLevelChangeStatus.Applied, me, name, now);
        AuditLog.Event(db, "StockLevelChange", change.Id, "StockLevelChangeApplied", new { number = change.Number, applied, skipped });
        await db.SaveChangesAsync(ct);
    }

    private static void Decide(StockLevelChange change, StockLevelChangeStatus status, Guid me, string? name, DateTimeOffset now)
    {
        change.Status = status;
        change.DecidedById = me; change.DecidedByName = name ?? ""; change.DecidedAt = now;
    }

    // ---------------- Deciding ----------------

    /// <summary>
    /// Runs <paramref name="act"/> on the change, in one transaction, after locking its row: a second decision waits, then finds the change decided.
    /// False when the change is not one the reader can see.
    /// </summary>
    private static Task<bool> OnChangeAsync(CmmsDbContext db, Guid id, Func<StockLevelChange, CancellationToken, Task> act, CancellationToken ct) =>
        db.InTransactionAsync(async tk =>
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM StockLevelChanges WITH (UPDLOCK, ROWLOCK) WHERE Id = {id} AND TenantId = {db.CurrentTenantId!.Value}", tk);
            db.ChangeTracker.Clear();
            var change = await db.StockLevelChanges.FirstOrDefaultAsync(c => c.Id == id, tk);
            if (change is null) return false;
            await act(change, tk);
            return true;
        }, ct);

    /// <summary>Approving and rejecting need every line to be in a store on the person's sites.</summary>
    private static void RequireAllVisible(StockLevelChange change, int visible)
    {
        if (visible < change.LineCount) throw new DomainException(NotAllVisible, 403);
    }

    private static async Task<IResult> ApproveAsync(Guid id, HttpContext http, CmmsDbContext db, ITenantContext ctx, CancellationToken ct)
    {
        var me = UserId(http);
        var found = await OnChangeAsync(db, id, async (change, tk) =>
        {
            if (change.Status != StockLevelChangeStatus.Proposed) throw new DomainException(NotWaiting);
            if (change.ProposedById == me) throw new DomainException(OwnApprove);
            if (change.LineCount > MaxLines) throw new DomainException(TooManyToApprove);
            var lines = await db.StockLevelChangeLines.Where(l => l.ChangeId == change.Id).ToListAsync(tk); // through the site filter
            RequireAllVisible(change, lines.Count);
            await ApplyAsync(db, change, lines, me, ctx.UserName, DateTimeOffset.UtcNow, tk);
        }, ct);
        return found ? Results.Ok(await ViewAsync(db, id, 1, ct)) : Results.NotFound();
    }

    private static async Task<IResult> RejectAsync(Guid id, StockChangeReason input, HttpContext http, CmmsDbContext db, ITenantContext ctx, CancellationToken ct)
    {
        var me = UserId(http);
        var found = await OnChangeAsync(db, id, async (change, tk) =>
        {
            if (change.Status != StockLevelChangeStatus.Proposed) throw new DomainException(NotWaiting);
            if (change.ProposedById == me) throw new DomainException(OwnReject);
            RequireAllVisible(change, await db.StockLevelChangeLines.CountAsync(l => l.ChangeId == change.Id, tk));
            var reason = input.Reason.Clean() ?? throw new DomainException(GiveReason);
            if (reason.Length > 500) throw new DomainException(ReasonTooLong);
            Decide(change, StockLevelChangeStatus.Rejected, me, ctx.UserName, DateTimeOffset.UtcNow);
            change.RejectReason = reason;
            await db.SaveChangesAsync(tk);
        }, ct);
        return found ? Results.Ok(await ViewAsync(db, id, 1, ct)) : Results.NotFound();
    }

    private static async Task<IResult> WithdrawAsync(Guid id, HttpContext http, CmmsDbContext db, ITenantContext ctx, CancellationToken ct)
    {
        var me = UserId(http);
        var found = await OnChangeAsync(db, id, async (change, tk) =>
        {
            if (change.Status != StockLevelChangeStatus.Proposed) throw new DomainException(NotWaiting);
            if (change.ProposedById != me) throw new DomainException(OnlyProposer);
            Decide(change, StockLevelChangeStatus.Withdrawn, me, ctx.UserName, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync(tk);
        }, ct);
        return found ? Results.Ok(await ViewAsync(db, id, 1, ct)) : Results.NotFound();
    }

    // ---------------- Reading ----------------

    private static readonly Expression<Func<StockLevelChange, StockChangeSummary>> Summary = c => new StockChangeSummary
    {
        Id = c.Id, Number = c.Number, Status = c.Status, ProposedById = c.ProposedById, ProposedByName = c.ProposedByName, ProposedAt = c.ProposedAt,
        DecidedById = c.DecidedById, DecidedByName = c.DecidedByName, DecidedAt = c.DecidedAt, Note = c.Note, RejectReason = c.RejectReason, LineCount = c.LineCount,
    };

    /// <summary>The change with page <paramref name="page"/> of the lines the reader sees, by part number and store code; null when the reader can't see it.</summary>
    internal static async Task<StockChangeView?> ViewAsync(CmmsDbContext db, Guid id, int page, CancellationToken ct)
    {
        var summary = await db.StockLevelChanges.AsNoTracking().Where(c => c.Id == id).Select(Summary).FirstOrDefaultAsync(ct);
        if (summary is null) return null;
        var lines = db.StockLevelChangeLines.AsNoTracking().Where(l => l.ChangeId == id);
        var total = await lines.CountAsync(ct);
        var data = await lines
            .OrderBy(l => db.Parts.Where(p => p.Id == l.PartId).Select(p => p.PartNumber).FirstOrDefault())
            .ThenBy(l => db.Stores.Where(s => s.Id == l.StoreId).Select(s => s.Code).FirstOrDefault())
            .ThenBy(l => l.Id)
            .Skip((Math.Max(1, page) - 1) * PageSize).Take(PageSize)
            .Select(l => new
            {
                Line = l,
                PartNumber = db.Parts.Where(p => p.Id == l.PartId).Select(p => p.PartNumber).FirstOrDefault(),
                PartName = db.Parts.Where(p => p.Id == l.PartId).Select(p => p.Name).FirstOrDefault(),
                PartNameAr = db.Parts.Where(p => p.Id == l.PartId).Select(p => p.NameAr).FirstOrDefault(),
                StoreName = db.Stores.Where(s => s.Id == l.StoreId).Select(s => s.Name).FirstOrDefault(),
            }).ToListAsync(ct);
        var rows = data.Select(x => new StockChangeLineView(x.Line.Id, x.Line.StockLevelId, x.Line.PartId, x.PartNumber ?? "", Bilingual.Pick(x.PartName ?? "", x.PartNameAr),
            x.Line.StoreId, x.StoreName ?? "", new StockFour(x.Line.OldMin, x.Line.OldReorder, x.Line.OldMax, x.Line.OldReorderQuantity),
            new StockFour(x.Line.NewMin, x.Line.NewReorder, x.Line.NewMax, x.Line.NewReorderQuantity), x.Line.Result, x.Line.ValueBefore, x.Line.ValueAfter,
            x.Line.StockoutsBefore, x.Line.StockoutsAfter)).ToList();
        return new StockChangeView(summary) { Lines = new StockChangeLinePage(total, rows) };
    }

    /// <summary>Reading a change needs "View inventory", or "Approve stock level changes" (an approver opens what they approve).</summary>
    private static async Task<bool> MayReadAsync(HttpContext http, PermissionService perms)
    {
        var mine = await perms.GetAsync(UserId(http));
        return mine.Contains(Permissions.InventoryView) || mine.Contains(Permissions.InventoryApproveLevels);
    }

    // ---------------- Routes ----------------

    public static void MapStockLevelChangeEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/stock-level-changes").WithTags("Stock optimisation");

        g.MapGet("/", async (StockLevelChangeStatus? status, int? page, HttpContext http, CmmsDbContext db, PermissionService perms, CancellationToken ct) =>
        {
            if (!await MayReadAsync(http, perms)) return Results.Forbid();
            var q = db.StockLevelChanges.AsNoTracking();
            if (status is { } s) q = q.Where(c => c.Status == s);
            var total = await q.CountAsync(ct);
            var rows = await q.OrderByDescending(c => c.ProposedAt).ThenByDescending(c => c.Number)
                .Skip((Math.Max(1, page ?? 1) - 1) * PageSize).Take(PageSize).Select(Summary).ToListAsync(ct);
            return Results.Ok(new { total, rows });
        }).RequireAuthorization();

        g.MapGet("/{id:guid}", async (Guid id, int? page, HttpContext http, CmmsDbContext db, PermissionService perms, CancellationToken ct) =>
        {
            if (!await MayReadAsync(http, perms)) return Results.Forbid();
            return await ViewAsync(db, id, page ?? 1, ct) is { } view ? Results.Ok(view) : Results.NotFound();
        }).RequireAuthorization();

        g.MapPost("/", ProposeAsync).RequirePermission(Permissions.InventoryManage);
        g.MapPost("/{id:guid}/approve", ApproveAsync).RequirePermission(Permissions.InventoryApproveLevels);
        g.MapPost("/{id:guid}/reject", RejectAsync).RequirePermission(Permissions.InventoryApproveLevels);
        g.MapPost("/{id:guid}/withdraw", WithdrawAsync).RequirePermission(Permissions.InventoryManage);
    }
}
