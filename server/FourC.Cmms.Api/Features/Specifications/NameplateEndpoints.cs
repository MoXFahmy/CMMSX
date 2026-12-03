using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Specifications;

/// <summary>
/// A nameplate reading as a reader sees it (0.32.0): its photos in the order they were sent, the proposal relabelled in the reader's
/// language (null until Ready), the failure's message (translated), and whether this reader may discard it.
/// </summary>
public sealed record NameplateReadingView(Guid Id, Guid AssetId, NameplateStatus Status, IReadOnlyList<Guid> PhotoIds, Proposal? Proposal, string? Failure,
    bool CanDiscard, DateTimeOffset CreatedAt, string RequestedByName, Guid? ClientId = null);

/// <summary>Who may do what with nameplate readings (0.32.0, spec section 3 "Who" and "Whose reading").</summary>
internal static class NameplateAccess
{
    /// <summary>Reading, checking, retrying and saving: "Edit assets" or "Record nameplates".</summary>
    public static bool CanRecord(IReadOnlySet<string> perms) => perms.Contains(Permissions.AssetsEdit) || perms.Contains(Permissions.AssetsNameplate);

    /// <summary>Discarding: the person who pressed, or someone who may edit assets.</summary>
    public static bool MayDiscard(NameplateReading r, Guid? userId, IReadOnlySet<string> perms) =>
        (userId is { } u && r.RequestedById == u) || perms.Contains(Permissions.AssetsEdit);
}

/// <summary>How a reading's proposal is stored in <see cref="NameplateReading.ProposalJson"/> (the worker writes it, the view reads it).</summary>
public static class NameplateProposalJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize(Proposal proposal) => JsonSerializer.Serialize(proposal, Options);

    public static Proposal? Deserialize(string? json) => string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<Proposal>(json, Options);
}

/// <summary>
/// Nameplate readings (0.32.0): the upload that queues one, its view, an asset's waiting readings, retry and discard. Nothing here asks
/// Claude or counts against the allowance: the worker does that. Every endpoint needs "Edit assets" or "Record nameplates" (403), then
/// an asset the person can see (404, a reading's asset for a reading).
/// </summary>
public static class NameplateEndpoints
{
    public const int MaxPhotos = 3;
    public const long MaxPhotoBytes = 10 * 1024 * 1024;
    public const string OneToThree = "A reading takes 1 to 3 photos.";
    public const string AlreadyClosed = "This reading was already saved or discarded.";
    public const string OnlyFailed = "Only a failed reading can be tried again.";
    public const string PhotosRefused = "These photos couldn't be sent to the AI assistant. Take new photos and read the nameplate again.";

    /// <summary>Readings still waiting for someone: queued, being read, ready to check, or failed.</summary>
    private static readonly NameplateStatus[] Waiting = [NameplateStatus.Queued, NameplateStatus.Reading, NameplateStatus.Ready, NameplateStatus.Failed];

    /// <summary>Row fields that are the asset's own columns; any other field is a custom field key.</summary>
    private static readonly HashSet<string> OwnFields = ["brand", "model", "serial"];

