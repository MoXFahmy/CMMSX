using System.Text.Json;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Fmea;

/// <summary>
/// One AI proposal of a category's list. <c>Error</c> is why it failed, in the reader's language; <c>CanRetry</c> when it failed because the AI didn't
/// answer. <c>Open</c>, <c>Added</c> and <c>Dismissed</c> count its items.
/// </summary>
public sealed record FmeaProposalRow(Guid Id, FmeaProposalKind Kind, FmeaProposalStatus Status, Guid? AttachmentId, string? FileName, string RequestedByName,
    DateTimeOffset CreatedAt, string? Error, bool CanRetry, int Open, int Added, int Dismissed);

/// <summary>An AI proposal with its items in answer order. <c>FileName</c> is null once the manual was deleted.</summary>
public sealed record FmeaProposalDetail(Guid Id, FmeaProposalKind Kind, FmeaProposalStatus Status, Guid AssetCategoryId, string CategoryCode, Guid? AttachmentId,
    string? FileName, int? PageCount, string? Error, List<FmeaItemView> Items);

/// <summary>A proposed failure mode or template: <c>Payload</c> is the checked draft as stored; <c>CreatedId</c> is what "Add ticked" made of it.</summary>
public sealed record FmeaItemView(Guid Id, int Sequence, FmeaItemKind Kind, FmeaItemState State, JsonElement Payload, Guid? CreatedId);

public sealed record FmeaDraftInput(Guid CategoryId);

public sealed record FmeaItemIdsInput(List<Guid>? ItemIds);

/// <summary>A ticked template row of a manual reading: its code and name as the person left them, and the failure mode to link it to, if any.</summary>
public sealed record FmeaTemplateRowInput(Guid ItemId, string? Code, string? Name, Guid? FailureModeId, bool PageNumbers = true);

public sealed record FmeaTemplateRowsInput(List<FmeaTemplateRowInput>? Rows);

/// <summary>
/// The AI's FMEA proposals (0.39.0): ask for a draft of a category's failure modes or a reading of a manual (both queued for
/// <see cref="FmeaProposalWorker"/>), list and show them, add or dismiss their items, and try a failed one again. Viewing needs <c>assets.view</c>;
/// everything else <c>fmea.manage</c>, and adding a manual's templates also <c>pm.manage</c>.
/// </summary>
public static class FmeaProposalEndpoints
{
    public const string DraftOpen = "An AI draft for this category is already being made.";
    public const string ManualOpen = "This manual is already being read.";
    public const string OnlyFailed = "Only a failed proposal can be tried again.";
    public const string AlreadyHandled = "This proposal was already handled. Reload.";
    /// <summary>A draft's or a manual reading's save that crossed another person's (its version checked).</summary>
    public const string Changed = "This proposal was changed by someone else. Reload.";
    public const string NothingToDismiss = "Tick at least one row to dismiss.";

    private const string NoAnswerText = "The AI assistant didn't answer. Try again.";
    private const string TooLongText = "The manual is too long to read in one go. Upload the maintenance chapter on its own.";
    private const string UnreadableText = "The AI assistant couldn't read this manual.";
    private const string DraftUsedUpText = "This month's AI allowance is used up.";
    private const string ManualUsedUpText = "This month's manual readings are used up.";
    private const string FileMissingText = "The manual was deleted.";

    public static void Map(RouteGroupBuilder g)
    {
        g.MapPost("/draft", DraftAsync).RequirePermission(Permissions.FmeaManage);
        g.MapPost("/manuals/{attachmentId:guid}/read", ReadManualAsync).RequirePermission(Permissions.FmeaManage);
        g.MapGet("/proposals", ListAsync).RequirePermission(Permissions.AssetsView);
        g.MapGet("/proposals/{id:guid}", DetailAsync).RequirePermission(Permissions.AssetsView);
        g.MapPost("/proposals/{id:guid}/add-modes", AddModesAsync).RequirePermission(Permissions.FmeaManage);
        g.MapPost("/proposals/{id:guid}/add-templates", AddTemplatesAsync).RequirePermission(Permissions.FmeaManage).RequirePermission(Permissions.PmManage);
        g.MapPost("/proposals/{id:guid}/dismiss", DismissAsync).RequirePermission(Permissions.FmeaManage);
        g.MapPost("/proposals/{id:guid}/retry", RetryAsync).RequirePermission(Permissions.FmeaManage);
    }

    // ---------------- Asking ----------------

