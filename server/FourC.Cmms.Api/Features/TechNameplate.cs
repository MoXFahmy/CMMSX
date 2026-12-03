using System.Text.Json;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Api.Features.Specifications;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Services;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Nameplate readings from the phone (0.32.0): the photos of a press (a Draft reading the phone names with its own id), the press itself
/// (<c>nameplate.read</c>, Draft to Queued), saving the checked values (<c>nameplate.save</c>), trying a failed reading again or discarding it
/// (<c>nameplate.retry</c>, <c>nameplate.discard</c>, ruling R35) and the phone's list of its waiting readings.
/// Every refusal is thrown as <see cref="Rejected"/> before anything is written, so nothing is left half-done.
/// </summary>
public static partial class TechEndpoints
{
    private sealed record ReadPayload(Guid ReadingClientId);
    private sealed record SavePayload(Guid ReadingId, List<SaveValue>? Values, string? AlsoOnPlate);
    private sealed record ReadingIdPayload(Guid ReadingId);

    private const string ReadingGone = "This reading no longer exists.";
    private const string ReadingOtherAsset = "This reading belongs to another asset.";
    private const string ReadingAlreadySent = "This reading was already sent to be read.";

    /// <summary>The readings a phone keeps: the person's own that are queued, being read, ready or failed.</summary>
    private static readonly NameplateStatus[] Waiting = [NameplateStatus.Queued, NameplateStatus.Reading, NameplateStatus.Ready, NameplateStatus.Failed];

    /// <summary>
    /// One photo of a press: creates the Draft reading the phone named (<c>readingClientId</c>) on the first one and attaches the photo to the asset,
    /// hidden until the reading is saved. At most 3 photos; the allowance is not asked here (ruling R19), only when the press is sent.
    /// </summary>
    private static async Task<Answer> NameplatePhotoAsync(CmmsDbContext db, ITenantContext ctx, IFileStorage storage, HashSet<string> allowed, IFormCollection form, CancellationToken ct)
    {
        if (!NameplateAccess.CanRecord(allowed)) throw new Rejected("You don't have permission to do this.");
        if (!Guid.TryParse(form["assetId"], out var assetId) || !Guid.TryParse(form["readingClientId"], out var pressId) || pressId == Guid.Empty)
            throw new Rejected("This change couldn't be read.");
        if (!await NameplateEndpoints.AssetVisibleAsync(db, assetId, ct)) throw new Rejected("Asset not found.");
        var file = form.Files.GetFile("file") ?? throw new Rejected("The file is missing.");
        var name = Path.GetFileName(file.FileName);
        if (file.Length == 0) throw new Rejected($"{name} is empty.");
        var type = await NameplateEndpoints.PhotoTypeAsync(file, ct) ?? throw new Rejected($"{name} isn't a photo (JPEG, PNG or WebP).");
        if (file.Length > NameplateEndpoints.MaxPhotoBytes) throw new Rejected($"{name} is larger than 10 MB.");

        var reading = await db.NameplateReadings.FirstOrDefaultAsync(r => r.ClientId == pressId, ct);
        if (reading is null)
        {
            reading = new NameplateReading
            {
                AssetId = assetId, Status = NameplateStatus.Draft, ClientId = pressId, RequestedById = ctx.UserId, RequestedByName = Clip(ctx.UserName, 200),
            };
            db.NameplateReadings.Add(reading);
        }
        else
        {
            if (reading.RequestedById != ctx.UserId) throw new Rejected("You don't have permission to do this.");
            if (reading.AssetId != assetId) throw new Rejected(ReadingOtherAsset);
            if (NameplateEndpoints.Closed(reading.Status)) throw new Rejected(NameplateEndpoints.AlreadyClosed);
            if (reading.Status != NameplateStatus.Draft) throw new Rejected(ReadingAlreadySent);
            // A repeat of a photo already attached never gets here (the change's id is answered from the record), so each one is a new photo.
            if (await db.Attachments.CountAsync(a => a.NameplateReadingId == reading.Id, ct) >= NameplateEndpoints.MaxPhotos) throw new Rejected(NameplateEndpoints.OneToThree);
        }

        var att = await AttachmentEndpoints.SaveAttachmentAsync(db, storage, "Asset", assetId, file, ct);
        att.ContentType = type; // what the file is, from its first bytes
        att.NameplateReadingId = reading.Id; // hidden from the asset's attachments until the reading is saved
        await Housekeeping.SaveOrRemoveFileAsync(storage, att.StorageKey, () => db.SaveChangesAsync(ct), ct);
        return new Answer("done");
    }