    public static void MapNameplateEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/assets/{id:guid}/nameplate-readings", UploadAsync).WithTags("Nameplate readings").RequireAuthorization().DisableAntiforgery()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxPhotos * MaxPhotoBytes + 2 * 1024 * 1024));
        api.MapGet("/assets/{id:guid}/nameplate-readings", ListAsync).WithTags("Nameplate readings").RequireAuthorization();
        api.MapGet("/nameplate-readings/{id:guid}", ViewAsync).WithTags("Nameplate readings").RequireAuthorization();
        api.MapPost("/nameplate-readings/{id:guid}/retry", async (Guid id, CmmsDbContext db, ITenantContext ctx, PermissionService permissions, AiService ai, CancellationToken ct) =>
            await RetryAsync(db, ctx, ai, id, await PermsAsync(permissions, ctx), ct)).WithTags("Nameplate readings").RequireAuthorization();
        api.MapPost("/nameplate-readings/{id:guid}/discard", async (Guid id, CmmsDbContext db, IFileStorage storage, ITenantContext ctx, PermissionService permissions, AiService ai,
            ILoggerFactory logs, CancellationToken ct) => await DiscardAsync(db, storage, ctx, ai, logs, id, await PermsAsync(permissions, ctx), ct))
            .WithTags("Nameplate readings").RequireAuthorization();
        api.MapPost("/nameplate-readings/{id:guid}/save", async (Guid id, NameplateSaveInput input, CmmsDbContext db, ITenantContext ctx, PermissionService permissions, CancellationToken ct) =>
            await NameplateSave.SaveAsync(db, ctx, id, input, await PermsAsync(permissions, ctx), ct)).WithTags("Nameplate readings").RequireAuthorization();
    }

    /// <summary>
    /// 1 to 3 photos (multipart <c>photos</c>) of an asset's plate: checked in this order (access, the readings' switch and allowance, the count,
    /// each photo's type from its first bytes, each size), stored as the asset's attachments linked to a new Queued reading. Answers 201 { id }.
    /// </summary>
    private static async Task<IResult> UploadAsync(Guid id, HttpRequest req, CmmsDbContext db, IFileStorage storage, ITenantContext ctx, PermissionService permissions,
        AiService ai, ILoggerFactory logs, CancellationToken ct)
    {
        if (!NameplateAccess.CanRecord(await PermsAsync(permissions, ctx))) return Results.Forbid();
        if (!await AssetVisibleAsync(db, id, ct)) return Results.NotFound();
        if (await UnavailableAsync(ai, ct) is { } refused) return refused;
        if (!req.HasFormContentType) return Refuse(StatusCodes.Status400BadRequest, Translator.T("Upload must be multipart/form-data."));
        IReadOnlyList<IFormFile> photos;
        try { photos = (await req.ReadFormAsync(ct)).Files.GetFiles("photos"); }
        // A multipart body with no part in it can't be read as a form: no photos. (Too large stays the server's 413.)
        catch (Exception e) when (e is InvalidDataException || (e is IOException && e is not BadHttpRequestException)) { photos = []; }
        if (photos.Count is < 1 or > MaxPhotos) return Refuse(StatusCodes.Status400BadRequest, Translator.T(OneToThree));
        // The stored type is what the file is (a later step sends the photos to Claude, which takes only these three).
        var types = new List<string>(photos.Count);
        foreach (var photo in photos)
        {
            if (await PhotoTypeAsync(photo, ct) is not { } type)
                return Refuse(StatusCodes.Status400BadRequest, Translator.T($"{Path.GetFileName(photo.FileName)} isn't a photo (JPEG, PNG or WebP)."));
            types.Add(type);
        }
        if (photos.FirstOrDefault(p => p.Length > MaxPhotoBytes) is { } large)
            return Refuse(StatusCodes.Status400BadRequest, Translator.T($"{Path.GetFileName(large.FileName)} is larger than 10 MB."));

        var reading = new NameplateReading
        {
            AssetId = id, Status = NameplateStatus.Queued, RequestedById = ctx.UserId, RequestedByName = Clip(ctx.UserName, 200),
        };
        db.NameplateReadings.Add(reading);
        var keys = new List<string>(photos.Count);
        try
        {
            var stamp = DateTimeOffset.UtcNow;
            for (var i = 0; i < photos.Count; i++)
            {
                var att = await AttachmentEndpoints.SaveAttachmentAsync(db, storage, "Asset", id, photos[i], ct);
                keys.Add(att.StorageKey);
                att.ContentType = types[i];
                att.NameplateReadingId = reading.Id; // hidden from the asset's attachments until the reading is saved
                att.CreatedAt = stamp.AddTicks(i);    // one save stamps them alike; the view keeps the order they were sent in
            }
        }
        catch
        {
            await RemoveFilesAsync(storage, keys, logs.CreateLogger(typeof(NameplateEndpoints)), CancellationToken.None);
            throw;
        }
        await Housekeeping.SaveOrRemoveFilesAsync(storage, keys, () => db.SaveChangesAsync(ct), ct);
        return Results.Created($"/api/nameplate-readings/{reading.Id}", new { reading.Id });
    }

    /// <summary>The asset's readings still waiting (queued, being read, ready, failed), newest first.</summary>
    private static async Task<IResult> ListAsync(Guid id, CmmsDbContext db, ITenantContext ctx, PermissionService permissions, AiService ai, CancellationToken ct)
    {
        var perms = await PermsAsync(permissions, ctx);
        if (!NameplateAccess.CanRecord(perms)) return Results.Forbid();
        if (!await AssetVisibleAsync(db, id, ct)) return Results.NotFound();
        var readings = await db.NameplateReadings.AsNoTracking().Where(r => r.AssetId == id && Waiting.Contains(r.Status))
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).ToListAsync(ct);
        return Results.Ok(await ViewsAsync(db, ai, readings, ctx.UserId, perms, ct));
    }

    private static async Task<IResult> ViewAsync(Guid id, CmmsDbContext db, ITenantContext ctx, PermissionService permissions, AiService ai, CancellationToken ct)
    {
        var perms = await PermsAsync(permissions, ctx);
        if (!NameplateAccess.CanRecord(perms)) return Results.Forbid();
        var r = await db.NameplateReadings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null || !await AssetVisibleAsync(db, r.AssetId, ct)) return Results.NotFound();
        return Results.Ok((await ViewsAsync(db, ai, [r], ctx.UserId, perms, ct))[0]);
    }

    /// <summary>
    /// A failed reading back to the queue (another press, so the switch and allowance are checked again, and it is now the retrier's), its tries from the start.
    /// The web's retry and the phone's <c>nameplate.retry</c> (ruling R35) both run this.
    /// </summary>
    internal static async Task<IResult> RetryAsync(CmmsDbContext db, ITenantContext ctx, AiService ai, Guid id, IReadOnlySet<string> perms, CancellationToken ct)
    {
        if (!NameplateAccess.CanRecord(perms)) return Results.Forbid();
        var r = await db.NameplateReadings.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null || !await AssetVisibleAsync(db, r.AssetId, ct)) return Results.NotFound();
        if (Closed(r.Status)) return Refuse(StatusCodes.Status409Conflict, Translator.T(AlreadyClosed));
        if (r.Status != NameplateStatus.Failed) return Refuse(StatusCodes.Status409Conflict, Translator.T(OnlyFailed));
        if (await UnavailableAsync(ai, ct) is { } refused) return refused;
        r.Status = NameplateStatus.Queued;
        r.Tries = 0;
        r.NextTryAt = null;
        r.Failure = null;
        // Another press: the worker runs as the person who pressed last (ruling R13), so a reading someone else started is now the retrier's.
        r.RequestedById = ctx.UserId;
        r.RequestedByName = Clip(ctx.UserName, 200);
        await db.SaveChangesAsync(ct);
        return Results.Ok((await ViewsAsync(db, ai, [r], ctx.UserId, perms, ct))[0]);
    }

    /// <summary>
    /// Discards a reading that isn't closed: the person who pressed, or someone who may edit assets. Its photos go (rows and files); the reading stays as Discarded.
    /// The web's discard and the phone's <c>nameplate.discard</c> (ruling R35) both run this. On the phone it runs inside the change's transaction: should the
    /// commit fail after the files went, the phone sends the change again and the reading is discarded then.
    /// </summary>
    internal static async Task<IResult> DiscardAsync(CmmsDbContext db, IFileStorage storage, ITenantContext ctx, AiService ai, ILoggerFactory logs, Guid id,
        IReadOnlySet<string> perms, CancellationToken ct)
    {
        if (!NameplateAccess.CanRecord(perms)) return Results.Forbid();
        var r = await db.NameplateReadings.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null || !await AssetVisibleAsync(db, r.AssetId, ct)) return Results.NotFound();
        if (!NameplateAccess.MayDiscard(r, ctx.UserId, perms)) return Results.Forbid();
        if (Closed(r.Status)) return Refuse(StatusCodes.Status409Conflict, Translator.T(AlreadyClosed));
        var keys = await MarkDiscardedAsync(db, db.Attachments, [r], ctx.UserId, DateTimeOffset.UtcNow, ct);
        await db.SaveChangesAsync(ct);
        // Once the rows are gone nothing points at the files: they go even if the caller has left.
        await RemoveFilesAsync(storage, keys, logs.CreateLogger(typeof(NameplateEndpoints)), CancellationToken.None);
        return Results.Ok((await ViewsAsync(db, ai, [r], ctx.UserId, perms, ct))[0]);
    }

    /// <summary>
    /// Marks the readings Discarded (by <paramref name="by"/>, at <paramref name="at"/>) and removes their photos' rows from the context, not yet
    /// saved; a photo already made a nameplate photo stays. Returns the removed photos' storage keys, to delete once the change is saved.
    /// </summary>
    internal static async Task<List<string>> MarkDiscardedAsync(CmmsDbContext db, IQueryable<Attachment> attachments, IReadOnlyList<NameplateReading> readings, Guid? by,
        DateTimeOffset at, CancellationToken ct)
    {
        var ids = readings.Select(r => r.Id).ToList();
        var photos = await attachments.Where(a => a.NameplateReadingId != null && ids.Contains(a.NameplateReadingId.Value) && !a.IsNameplate).ToListAsync(ct);
        db.Attachments.RemoveRange(photos);
        foreach (var r in readings)
        {
            r.Status = NameplateStatus.Discarded;
            r.ClosedById = by;
            r.ClosedAt = at;
        }
        return photos.Select(p => p.StorageKey).ToList();
    }

    /// <summary>Deletes stored files one by one; a file that can't be deleted is left (logged by error type) and the rest still go.</summary>
    internal static async Task RemoveFilesAsync(IFileStorage storage, IEnumerable<string> keys, ILogger? log, CancellationToken ct)
    {
        foreach (var key in keys)
        {
            try { await storage.DeleteAsync(key, ct); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log?.LogWarning("A nameplate photo's file was left in storage ({Error})", e.GetType().Name);
            }
        }
    }

    /// <summary>The readings as their reader sees them: photos, the proposal relabelled from the current field definitions, the failure's message.</summary>
    internal static async Task<List<NameplateReadingView>> ViewsAsync(CmmsDbContext db, AiService ai, IReadOnlyList<NameplateReading> readings, Guid? userId,
        IReadOnlySet<string> perms, CancellationToken ct)
    {
        if (readings.Count == 0) return [];
        var ids = readings.Select(r => r.Id).ToList();
        var photos = (await db.Attachments.AsNoTracking().Where(a => a.NameplateReadingId != null && ids.Contains(a.NameplateReadingId.Value))
                .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Select(a => new { a.Id, Reading = a.NameplateReadingId!.Value }).ToListAsync(ct))
            .ToLookup(a => a.Reading, a => a.Id);
        var proposals = readings.ToDictionary(r => r.Id, r => NameplateProposalJson.Deserialize(r.ProposalJson));
        var keys = proposals.Values.OfType<Proposal>().SelectMany(p => p.Rows).Select(row => row.Field).Where(f => !OwnFields.Contains(f)).Distinct().ToList();
        var fields = keys.Count == 0 ? [] : (await db.CustomFields.AsNoTracking().Where(c => c.EntityType == "Asset" && keys.Contains(c.Key)).ToListAsync(ct))
            .GroupBy(c => c.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        // The used-up message names this month's limit and renewal date; asked only when a reading failed that way.
        var allowance = readings.Any(r => r.Failure == NameplateFailures.UsedUp) ? await ai.ReadingsStatusAsync(ct) : null;
        var arabic = Translator.CurrentLanguage == "ar";
        return readings.Select(r => new NameplateReadingView(r.Id, r.AssetId, r.Status, photos[r.Id].ToList(),
            proposals[r.Id] is { } p ? Relabel(p, fields, arabic) : null, FailureText(r.Failure, allowance),
            !Closed(r.Status) && NameplateAccess.MayDiscard(r, userId, perms), r.CreatedAt, r.RequestedByName, r.ClientId)).ToList();
    }

    /// <summary>
    /// The proposal with each row's label for this reader, whatever language the reading was made in: Brand, Model and Serial number
    /// translated; a custom field's current label (its Arabic label for an Arabic reader, when it has one). A field removed since keeps its stored label.
    /// </summary>
    internal static Proposal Relabel(Proposal p, IReadOnlyDictionary<string, CustomFieldDefinition> fields, bool arabic) => p with
    {
        Rows = p.Rows.Select(row => row with
        {
            Label = row.Field switch
            {
                "brand" => Translator.T("Brand"),
                "model" => Translator.T("Model"),
                "serial" => Translator.T("Serial number"),
                _ when fields.TryGetValue(row.Field, out var f) => arabic && !string.IsNullOrWhiteSpace(f.LabelAr) ? f.LabelAr! : f.Label,
                _ => row.Label,
            },
        }).ToList(),
    };

    /// <summary>A failure key's message in the reader's language; an unknown key is shown as it is.</summary>
    private static string? FailureText(string? key, AiReadingsStatus? allowance) => key switch
    {
        null => null,
        NameplateFailures.NoPlate => Translator.T("No nameplate found in the photos"),
        NameplateFailures.Unreadable => Translator.T("Couldn't read the plate"),
        NameplateFailures.NoAnswer => Translator.T("The AI assistant didn't answer"),
        NameplateFailures.Refused => Translator.T(PhotosRefused),
        NameplateFailures.UsedUp => UsedUpText(allowance!),
        NameplateFailures.Off => Translator.T(AiService.ReadingsOff),
        _ => key,
    };

    /// <summary>"This month's nameplate readings (N) are used up. They renew on …", as <see cref="AiService"/> words it, in the reader's language.</summary>
    private static string UsedUpText(AiReadingsStatus r) => Translator.T(string.Format(AiService.ReadingsUsedUp, r.Limit, Translator.Date(r.RenewsOn)));

    /// <summary>
    /// Why a press can't go ahead now, or null: AI not set up on the server, readings off (AI switched off or the readings' limit 0), or this
    /// month's readings used up. Checked before photos are accepted, so most refusals come at once (the worker's call is the real count).
    /// </summary>
    private static async Task<IResult?> UnavailableAsync(AiService ai, CancellationToken ct)
    {
        if (await UnavailableReasonAsync(ai, ct) is not { } why) return null;
        return why.Status == StatusCodes.Status429TooManyRequests ? Refuse(why.Status, Translator.T(why.English)) : AiEndpoints.Problem(why.Status, why.English);
    }

    /// <summary>
    /// The same check as <see cref="UnavailableAsync"/> as a status and the message in English (the phone's actions are worded and translated on the way out), or null.
    /// </summary>
    internal static async Task<(int Status, string English)?> UnavailableReasonAsync(AiService ai, CancellationToken ct)
    {
        var s = await ai.StatusAsync(ct);
        if (s.Readings.Available) return null;
        if (!s.Configured) return (StatusCodes.Status409Conflict, AiService.NotSetUp);
        if (!s.Enabled || s.Readings.Limit == 0) return (StatusCodes.Status409Conflict, AiService.ReadingsOff);
        return (StatusCodes.Status429TooManyRequests, string.Format(AiService.ReadingsUsedUp, s.Readings.Limit, Translator.Date(s.Readings.RenewsOn)));
    }

    /// <summary>JPEG, PNG or WebP by the file's first bytes (what the file is, whatever its name or the browser says), else null.</summary>
    internal static async Task<string?> PhotoTypeAsync(IFormFile file, CancellationToken ct)
    {
        var head = new byte[12];
        await using var s = file.OpenReadStream();
        var n = await s.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        return PhotoType(head.AsSpan(0, n));
    }

    internal static string? PhotoType(ReadOnlySpan<byte> head) =>
        head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF ? "image/jpeg"
        : head.Length >= 8 && head[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
        : head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8) ? "image/webp"
        : null;

    internal static bool Closed(NameplateStatus s) => s is NameplateStatus.Saved or NameplateStatus.Discarded;

    internal static async Task<bool> AssetVisibleAsync(CmmsDbContext db, Guid assetId, CancellationToken ct) =>
        await db.Assets.AnyAsync(a => a.Id == assetId, ct) && await SiteAccess.VisibleAsync(db, "Asset", assetId, ct);

    internal static async Task<IReadOnlySet<string>> PermsAsync(PermissionService permissions, ITenantContext ctx) =>
        ctx.UserId is { } userId ? await permissions.GetAsync(userId) : new HashSet<string>();

    /// <summary>A refusal with its (already translated) message.</summary>
    internal static IResult Refuse(int status, string translated) => Results.Problem(title: translated, statusCode: status);

    private static string Clip(string? s, int max) => s is null ? "" : s.Length > max ? s[..max] : s;
}