    /// <summary>Queues an AI draft of the category's failure modes: 202 <c>{ id }</c>. Refused when the AI can't take it now, or a draft of the category is still open.</summary>
    private static async Task<IResult> DraftAsync(FmeaDraftInput input, CmmsDbContext db, ITenantContext ctx, AiService ai, CancellationToken ct)
    {
        if (!await db.AssetCategories.AnyAsync(c => c.Id == input.CategoryId, ct)) return Results.NotFound();
        if (await UnavailableAsync(ai, FmeaProposalKind.Draft, ct) is { } refused) return refused;
        if (await OpenAsync(db, FmeaProposalKind.Draft, input.CategoryId, null, ct)) return Refuse(StatusCodes.Status409Conflict, Translator.T(DraftOpen));
        var p = Queue(db, ctx, FmeaProposalKind.Draft, input.CategoryId, null);
        await db.SaveChangesAsync(ct);
        return Results.Accepted($"/api/failure-modes/proposals/{p.Id}", new { id = p.Id });
    }

    /// <summary>
    /// Queues an AI reading of a manual (a PDF on a category): 202 <c>{ id }</c>. Refused like a nameplate reading when manual readings can't be made now
    /// (not set up, the AI or manual readings off, this month's readings used up), or when this manual is still being read.
    /// </summary>
    private static async Task<IResult> ReadManualAsync(Guid attachmentId, CmmsDbContext db, ITenantContext ctx, AiService ai, CancellationToken ct)
    {
        var manual = await db.Attachments.AsNoTracking().Where(a => a.Id == attachmentId && a.EntityType == "AssetCategory")
            .Select(a => new { a.EntityId, a.ContentType }).FirstOrDefaultAsync(ct);
        if (manual is null || !string.Equals(manual.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase)
            || !await db.AssetCategories.AnyAsync(c => c.Id == manual.EntityId, ct)) return Results.NotFound();
        if (await UnavailableAsync(ai, FmeaProposalKind.Manual, ct) is { } refused) return refused;
        if (await OpenAsync(db, FmeaProposalKind.Manual, manual.EntityId, attachmentId, ct)) return Refuse(StatusCodes.Status409Conflict, Translator.T(ManualOpen));
        var p = Queue(db, ctx, FmeaProposalKind.Manual, manual.EntityId, attachmentId);
        await db.SaveChangesAsync(ct);
        return Results.Accepted($"/api/failure-modes/proposals/{p.Id}", new { id = p.Id });
    }

    private static FmeaProposal Queue(CmmsDbContext db, ITenantContext ctx, FmeaProposalKind kind, Guid category, Guid? attachment)
    {
        var p = new FmeaProposal
        {
            AssetCategoryId = category, Kind = kind, Status = FmeaProposalStatus.Queued, AttachmentId = attachment, Attempts = 0,
            RequestedById = ctx.UserId, RequestedByName = Clip(ctx.UserName, 200),
        };
        db.FmeaProposals.Add(p);
        return p;
    }

    /// <summary>A draft of the category, or a reading of the manual, still Queued or Reading.</summary>
    private static Task<bool> OpenAsync(CmmsDbContext db, FmeaProposalKind kind, Guid category, Guid? attachment, CancellationToken ct)
    {
        var open = db.FmeaProposals.Where(p => p.Kind == kind && (p.Status == FmeaProposalStatus.Queued || p.Status == FmeaProposalStatus.Reading));
        return kind == FmeaProposalKind.Manual ? open.AnyAsync(p => p.AttachmentId == attachment, ct) : open.AnyAsync(p => p.AssetCategoryId == category, ct);
    }

    /// <summary>
    /// Why the AI can't take a proposal of this kind now, or null. A draft counts against the shared allowance: not set up, switched off, used up. A manual
    /// reading counts against the manual readings, refused as the nameplate readings are: not set up, off (the AI off or their limit 0), used up. The
    /// worker's own call is the real count.
    /// </summary>
    private static async Task<IResult?> UnavailableAsync(AiService ai, FmeaProposalKind kind, CancellationToken ct)
    {
        var s = await ai.StatusAsync(ct);
        if (!s.Configured) return AiEndpoints.Problem(StatusCodes.Status409Conflict, AiService.NotSetUp);
        if (kind == FmeaProposalKind.Manual)
        {
            if (s.Manuals.Available) return null;
            if (!s.Enabled || s.Manuals.Limit == 0) return AiEndpoints.Problem(StatusCodes.Status409Conflict, AiService.ManualsOff);
            return Refuse(StatusCodes.Status429TooManyRequests, Translator.T(string.Format(AiService.ManualsUsedUp, s.Manuals.Limit, Translator.Date(s.Manuals.RenewsOn))));
        }
        if (!s.Enabled) return AiEndpoints.Problem(StatusCodes.Status409Conflict, AiService.SwitchedOff);
        if (s.Used >= s.Limit) return Refuse(StatusCodes.Status429TooManyRequests, Translator.T(string.Format(AiService.UsedUp, s.Limit, Translator.Date(s.RenewsOn))));
        return null;
    }