    /// <summary>The press: a Draft with at least one photo goes to the queue if readings are available. A repeat send of one already past Draft changes nothing (ruling R20).</summary>
    private static async Task<Answer> NameplateReadAsync(CmmsDbContext db, ITenantContext ctx, AiService ai, HashSet<string> allowed, ReadPayload p, CancellationToken ct)
    {
        if (!NameplateAccess.CanRecord(allowed)) throw new Rejected("You don't have permission to do this.");
        var reading = p.ReadingClientId == Guid.Empty ? null : await db.NameplateReadings.FirstOrDefaultAsync(r => r.ClientId == p.ReadingClientId, ct);
        if (reading is null) throw new Rejected(NameplateEndpoints.OneToThree);
        if (!await NameplateEndpoints.AssetVisibleAsync(db, reading.AssetId, ct)) throw new Rejected("Asset not found.");
        if (NameplateEndpoints.Closed(reading.Status)) throw new Rejected(NameplateEndpoints.AlreadyClosed);
        if (reading.Status != NameplateStatus.Draft) return new Answer("done");
        if (reading.RequestedById != ctx.UserId) throw new Rejected("You don't have permission to do this.");
        if (!await db.Attachments.AnyAsync(a => a.NameplateReadingId == reading.Id, ct)) throw new Rejected(NameplateEndpoints.OneToThree);
        if (await NameplateEndpoints.UnavailableReasonAsync(ai, ct) is { } why) throw new Rejected(why.English);
        reading.Status = NameplateStatus.Queued;
        return new Answer("done");
    }

    /// <summary>Saves the checked values as the web does; any refusal (a reading saved on the web first included) is a rejected change with its message.</summary>
    private static async Task<Answer> NameplateSaveAsync(CmmsDbContext db, ITenantContext ctx, HashSet<string> allowed, SavePayload p, CancellationToken ct) =>
        Outcome(await NameplateSave.SaveAsync(db, ctx, p.ReadingId, new NameplateSaveInput(p.Values ?? [], p.AlsoOnPlate), allowed, ct));

    /// <summary>A failed reading back to the queue, as the web's Retry does (another press: it is now this person's).</summary>
    private static async Task<Answer> NameplateRetryAsync(CmmsDbContext db, ITenantContext ctx, AiService ai, HashSet<string> allowed, ReadingIdPayload p, CancellationToken ct) =>
        Outcome(await NameplateEndpoints.RetryAsync(db, ctx, ai, p.ReadingId, allowed, ct));

    /// <summary>Discards a reading and its photos, as the web's Discard does.</summary>
    private static async Task<Answer> NameplateDiscardAsync(CmmsDbContext db, IFileStorage storage, ITenantContext ctx, AiService ai, ILoggerFactory logs, HashSet<string> allowed,
        ReadingIdPayload p, CancellationToken ct) =>
        Outcome(await NameplateEndpoints.DiscardAsync(db, storage, ctx, ai, logs, p.ReadingId, allowed, ct));

    /// <summary>
    /// A web answer as the phone's: 2xx is done; anything else is a rejected change with the server's message (ruling R21), never done.
    /// Thrown, so whatever the refused call wrote is rolled back with the change.
    /// </summary>
    private static Answer Outcome(IResult result)
    {
        var status = result is IStatusCodeHttpResult { StatusCode: { } code } ? code : result is ForbidHttpResult ? StatusCodes.Status403Forbidden : StatusCodes.Status200OK;
        if (status is >= 200 and < 300) return new Answer("done");
        throw new Rejected(status switch
        {
            StatusCodes.Status403Forbidden => "You don't have permission to do this.",
            StatusCodes.Status404NotFound => ReadingGone,
            _ => RefusalMessage(result) ?? "This change couldn't be applied.",
        });
    }

    /// <summary>The message a refusal carries (already in the reader's language): a problem's title, or a validation problem's first error.</summary>
    private static string? RefusalMessage(IResult result) => result is IValueHttpResult { Value: var v }
        ? v switch
        {
            Microsoft.AspNetCore.Http.HttpValidationProblemDetails vp => vp.Errors.Values.SelectMany(m => m).FirstOrDefault() ?? vp.Title,
            Microsoft.AspNetCore.Mvc.ProblemDetails pd => pd.Title,
            _ => null,
        }
        : null;

    /// <summary>The phone's own waiting readings on assets it can see, newest first.</summary>
    private static async Task<IResult> NameplateReadingsAsync(CmmsDbContext db, ITenantContext ctx, PermissionService permissions, AiService ai, CancellationToken ct)
    {
        var perms = await NameplateEndpoints.PermsAsync(permissions, ctx);
        if (!NameplateAccess.CanRecord(perms)) return Results.Forbid();
        var mine = await db.NameplateReadings.AsNoTracking().Where(r => r.RequestedById == ctx.UserId && Waiting.Contains(r.Status))
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).ToListAsync(ct);
        // Readings have no site filter of their own: each one's asset must be one the person can see.
        var assets = mine.Select(r => r.AssetId).Distinct().ToList();
        var visible = await db.Assets.AsNoTracking().Where(a => assets.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct);
        var shown = new List<NameplateReading>();
        foreach (var r in mine)
            if (visible.Contains(r.AssetId) && await NameplateEndpoints.AssetVisibleAsync(db, r.AssetId, ct)) shown.Add(r);
        return Results.Ok(await NameplateEndpoints.ViewsAsync(db, ai, shown, ctx.UserId, perms, ct));
    }

    private static string Clip(string? s, int max) => s is null ? "" : s.Length > max ? s[..max] : s;
}