/// <summary>
/// Readings nobody saved or discarded within 30 days are discarded and their photos removed (0.32.0, spec section 3 "Old readings"). Run once a
/// day by <see cref="PlatformJobs"/> over every organization, on a context bound to none (as <c>CodeCheckRunWorker</c>'s root queries are).
/// </summary>
public static class NameplateCleanup
{
    public static readonly TimeSpan KeepOpen = TimeSpan.FromDays(30);
    private const int Batch = 200;

    /// <summary>Discards the open readings made before <paramref name="now"/> less 30 days, in batches; returns how many. Saved readings are never touched.</summary>
    public static async Task<int> RunAsync(CmmsDbContext db, IFileStorage storage, DateTimeOffset now, CancellationToken ct, ILogger? log = null)
    {
        var before = now - KeepOpen;
        var discarded = 0;
        while (true)
        {
            var old = await db.NameplateReadings.IgnoreQueryFilters()
                .Where(r => !r.IsDeleted && r.Status != NameplateStatus.Saved && r.Status != NameplateStatus.Discarded && r.CreatedAt < before)
                .OrderBy(r => r.CreatedAt).Take(Batch).ToListAsync(ct);
            if (old.Count == 0) break;
            var keys = await NameplateEndpoints.MarkDiscardedAsync(db, db.Attachments.IgnoreQueryFilters(), old, null, now, ct);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            await NameplateEndpoints.RemoveFilesAsync(storage, keys, log, CancellationToken.None); // the rows are gone: the files must go too
            discarded += old.Count;
            if (old.Count < Batch) break;
        }
        return discarded;
    }
}