    // ---------------- Viewing ----------------

    /// <summary>A category's proposals, or a manual's, newest first.</summary>
    private static async Task<IResult> ListAsync(Guid? categoryId, Guid? attachmentId, CmmsDbContext db, CancellationToken ct)
    {
        if (categoryId is null && attachmentId is null) return Refuse(StatusCodes.Status400BadRequest, Translator.T("Choose a category."));
        var q = db.FmeaProposals.AsNoTracking();
        if (categoryId is { } category) q = q.Where(p => p.AssetCategoryId == category);
        if (attachmentId is { } attachment) q = q.Where(p => p.AttachmentId == attachment);
        var rows = await q.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).Select(p => new
        {
            p.Id, p.Kind, p.Status, p.AttachmentId, p.RequestedByName, p.CreatedAt, p.Error,
            Open = p.Items.Count(i => i.State == FmeaItemState.Open),
            Added = p.Items.Count(i => i.State == FmeaItemState.Added),
            Dismissed = p.Items.Count(i => i.State == FmeaItemState.Dismissed),
        }).ToListAsync(ct);
        var ids = rows.Select(r => r.AttachmentId).OfType<Guid>().Distinct().ToList();
        var files = ids.Count == 0 ? new Dictionary<Guid, string>() : await db.Attachments.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.FileName, ct);
        return Results.Ok(rows.Select(r => new FmeaProposalRow(r.Id, r.Kind, r.Status, r.AttachmentId, r.AttachmentId is { } f ? files.GetValueOrDefault(f) : null,
            r.RequestedByName, r.CreatedAt, ErrorText(r.Error, r.Kind), CanRetry(r.Status, r.Error), r.Open, r.Added, r.Dismissed)).ToList());
    }

    private static async Task<IResult> DetailAsync(Guid id, CmmsDbContext db, CancellationToken ct)
    {
        var p = await db.FmeaProposals.AsNoTracking().Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return Results.NotFound();
        var code = await db.AssetCategories.AsNoTracking().Where(c => c.Id == p.AssetCategoryId).Select(c => c.Code).FirstOrDefaultAsync(ct);
        var fileName = p.AttachmentId is { } a ? await db.Attachments.AsNoTracking().Where(x => x.Id == a).Select(x => x.FileName).FirstOrDefaultAsync(ct) : null;
        var items = p.Items.OrderBy(i => i.Sequence).Select(i => new FmeaItemView(i.Id, i.Sequence, i.Kind, i.State, Payload(i.PayloadJson), i.CreatedId)).ToList();
        return Results.Ok(new FmeaProposalDetail(p.Id, p.Kind, p.Status, p.AssetCategoryId, code ?? "", p.AttachmentId, fileName, p.PageCount, ErrorText(p.Error, p.Kind), items));
    }

    private static JsonElement Payload(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static bool CanRetry(FmeaProposalStatus status, string? error) => status == FmeaProposalStatus.Failed && error == FmeaFailures.NoAnswer;

    private static string? ErrorText(string? key, FmeaProposalKind kind) => key is null ? null : Translator.T(Message(key, kind));

    /// <summary>A failure key's message in English (translated when shown); an unknown key is shown as it is.</summary>
    internal static string Message(string key, FmeaProposalKind kind) => key switch
    {
        FmeaFailures.NoAnswer => NoAnswerText,
        FmeaFailures.CutOff => kind == FmeaProposalKind.Manual ? AiService.ManualCutOffText : AiService.CutOffText,
        FmeaFailures.TooLong => TooLongText,
        FmeaFailures.Unreadable => UnreadableText,
        FmeaFailures.Refused => kind == FmeaProposalKind.Manual ? ManualReading.Refused : FmeaDraft.Refused,
        FmeaFailures.UsedUp => kind == FmeaProposalKind.Manual ? ManualUsedUpText : DraftUsedUpText,
        // A manual reading is refused as "manual readings are off" when the AI or their limit is off, at the press and at run time alike.
        FmeaFailures.Off => kind == FmeaProposalKind.Manual ? AiService.ManualsOff : AiService.SwitchedOff,
        FmeaFailures.NotSetUp => AiService.NotSetUp,
        FmeaFailures.FileMissing => FileMissingText,
        _ => key,
    };

    // ---------------- Reviewing ----------------

    /// <summary>"Add ticked" of a draft: the ticked open items become failure modes (<see cref="FmeaDraft.AddAsync"/>).</summary>
    private static async Task<IResult> AddModesAsync(Guid id, FmeaItemIdsInput input, CmmsDbContext db, CancellationToken ct)
    {
        var p = await db.FmeaProposals.FirstOrDefaultAsync(x => x.Id == id && x.Kind == FmeaProposalKind.Draft, ct);
        if (p is null) return Results.NotFound();
        if (p.Status != FmeaProposalStatus.Ready) return Refuse(StatusCodes.Status409Conflict, Translator.T(AlreadyHandled));
        return await FmeaDraft.AddAsync(p, input.ItemIds ?? [], db, ct);
    }

    /// <summary>"Add ticked" of a manual reading: the ticked open items become work templates (<see cref="ManualReading.AddAsync"/>).</summary>
    private static async Task<IResult> AddTemplatesAsync(Guid id, FmeaTemplateRowsInput input, CmmsDbContext db, CancellationToken ct)
    {
        var p = await db.FmeaProposals.FirstOrDefaultAsync(x => x.Id == id && x.Kind == FmeaProposalKind.Manual, ct);
        if (p is null) return Results.NotFound();
        if (p.Status != FmeaProposalStatus.Ready) return Refuse(StatusCodes.Status409Conflict, Translator.T(AlreadyHandled));
        var rows = (input.Rows ?? []).Select(r => new ManualAddRow(r.ItemId, r.Code ?? "", r.Name ?? "", r.FailureModeId, r.PageNumbers)).ToList();
        return await ManualReading.AddAsync(p, rows, db, ct);
    }

    /// <summary>
    /// The ticked open items are dismissed; the proposal is Closed when none is open. The proposal is saved with its items (its version checked), so of a
    /// dismiss and an add made at once on one proposal only the first succeeds: the other gets the add's 409.
    /// </summary>
    private static async Task<IResult> DismissAsync(Guid id, FmeaItemIdsInput input, CmmsDbContext db, CancellationToken ct)
    {
        var p = await db.FmeaProposals.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return Results.NotFound();
        if (p.Status != FmeaProposalStatus.Ready) return Refuse(StatusCodes.Status409Conflict, Translator.T(AlreadyHandled));
        var ids = input.ItemIds ?? [];
        var all = await db.FmeaProposalItems.Where(i => i.FmeaProposalId == p.Id).ToListAsync(ct);
        var ticked = all.Where(i => ids.Contains(i.Id) && i.State == FmeaItemState.Open).ToList();
        if (ticked.Count == 0) return Refuse(StatusCodes.Status400BadRequest, Translator.T(NothingToDismiss));
        foreach (var item in ticked) item.State = FmeaItemState.Dismissed;
        if (all.All(i => i.State != FmeaItemState.Open)) p.Status = FmeaProposalStatus.Closed;
        p.UpdatedAt = DateTimeOffset.UtcNow;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Refuse(StatusCodes.Status409Conflict, Translator.T(Changed)); }
        return Results.Ok(new { dismissed = ticked.Select(i => i.Id).ToList(), status = p.Status });
    }

    /// <summary>
    /// A failed proposal goes back to the queue from the start (no tries, no error, due now), as a new press: refused as one would be when the AI can't
    /// take it now or another of its kind is open for the category (draft) or manual, and the person who tried again is now the one it runs as.
    /// </summary>
    private static async Task<IResult> RetryAsync(Guid id, CmmsDbContext db, ITenantContext ctx, AiService ai, CancellationToken ct)
    {
        var p = await db.FmeaProposals.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return Results.NotFound();
        if (p.Status == FmeaProposalStatus.Closed) return Refuse(StatusCodes.Status409Conflict, Translator.T(AlreadyHandled));
        if (p.Status != FmeaProposalStatus.Failed) return Refuse(StatusCodes.Status409Conflict, Translator.T(OnlyFailed));
        if (await UnavailableAsync(ai, p.Kind, ct) is { } refused) return refused;
        if (await OpenAsync(db, p.Kind, p.AssetCategoryId, p.AttachmentId, ct))
            return Refuse(StatusCodes.Status409Conflict, Translator.T(p.Kind == FmeaProposalKind.Manual ? ManualOpen : DraftOpen));
        p.Status = FmeaProposalStatus.Queued;
        p.Attempts = 0;
        p.Error = null;
        p.NextTryAt = null;
        p.StartedAt = null;
        p.RequestedById = ctx.UserId;
        p.RequestedByName = Clip(ctx.UserName, 200);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Refuse(StatusCodes.Status409Conflict, Translator.T(Changed)); }
        return Results.Ok(new { id = p.Id });
    }

    /// <summary>A refusal with its (already translated) message.</summary>
    private static IResult Refuse(int status, string translated) => Results.Problem(title: translated, statusCode: status);

    private static string Clip(string? s, int max) => s is null ? "" : s.Length > max ? s[..max] : s;
}
