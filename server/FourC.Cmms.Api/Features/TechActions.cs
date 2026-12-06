using System.Text.Json;
using FourC.Cmms.Api.Features.Maps;
using FourC.Cmms.Api.Features.Qualifications;
using FourC.Cmms.Api.Features.Tools;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Maps;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Work;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Changes queued on a technician's phone. Each is applied with the same rules as the full app, at most once per id, and
/// answered "done" or "rejected" with the reason; only unexpected server errors answer 5xx (the phone then retries).
/// </summary>
public static partial class TechEndpoints
{
    /// <param name="UserId">Who queued the change on the phone. When someone else is signed in now, it is neither applied nor recorded.</param>
    public sealed record ActionInput(Guid ClientId, DateTimeOffset? At, string? Type, Guid? WorkOrderId, JsonElement Payload, Guid? UserId = null);
    public sealed record Answer(string Status, string? Message = null, string? Code = null);

    private sealed record TaskPayload(Guid TaskId, bool? IsDone, string? Reading, string? Remarks, bool Force = false, StepAnswer? Answer = null, decimal? Value = null,
        string? Text = null, Guid? MeterId = null);
    /// <summary>EmployeeId (0.11.0): a crew leader logging another technician's hours (needs "Log hours for others").</summary>
    private sealed record LaborPayload(DateOnly? WorkDate, decimal Hours, decimal OvertimeHours, string? Notes, Guid? EmployeeId = null);
    private sealed record CommentPayload(string? Body);
    private sealed record ReadingPayload(Guid MeterId, decimal Value, string? Note, bool Confirm = false);
    private sealed record StatusPayload(WorkOrderStatus Status, HoldReason? HoldReason, string? Note, string? CompletionNotes, string? CauseNotes, Guid? FailureCodeId,
        bool? AssetWasDown, decimal? DowntimeHours, Guid? CancelReasonId = null, Guid? RemedyId = null, Guid? SymptomId = null,
        bool? ClearSymptom = null);
    /// <summary>AssetIsDown: "The asset is down" (0.8.1); older app versions don't send it. The spot and chainage (0.42.0): the same.</summary>
    private sealed record RequestPayload(string? Title, string? Description, WorkPriority? Priority, Guid? AssetId, Guid? LocationId, Guid? SiteId, bool? AssetIsDown = null,
        Guid? RequestTypeId = null, Guid? SymptomId = null, double? Latitude = null, double? Longitude = null, decimal? ChainageFromKm = null, decimal? ChainageToKm = null);

    /// <summary>A part used on, returned from or issued to a job (0.11.0); a planned line's store is used when no store is given.</summary>
    private sealed record PartPayload(Guid PartId, Guid? StoreId, decimal Quantity, Guid? LineId = null, Guid? WorkOrderId = null);
    /// <summary>A request for more of a part on a job (0.34.0): the job's own line's store wins over StoreId; NeededBy defaults to the job's planned start, else today.</summary>
    private sealed record PartRequestPayload(Guid PartId, Guid? StoreId, decimal Quantity, DateOnly? NeededBy = null);
    private sealed record PartRequestCancelPayload(Guid RequestId);
    /// <summary>A delivery received against a purchase order line on the phone (0.11.0).</summary>
    private sealed record ReceivePayload(Guid PurchaseOrderId, Guid LineId, decimal Quantity, Guid? StoreId = null, string? BatchNumber = null, DateOnly? ExpiryDate = null);
    /// <summary>A serial unit fitted to one of the job's assets (0.24.0).</summary>
    private sealed record UnitFitPayload(Guid UnitId, Guid AssetId);
    /// <summary>A fitted unit taken off on the job (0.24.0): Store (the job's site's default store), Repair or Scrap.</summary>
    private sealed record UnitRemovePayload(Guid UnitId, string? Outcome, string? Note);
    /// <summary>A counted quantity for a stock count (0.11.0).</summary>
    private sealed record CountPayload(Guid CountId, Guid PartId, decimal Quantity);
    /// <summary>The asset's stop started or ended from a job (0.11.0); At = the time the technician chose, else when the change was made.</summary>
    private sealed record StopPayload(Guid? AssetId, DateTimeOffset? At, string? Reason);
    /// <summary>A PM task's steps added to a job's checklist (0.11.0).</summary>
    private sealed record PmTasksPayload(Guid PmTaskId);
    /// <summary>A lock going on, being checked or coming off an isolation row of the job (0.40.0); the lock number only when it goes on.</summary>
    private sealed record LockPayload(Guid IsolationId, string? LockNumber = null);
    /// <summary>"Set to my position" on an asset's or a location's place page (0.42.0): Kind "asset" or "location", the phone's fix and its accuracy.</summary>
    private sealed record PositionPayload(string Kind, Guid Id, double Latitude, double Longitude, int? AccuracyM);
    /// <summary>A check-in at the change's job (0.42.0): the phone's fix, used once for a distance and never kept.</summary>
    private sealed record CheckInPayload(double Latitude, double Longitude, int AccuracyM);
    private const string NewerPosition = "A newer position was saved; this one was not used.";
    /// <summary>A tool checked out to me (0.41.0), for a job when one is given (else the change's job); due back left out = 23:59 of the day.</summary>
    private sealed record ToolCheckoutPayload(Guid UnitId, Guid? WorkOrderId = null, DateTimeOffset? DueBackAt = null);
    /// <summary>A tool returned (0.41.0); a return queued before its checkout synced knows only the unit (F2). Hours left out = the default.</summary>
    private sealed record ToolReturnPayload(Guid? CheckoutId, Guid UnitId, decimal? Hours = null);
    /// <summary>A work order raised on the phone (0.11.0), by someone who may create work orders; assigned to them unless AssignToMe is false. With the spot and chainage (0.42.0) when sent.</summary>
    private sealed record WorkOrderPayload(string? Title, string? Description, WorkPriority? Priority, WorkType? Type, Guid? SiteId, Guid? LocationId, Guid? AssetId,
        bool? AssignToMe = null, Guid? SymptomId = null, double? Latitude = null, double? Longitude = null, decimal? ChainageFromKm = null, decimal? ChainageToKm = null);
    /// <summary>The phone manages a new job's spot and chainage (0.42.0) only when it sent any of them: true, else null (as an older app).</summary>
    private static bool? SpotSent(double? lat, double? lng, decimal? fromKm, decimal? toKm) =>
        lat is not null || lng is not null || fromKm is not null || toKm is not null ? true : null;
    /// <summary>A change that can't be applied; rolls back anything it did and is answered "rejected".</summary>
    private sealed class Rejected(string message, string? code = null) : Exception(message) { public string? Code { get; } = code; }

    internal static readonly HashSet<string> ImageTypes = ["image/jpeg", "image/png", "image/webp"];
    internal const long MaxImageBytes = 10 * 1024 * 1024;
    /// <summary>Videos and documents a technician can attach from the phone (0.11.0), by the type their file name gives.</summary>
    private static readonly HashSet<string> FileTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "video/mp4", "video/quicktime", "video/webm", "application/pdf", "application/msword", "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "application/vnd.ms-excel", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "text/plain", "text/csv",
    };
    private const long MaxFileBytes = 50 * 1024 * 1024;
    /// <summary>The longest step text a phone photo carries; a longer one is cut (the photo is never refused for it).</summary>
    private const int MaxStepText = 500;
    private const string RemovedStepNote = "Photo for a step that was removed";
    private const string RemovedStepNamedNote = "Photo for a step that was removed: {0}";
    private static readonly TimeSpan OldestChange = TimeSpan.FromDays(30);

    /// <summary>409 "otherUser": the change was queued by another person; the phone keeps it until they sign in again.</summary>
    private static IResult? OtherUser(Guid? queuedBy, ITenantContext ctx) =>
        queuedBy is { } q && q != ctx.UserId
            ? Results.Json(new Answer("otherUser", Translator.T("This change was made by someone else on this phone. It waits until they sign in again."), "otherUser"), statusCode: 409)
            : null;

    /// <summary>When the technician made the change, never later than now and never more than 30 days back.</summary>
    internal static DateTimeOffset Clamp(DateTimeOffset? at, DateTimeOffset now) =>
        at is not { } a || a > now ? now : a < now - OldestChange ? now - OldestChange : a;

    public static void MapTechActions(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/tech").WithTags("Technician app").RequireAuthorization();

        g.MapPost("/actions", async (HttpContext http, ActionInput input, CmmsDbContext db, ITenantContext ctx, PermissionService perms, EmailOutbox mail, AccessService access,
            IOptions<JsonOptions> json, Ai.AiService ai, IFileStorage storage, ILoggerFactory logs, IOptions<MapOptions> maps, CancellationToken ct) =>
        {
            if (input.ClientId == Guid.Empty || string.IsNullOrWhiteSpace(input.Type)) return Results.Problem(title: Translator.T("A change needs an id and a type."), statusCode: 400);
            await SyncHealth.TouchAsync(http, db, DateTimeOffset.UtcNow, ct); // once per call (0.42.0)
            if (OtherUser(input.UserId, ctx) is { } other) return other;
            var at = Clamp(input.At, DateTimeOffset.UtcNow);
            var allowed = await perms.GetAsync(ctx.UserId!.Value);
            return Results.Ok(await RunAsync(db, ctx, input.ClientId, input.Type!, at, () => ApplyAsync(db, ctx, mail, access, ai, storage, logs, maps.Value, allowed, json.Value.SerializerOptions, input, at, ct), ct));
        });

        g.MapPost("/files", async (HttpRequest req, CmmsDbContext db, ITenantContext ctx, PermissionService perms, IFileStorage storage, CancellationToken ct) =>
        {
            if (!req.HasFormContentType) return Results.Problem(title: Translator.T("Upload must be multipart/form-data."), statusCode: 400);
            var form = await req.ReadFormAsync(ct);
            if (!Guid.TryParse(form["clientId"], out var clientId) || clientId == Guid.Empty) return Results.Problem(title: Translator.T("A file needs an id."), statusCode: 400);
            if (OtherUser(Guid.TryParse(form["userId"], out var by) ? by : null, ctx) is { } other) return other;
            var at = Clamp(DateTimeOffset.TryParse(form["at"], out var a) ? a : null, DateTimeOffset.UtcNow);
            var kind = form["kind"].ToString();
            if (kind == "nameplate") // a photo of a nameplate reading (0.32.0): its own permission, not the work order's
            {
                var canRecord = await perms.GetAsync(ctx.UserId!.Value);
                return Results.Ok(await RunAsync(db, ctx, clientId, "nameplate.photo", at, () => NameplatePhotoAsync(db, ctx, storage, canRecord, form, ct), ct));
            }
            var signature = kind == "signature";
            // The sign-off of the job's removed locks (0.40.0): the drawn signature stamps every removed, unsigned lock with the queued time, on any status (C18).
            var signOff = signature && form["purpose"] == "isolations-removed";
            var document = kind == "file"; // a video or document (0.11.0)
            var allowed = await perms.GetAsync(ctx.UserId!.Value);
            return Results.Ok(await RunAsync(db, ctx, clientId, signOff ? "lockout.signoff" : signature ? "signature.add" : document ? "file.add" : "photo.add", at, async () =>
            {
                Require(allowed, Permissions.WorkOrdersExecute);
                var w = await WorkOrderAsync(db, Guid.TryParse(form["workOrderId"], out var wid) ? wid : null, ct);
                var file = form.Files.GetFile("file") ?? throw new Rejected("The file is missing.");
                var type = AttachmentEndpoints.ContentTypeOf(file.FileName, file.ContentType);
                if (file.Length == 0) throw new Rejected($"{file.FileName} is empty.");
                if (document)
                {
                    if (!FileTypes.Contains(type)) throw new Rejected($"{file.FileName} isn't a video or document the app can attach (MP4, MOV, WebM, PDF, Word, Excel, text).");
                    if (file.Length > MaxFileBytes) throw new Rejected($"{file.FileName} is larger than 50 MB.");
                }
                else
                {
                    if (!ImageTypes.Contains(type)) throw new Rejected($"{file.FileName} isn't a photo (JPEG, PNG or WebP).");
                    if (file.Length > MaxImageBytes) throw new Rejected($"{file.FileName} is larger than 10 MB.");
                }
                // A photo taken on a checklist step (0.13.0). When the step was removed meanwhile, the photo is kept on the work order with a
                // note naming the step (0.29.1); the phone sends the step's text with the photo, older phones don't.
                Guid? stepId = null;
                string? removedNote = null;
                if (Guid.TryParse(form["taskId"], out var taskId))
                {
                    if (await db.WorkOrderTasks.AnyAsync(t => t.Id == taskId && t.WorkOrderId == w.Id, ct)) stepId = taskId;
                    else
                    {
                        var stepText = form["stepText"].ToString().Clean();
                        if (stepText is { Length: > MaxStepText }) stepText = stepText[..MaxStepText];
                        removedNote = Translator.T(stepText is null ? RemovedStepNote : string.Format(RemovedStepNamedNote, stepText));
                    }
                }
                var att = await AttachmentEndpoints.SaveAttachmentAsync(db, storage, "WorkOrder", w.Id, file, ct);
                att.WorkOrderTaskId = stepId;
                if (removedNote is not null) att.Description = removedNote;
                if (signature)
                {
                    var by = form["signedBy"].ToString().Clean() ?? ctx.UserName;
                    att.IsSignature = true;
                    att.SignedBy = by is { Length: > 200 } ? by[..200] : by;
                    att.Description = $"Signature — {att.SignedBy}";
                }
                // A refused sign-off keeps no picture; a kept one is captioned "Locks removed — signed by …" and marked as the locks' record.
                await Housekeeping.SaveOrRemoveFileAsync(storage, att.StorageKey,
                    signOff ? () => Safety.Lockout.SignOffAsync(db, ctx, w.Id, att, at, ct) : () => db.SaveChangesAsync(ct), ct);
                return new Answer("done");
            }, ct));
        }).DisableAntiforgery().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxFileBytes + 2 * 1024 * 1024));
    }

    /// <summary>
    /// Runs a change once (see <see cref="RunOnceAsync"/>); the answer is said in the phone's language. Most answers are kept in English; a rejection
    /// from the checks (<see cref="Ensure"/>) and a <c>workorder.create</c> answer that carries the qualifications check's sentences (0.41.0) are kept
    /// already translated, sentence by sentence, in the language of the request that made them.
    /// </summary>
    private static async Task<Answer> RunAsync(CmmsDbContext db, ITenantContext ctx, Guid clientId, string type, DateTimeOffset at, Func<Task<Answer>> apply, CancellationToken ct)
    {
        var answer = await RunOnceAsync(db, ctx, clientId, type, at, apply, ct);
        return answer.Message is null ? answer : answer with { Message = Translator.T(answer.Message) };
    }

    /// <summary>
    /// Applies a change once per (user, client id): a repeat gets the stored answer. The change and its record commit together;
    /// a rejection rolls the change back and is recorded on its own, so a retry gets the same answer.
    /// </summary>
    private static async Task<Answer> RunOnceAsync(CmmsDbContext db, ITenantContext ctx, Guid clientId, string type, DateTimeOffset at, Func<Task<Answer>> apply, CancellationToken ct)
    {
        var userId = ctx.UserId!.Value;
        if (await PriorAsync(db, userId, clientId, ct) is { } prior) return prior;
        Answer answer;
        try
        {
            answer = await db.InTransactionAsync(async tk =>
            {
                db.ChangeTracker.Clear(); // may run again after a dropped connection: the change loads what it needs afresh (0.29.1)
                var result = await apply();
                db.TechActions.Add(Record(userId, clientId, type, at, result));
                await db.SaveChangesAsync(tk);
                return result;
            }, ct);
            return answer;
        }
        catch (Exception ex) when (ex is Rejected or DomainException or BadHttpRequestException)
        {
            db.ChangeTracker.Clear();
            answer = new Answer("rejected", ex.Message, (ex as Rejected)?.Code);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Someone else changed what this change writes to between its read and its save (a receipt of another line of the same order, 0.11.0-3): not
            // applied. If the other copy of this same change got in first, its answer stands; otherwise the answer is the "changed by someone else" refusal (0.29.1).
            db.ChangeTracker.Clear();
            if (await PriorAsync(db, userId, clientId, ct) is { } earlier) return earlier;
            answer = new Answer("rejected", "This record was changed by someone else. Reload it and try again.");
        }
        catch (DbUpdateException)
        {
            // The same change arrived twice at the same moment: the other copy was applied.
            db.ChangeTracker.Clear();
            return await PriorAsync(db, userId, clientId, ct) ?? throw new InvalidOperationException("Change neither applied nor recorded.");
        }
        try
        {
            db.TechActions.Add(Record(userId, clientId, type, at, answer));
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return await PriorAsync(db, userId, clientId, ct) ?? answer; }
        return answer;
    }

    private static async Task<Answer?> PriorAsync(CmmsDbContext db, Guid userId, Guid clientId, CancellationToken ct) =>
        await db.TechActions.AsNoTracking().Where(a => a.UserId == userId && a.ClientId == clientId).Select(a => new Answer(a.Status, a.Message, a.Code)).FirstOrDefaultAsync(ct);

    private static TechAction Record(Guid userId, Guid clientId, string type, DateTimeOffset at, Answer a) => new()
    {
        UserId = userId, ClientId = clientId, Type = type.Length > 40 ? type[..40] : type, Status = a.Status, Code = a.Code,
        Message = a.Message is { Length: > 2000 } m ? m[..2000] : a.Message, At = at, ReceivedAt = DateTimeOffset.UtcNow,
    };

    private static void Require(HashSet<string> allowed, string permission)
    {
        if (!allowed.Contains(permission)) throw new Rejected("You don't have permission to do this.");
    }

    /// <summary>The store a part change uses: the one sent, else its planned line's, else the job site's default store.</summary>
    private static async Task<Guid> StoreOfAsync(CmmsDbContext db, WorkOrder w, PartPayload p, CancellationToken ct)
    {
        if (p.StoreId is { } given) return given;
        if (p.LineId is { } lineId && await db.WorkOrderParts.Where(l => l.Id == lineId && l.WorkOrderId == w.Id).Select(l => l.StoreId).FirstOrDefaultAsync(ct) is { } lineStore)
            return lineStore;
        return await db.Sites.AllSites().Where(s => s.Id == w.SiteId).Select(s => s.Settings.DefaultStoreId).FirstOrDefaultAsync(ct) ?? throw new Rejected("Choose the store.");
    }

    private static async Task<WorkOrder> WorkOrderAsync(CmmsDbContext db, Guid? id, CancellationToken ct) =>
        (id is { } wid ? await db.WorkOrders.FirstOrDefaultAsync(w => w.Id == wid, ct) : null) ?? throw new Rejected("This work order no longer exists.");

    private static T Read<T>(JsonElement payload, JsonSerializerOptions options)
    {
        try { return payload.Deserialize<T>(options) ?? throw new Rejected("This change is empty."); }
        catch (JsonException) { throw new Rejected("This change couldn't be read."); }
    }

    /// <summary>A refused check rejects the change with every message, each translated on its own (a permit and a lock sentence both show, 0.40.0).</summary>
    private static void Ensure(Validator v)
    {
        if (!v.IsValid) throw new Rejected(string.Join(" ", v.Messages.Select(m => Translator.T(m))));
    }

    private static async Task<Answer> ApplyAsync(CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, AccessService access, Ai.AiService ai, IFileStorage storage, ILoggerFactory logs,
        MapOptions maps, HashSet<string> allowed, JsonSerializerOptions options, ActionInput input, DateTimeOffset at, CancellationToken ct)
    {
        switch (input.Type)
        {
            case "task.update":
            {
                Require(allowed, Permissions.WorkOrdersExecute);
                var w = await WorkOrderAsync(db, input.WorkOrderId, ct);
                RequireNotClosed(w);
                var p = Read<TaskPayload>(input.Payload, options);
                var t = await db.WorkOrderTasks.FirstOrDefaultAsync(x => x.Id == p.TaskId && x.WorkOrderId == w.Id, ct) ?? throw new Rejected("This checklist step was removed.");
                if (!p.Force && t.UpdatedAt is { } changed && changed > at && t.UpdatedById != ctx.UserId)
                    throw new Rejected($"Changed by {t.UpdatedByName ?? "someone else"} at {await LocalTimeAsync(db, changed, ct)}.", "conflict");
                if (p.Reading is { Length: > 100 }) throw new Rejected("Reading can be at most 100 characters.");
                if (p.Remarks is { Length: > 2000 }) throw new Rejected("Remarks can be at most 2000 characters.");
                var settings = (await db.Tenants.AsNoTracking().FirstAsync(x => x.Id == db.CurrentTenantId, ct)).Settings;
                Ensure(await Checklists.AnswerAsync(db, ctx, mail, settings, w, t,
                    new Checklists.StepChange(p.IsDone, p.Answer, p.Value, p.Text, p.MeterId, p.Reading, p.Remarks, Confirm: true), at, ct));
                await db.SaveChangesAsync(ct);
                return new Answer("done");
            }
            case "labor.add":
            {
                Require(allowed, Permissions.WorkOrdersExecute);
                var w = await WorkOrderAsync(db, input.WorkOrderId, ct);
                RequireNotClosed(w);
                var p = Read<LaborPayload>(input.Payload, options);
                var me = await EmployeeAsync(db, ctx, ct) ?? throw new Rejected("Your account isn't linked to an employee.");
                var who = me.EmployeeId;
                if (p.EmployeeId is { } other && other != me.EmployeeId)
                {
                    // A crew leader logs another technician's hours (0.11.0): with the right, or as the lead of the job's team for its crew (0.41.0).
                    if (!allowed.Contains(Permissions.WorkOrdersLogForOthers) && !await Qualifications.Crews.LeadMayLogAsync(db, w.Id, me.EmployeeId, other, ct))
                        throw new Rejected("You don't have permission to do this.");
                    if (!await db.Employees.AnyAsync(e => e.Id == other && e.IsActive, ct)) throw new Rejected("Choose an active person.");
                    who = other;
                }
                // Like the changes themselves: hours for the last 30 days (a day of slack for time zones), never for days to come.
                var day = DateOnly.FromDateTime(at.UtcDateTime);
                var workDate = p.WorkDate ?? day;
                if (workDate < day.AddDays(-OldestChange.Days) || workDate > day.AddDays(1))
                    throw new Rejected("The work date must be within the last 30 days.");
                var (v, _) = await WorkOrderEndpoints.AddLaborAsync(db, ctx, w.Id,
                    new WorkOrderEndpoints.LaborInput(who, workDate, p.Hours, p.OvertimeHours, p.Notes), ct, at);
                Ensure(v);
                await db.SaveChangesAsync(ct);
                return new Answer("done");
            }
            case "comment.add":
            {
                Require(allowed, Permissions.WorkOrdersView);
                var w = await WorkOrderAsync(db, input.WorkOrderId, ct);
                Ensure(WorkOrderEndpoints.AddComment(db, ctx, w.Id, Read<CommentPayload>(input.Payload, options).Body, at));
                await db.SaveChangesAsync(ct);
                return new Answer("done");
            }
            case "reading.add":
            {
                Require(allowed, Permissions.MetersRecord);
                var p = Read<ReadingPayload>(input.Payload, options);
                var meter = await db.Meters.FirstOrDefaultAsync(m => m.Id == p.MeterId, ct) ?? throw new Rejected("This meter no longer exists.");
                var (v, _) = await PmEndpoints.RecordReadingAsync(db, ctx, mail, meter, new PmEndpoints.ReadingInput(p.Value, at, p.Note, p.Confirm), ct);
                Ensure(v);
                return new Answer("done");
            }
            case "status.change":
                return await ChangeStatusAsync(db, ctx, mail, allowed, Read<StatusPayload>(input.Payload, options), input.WorkOrderId, at, ct);
            case "part.use":
            case "part.return":
            {
                Require(allowed, Permissions.WorkOrdersExecute);
                var w = await WorkOrderAsync(db, input.WorkOrderId, ct);
                RequireNotClosed(w);
                var p = Read<PartPayload>(input.Payload, options);
                var store = await StoreOfAsync(db, w, p, ct);
                if (input.Type == "part.return")
                {
                    Require(allowed, Permissions.InventoryTransact);
                    await PhoneStock.ReturnAsync(db, ctx, w, p.PartId, store, p.Quantity, at, ct);
                    return new Answer("done");
                }
                // Someone who can't take parts from the store asks for them instead (the store keeper issues them).
                var note = allowed.Contains(Permissions.InventoryTransact)
                    ? await PhoneStock.UseAsync(db, ctx, w, p.PartId, store, p.Quantity, at, ct)
                    : await PhoneStock.AskAsync(db, ctx, w, p.PartId, store, p.Quantity, input.ClientId.ToString(), ct);
                return new Answer("done", note);
            }
            case "part.request":
            {
                Require(allowed, Permissions.WorkOrdersExecute);
                var w = await WorkOrderAsync(db, input.WorkOrderId, ct);
                RequireNotClosed(w);
                var p = Read<PartRequestPayload>(input.Payload, options);
                await PartRequests.RequestAsync(db, ctx, w, p.PartId, p.StoreId, p.Quantity, p.NeededBy, input.ClientId.ToString(), ct);
                await db.SaveChangesAsync(ct);
                return new Answer("done");
            }
            case "part.request.cancel":
            {
                Require(allowed, Permissions.WorkOrdersExecute);
                var cancel = Read<PartRequestCancelPayload>(input.Payload, options);
                // A closed or cancelled job can't be changed, so its requests can't be taken back either (a missing request is answered by CancelAsync).
                if (await db.PartRequests.Where(r => r.Id == cancel.RequestId).Select(r => (Guid?)r.WorkOrderId).FirstOrDefaultAsync(ct) is { } requestJob)
                    RequireNotClosed(await WorkOrderAsync(db, requestJob, ct));
                await PartRequests.CancelAsync(db, ctx, cancel.RequestId, ct);
                await db.SaveChangesAsync(ct);
                return new Answer("done");
            }
            case "stock.issue":
            {
                Require(allowed, Permissions.InventoryTransact);
                var p = Read<PartPayload>(input.Payload, options);
                var w = await WorkOrderAsync(db, p.WorkOrderId ?? input.WorkOrderId, ct);
                RequireNotClosed(w);
                var store = p.StoreId ?? throw new Rejected("Choose the store.");
                return new Answer("done", await PhoneStock.UseAsync(db, ctx, w, p.PartId, store, p.Quantity, at, ct));
            }
            case "po.receive":
            {
                Require(allowed, Permissions.PurchasingReceive);
                var p = Read<ReceivePayload>(input.Payload, options);
                // Serial parts need a serial number per piece (0.24.0), entered on the web.
                if (await db.PurchaseOrderLines.AnyAsync(l => l.Id == p.LineId && db.Parts.Any(x => x.Id == l.PartId && x.IsSerialTracked), ct))
                    throw new Rejected("Receive serial parts on the web, where their serial numbers are entered.");
                var day = Sla.LocalDay(at, Sla.Zone((await SlaQueries.SettingsAsync(db, ct)).TimeZone));
                await PurchasingEndpoints.ReceiveCoreAsync(db, ctx, mail, p.PurchaseOrderId,
                    new PurchasingEndpoints.ReceiveInput(day, null, [new PurchasingEndpoints.ReceiveLine(p.LineId, p.Quantity, p.StoreId, p.BatchNumber, p.ExpiryDate)]), day, ct);
                return new Answer("done");
            }
            case "unit.fit":
            case "unit.remove":
            {
                Require(allowed, Permissions.WorkOrdersExecute);
                Require(allowed, Permissions.InventoryTransact);
                var w = await WorkOrderAsync(db, input.WorkOrderId, ct);
                RequireNotClosed(w);
                var assets = await SerialUnitEndpoints.WorkOrderAssetsAsync(db, w, ct);
                if (input.Type == "unit.fit")
                {
                    var p = Read<UnitFitPayload>(input.Payload, options);
                    if (!assets.Contains(p.AssetId)) throw new Rejected("Choose an asset of this work order.");
                    var target = await db.Assets.AllSites().FirstOrDefaultAsync(a => a.Id == p.AssetId, ct) ?? throw new Rejected("Choose an asset of this work order.");
                    var unit = await db.Assets.AllSites().FirstOrDefaultAsync(a => a.Id == p.UnitId && a.PartId != null, ct) ?? throw new Rejected("This unit no longer exists.");
                    await SerialUnits.FitAsync(db, ctx, unit, target, w, countHours: true, null, at, ct);
                }
                else
                {
                    var p = Read<UnitRemovePayload>(input.Payload, options);
                    var outcome = SerialUnitEndpoints.OutcomeOf(p.Outcome) ?? throw new Rejected("Choose what happens to the unit.");
                    var unit = await db.Assets.AllSites().FirstOrDefaultAsync(a => a.Id == p.UnitId && a.PartId != null, ct) ?? throw new Rejected("This unit no longer exists.");
                    if (unit.ParentAssetId is not { } parent || !assets.Contains(parent)) throw new Rejected("This unit isn't fitted to this work order's asset.");
                    Guid? store = null;
                    if (outcome == UnitOutcome.Store)
                        store = (await db.Sites.AllSites().AsNoTracking().Where(x => x.Id == w.SiteId).Select(x => x.Settings).FirstAsync(ct)).DefaultStoreId
                                ?? throw new Rejected("This job's site has no default store.");
                    await SerialUnits.RemoveAsync(db, ctx, unit, w, outcome, store, p.Note, at, ct);
                }
                await db.SaveChangesAsync(ct);
                return new Answer("done");
            }
            case "count.line":
            {
                // Counting needs the stock permission, as creating and posting a count does on the web (0.29.1).
                Require(allowed, Permissions.InventoryTransact);
                var p = Read<CountPayload>(input.Payload, options);
                await StockCountEndpoints.CountLineAsync(db, ctx, p.CountId, p.PartId, p.Quantity, at, ct);
                await db.SaveChangesAsync(ct);
                return new Answer("done");
            }
            case "downtime.start":
            case "downtime.end":
            {
                Require(allowed, Permissions.WorkOrdersExecute);
                var w = await WorkOrderAsync(db, input.WorkOrderId, ct);
                RequireNotClosed(w);
                var p = Read<StopPayload>(input.Payload, options);
                var asset = p.AssetId ?? w.AssetId ?? throw new Rejected("Choose the asset.");
                if (!await db.Assets.AnyAsync(a => a.Id == asset, ct)) throw new Rejected("Asset not found.");
                if (p.At > DateTimeOffset.UtcNow.AddMinutes(1)) throw new Rejected("The time can't be in the future.");
                var when = p.At ?? at;
                if (input.Type == "downtime.end")
                {
                    if (!await Downtime.EndOpenAsync(db, ctx, asset, when, ct)) throw new Rejected("The asset isn't down.");
                    await db.SaveChangesAsync(ct);
                    return new Answer("done");
                }
                var already = await db.DowntimeEvents.AnyAsync(e => e.AssetId == asset && e.EndedAt == null, ct);
                var stop = await Downtime.StartOrJoinAsync(db, asset, when, p.Reason ?? w.Title, FourC.Cmms.Core.Assets.DowntimeSource.WorkOrder, w.Number, ct);
                // The job is about this stop: completing it ends the stop (as "The asset is down" on the web).
                if (w.AssetId == asset && w.DowntimeEventId is null) { w.DowntimeEventId = stop.Id; w.AssetWasDown = true; }
                await db.SaveChangesAsync(ct);
                return new Answer("done", already ? "The asset is already down." : null);
            }
            case "tasks.fromPm":
            {
                Require(allowed, Permissions.WorkOrdersExecute);
                var w = await WorkOrderAsync(db, input.WorkOrderId, ct);
                RequireNotClosed(w);
                var p = Read<PmTasksPayload>(input.Payload, options);
                var steps = await db.PmTaskSteps.AsNoTracking().Where(s => s.PmTaskId == p.PmTaskId).OrderBy(s => s.Sequence).ToListAsync(ct);
                if (steps.Count == 0 && !await db.PmTasks.AnyAsync(t => t.Id == p.PmTaskId, ct)) throw new Rejected("This checklist no longer exists.");
                var next = (await db.WorkOrderTasks.Where(t => t.WorkOrderId == w.Id).MaxAsync(t => (int?)t.Sequence, ct) ?? 0) + 1;
                foreach (var step in steps) db.WorkOrderTasks.Add(StepCopy.ToWorkOrder(step, w.Id, next++, null));
                await Checklists.ResolveMetersAsync(db, w, ct);
                await db.SaveChangesAsync(ct);
                return new Answer("done");
            }
            case "workorder.create":
            {
                Require(allowed, Permissions.WorkOrdersCreate);
                var p = Read<WorkOrderPayload>(input.Payload, options);
                var site = p.SiteId ?? (p.AssetId is { } aid ? await db.Assets.Where(x => x.Id == aid).Select(x => (Guid?)x.SiteId).FirstOrDefaultAsync(ct) : null)
                           ?? (p.LocationId is { } lid ? await db.Locations.Where(x => x.Id == lid).Select(x => (Guid?)x.SiteId).FirstOrDefaultAsync(ct) : null)
                           ?? throw new Rejected("Choose where the work is.");
                var me = await EmployeeAsync(db, ctx, ct);
                // A symptom picked offline is accepted even if made inactive since (0.14.0).
                if (await Codes.CheckAsync(db.Symptoms, p.SymptomId, null, Codes.UnknownSymptom, ct, anyState: true) is { } badSymptom) throw new Rejected(badSymptom);
                var woInput = new WorkOrderEndpoints.WorkOrderInput(p.Title ?? "", p.Description, p.Type ?? WorkType.Corrective, p.Priority ?? WorkPriority.Medium, site, p.LocationId,
                    p.AssetId, null, p.AssignToMe != false && me is not null ? [me.EmployeeId] : null, null, null, null, null, SymptomId: p.SymptomId,
                    // The spot and chainage (0.42.0): managed only when the app sent any of them, so older apps' changes are what they were.
                    Latitude: p.Latitude, Longitude: p.Longitude, ChainageFromKm: p.ChainageFromKm, ChainageToKm: p.ChainageToKm,
                    ManagesSpot: SpotSent(p.Latitude, p.Longitude, p.ChainageFromKm, p.ChainageToKm));
                Ensure(await WorkOrderEndpoints.ValidateAsync(woInput, db, ct));
                // Isolation points of the asset's safety plan left out for being on another site are said in the answer (0.40.0, B6).
                var skipped = 0;
                // Made in the background (0.41.0, B1): "me" without a qualification a permit type of the job needs is left off, and the answer says so.
                var qualifications = QualificationOutcome.None;
                await WorkOrderEndpoints.CreateAsync(db, ctx, woInput, null, ct, mail: mail, raisedAt: at, note: "Created on the phone",
                    onSafetyCopy: r => skipped = r.SkippedOffSite, check: CheckMode.Background, onQualifications: o => qualifications = o);
                var skippedText = skipped > 0 ? string.Format(FourC.Cmms.Core.Safety.PermitGate.Skipped, skipped) : null;
                if (qualifications.LeftOff.Count == 0 && qualifications.Warnings.Count == 0) return new Answer("done", skippedText);
                // Several sentences: each in the phone's language on its own, then joined (as Ensure does), so none is split or translated twice.
                return new Answer("done", string.Join(" ", new[] { skippedText }.OfType<string>().Concat(qualifications.LeftOff).Concat(qualifications.Warnings)
                    .Select(m => Translator.T(m))));
            }
            case "request.create":
            {
                Require(allowed, Permissions.RequestsCreate);
                var p = Read<RequestPayload>(input.Payload, options);
                var site = p.SiteId ?? (p.AssetId is { } aid ? await db.Assets.Where(x => x.Id == aid).Select(x => (Guid?)x.SiteId).FirstOrDefaultAsync(ct) : null)
                           ?? (p.LocationId is { } lid ? await db.Locations.Where(x => x.Id == lid).Select(x => (Guid?)x.SiteId).FirstOrDefaultAsync(ct) : null)
                           ?? throw new Rejected("Choose where the problem is.");
                var (v, _) = await WorkRequestEndpoints.CreateAsync(db, ctx, mail, access, new WorkRequestEndpoints.RequestInput(p.Title ?? "", p.Description, site, p.LocationId, p.AssetId,
                    p.Priority ?? WorkPriority.Medium, WorkType.Corrective, null, null, null, null, AssetIsDown: p.AssetIsDown == true, RequestTypeId: p.RequestTypeId, SymptomId: p.SymptomId,
                    Latitude: p.Latitude, Longitude: p.Longitude, ChainageFromKm: p.ChainageFromKm, ChainageToKm: p.ChainageToKm,
                    ManagesSpot: SpotSent(p.Latitude, p.Longitude, p.ChainageFromKm, p.ChainageToKm)),
                    ct, raisedAt: at, fromPhone: true);
                Ensure(v);
                return new Answer("done");
            }
            case "nameplate.read":
                return await NameplateReadAsync(db, ctx, ai, allowed, Read<ReadPayload>(input.Payload, options), ct);
            case "nameplate.save":
                return await NameplateSaveAsync(db, ctx, allowed, Read<SavePayload>(input.Payload, options), ct);
            case "nameplate.retry":
                return await NameplateRetryAsync(db, ctx, ai, allowed, Read<ReadingIdPayload>(input.Payload, options), ct);
            case "nameplate.discard":
                return await NameplateDiscardAsync(db, storage, ctx, ai, logs, allowed, Read<ReadingIdPayload>(input.Payload, options), ct);
            // Lock-out (0.40.0) at the time it really happened: a lock goes on open work only; its check and removal are recorded on any status (C18).
            case "lockout.apply":
            {
                Require(allowed, Permissions.WorkOrdersExecute);
                var w = await WorkOrderAsync(db, input.WorkOrderId, ct);
                RequireNotClosed(w);
                var p = Read<LockPayload>(input.Payload, options);
                return new Answer("done", await Safety.Lockout.ApplyAsync(db, ctx, w.Id, p.IsolationId, p.LockNumber, at, ct));
            }
            case "lockout.verify":
            case "lockout.remove":
            {
                Require(allowed, Permissions.WorkOrdersExecute);
                var w = await WorkOrderAsync(db, input.WorkOrderId, ct);
                var p = Read<LockPayload>(input.Payload, options);
                if (input.Type == "lockout.verify") await Safety.Lockout.VerifyAsync(db, ctx, w.Id, p.IsolationId, at, ct);
                else await Safety.Lockout.RemoveAsync(db, ctx, w.Id, p.IsolationId, at, ct);
                return new Answer("done");
            }
            // Tools (0.41.0) at the time it really happened: out to me, and back. ToolDesk saves; a return that someone else's beat is done all the same.
            case "tool.checkout":
            {
                Require(allowed, Permissions.InventoryTransact);
                var p = Read<ToolCheckoutPayload>(input.Payload, options);
                var me = await EmployeeAsync(db, ctx, ct) ?? throw new Rejected("Your account isn't linked to an employee.");
                await ToolDesk.CheckOutAsync(db, ctx, p.UnitId,
                    new CheckoutInput(me.EmployeeId, p.WorkOrderId ?? input.WorkOrderId, p.DueBackAt, null), at, ct);
                return new Answer("done");
            }
            case "tool.return":
            {
                Require(allowed, Permissions.InventoryTransact);
                var p = Read<ToolReturnPayload>(input.Payload, options);
                try
                {
                    var outcome = p.CheckoutId is { } checkoutId
                        ? await ToolDesk.ReturnAsync(db, ctx, checkoutId, new ReturnInput(p.Hours, null, null), at, ct)
                        : await ToolDesk.ReturnWithoutIdAsync(db, ctx, p.UnitId, p.Hours, at, ct);
                    return new Answer("done", outcome.Note);
                }
                catch (ToolReturnedException e)
                {
                    return new Answer("done", string.Format(ToolRules.AlreadyReturned, e.By, e.At));
                }
            }
            case "position.set":
            {
                // 0.42.0 (D14): accepted whatever the maps switch says. A fix older than the saved position is answered "done" and not used.
                var p = Read<PositionPayload>(input.Payload, options);
                var isAsset = p.Kind == "asset";
                if (!isAsset && p.Kind != "location") throw new Rejected("Not found.");
                Require(allowed, isAsset ? Permissions.AssetsEdit : Permissions.LocationsManage);
                var asset = isAsset ? await db.Assets.FirstOrDefaultAsync(x => x.Id == p.Id, ct) : null;
                var place = isAsset ? null : await db.Locations.FirstOrDefaultAsync(x => x.Id == p.Id, ct);
                if (asset is null && place is null) throw new Rejected("Not found.");
                if (p.AccuracyM is not { } accuracy || accuracy < 0) throw new Rejected("This change couldn't be read.");
                if (Geo.GpsProblem(accuracy) is { } rough) throw new Rejected(rough);
                if (Geo.Problems(p.Latitude, p.Longitude).FirstOrDefault() is { Message: { } problem }) throw new Rejected(problem);
                var stored = asset is not null
                    ? new PositionFields(asset.PositionSource, asset.PositionAccuracyM, asset.PositionSetAt)
                    : new PositionFields(place!.PositionSource, place.PositionAccuracyM, place.PositionSetAt);
                if (stored.SetAt > at) return new Answer("done", NewerPosition);
                var (oldLat, oldLng) = asset is not null ? (asset.Latitude, asset.Longitude) : (place!.Latitude, place.Longitude);
                var set = PositionRules.ManagedPosition(stored, oldLat, oldLng, p.Latitude, p.Longitude, PositionSource.Gps, (short)accuracy) with { SetAt = at };
                if (asset is not null)
                {
                    (asset.Latitude, asset.Longitude) = (p.Latitude, p.Longitude);
                    (asset.PositionSource, asset.PositionAccuracyM, asset.PositionSetAt) = set;
                }
                else
                {
                    (place!.Latitude, place.Longitude) = (p.Latitude, p.Longitude);
                    (place.PositionSource, place.PositionAccuracyM, place.PositionSetAt) = set;
                }
                await db.SaveChangesAsync(ct);
                return new Answer("done");
            }
            case "checkin.add":
            {
                // 0.42.0 (D14): the fix gives one distance and is then dropped; CheckIns keeps no position and nothing here logs the payload.
                Require(allowed, Permissions.WorkOrdersExecute);
                var p = Read<CheckInPayload>(input.Payload, options);
                return await CheckIns.AddAsync(db, ctx, maps, input.WorkOrderId, p.Latitude, p.Longitude, p.AccuracyM, at, ct);
            }
            default:
                throw new Rejected($"This app version sent a change the server doesn't know ({input.Type}). Update the app.");
        }
    }

    private static void RequireNotClosed(WorkOrder w)
    {
        if (w.Status is WorkOrderStatus.Closed or WorkOrderStatus.Cancelled)
            throw new Rejected($"This work order is {(w.Status == WorkOrderStatus.Closed ? "closed" : "cancelled")}, so it can't be changed.");
    }

    private static async Task<Answer> ChangeStatusAsync(CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, HashSet<string> allowed, StatusPayload p, Guid? workOrderId,
        DateTimeOffset at, CancellationToken ct)
    {
        Require(allowed, Permissions.WorkOrdersExecute);
        if (p.Status is not (WorkOrderStatus.InProgress or WorkOrderStatus.OnHold or WorkOrderStatus.Completed or WorkOrderStatus.Cancelled))
            throw new Rejected("The phone can start, hold, complete or cancel work only.");
        // Cancelling (0.11.0): as on the web — the close permission, and the reason the organization asks for.
        if (p.Status == WorkOrderStatus.Cancelled && !allowed.Contains(Permissions.WorkOrdersClose)) throw new Rejected("You can't cancel work orders.");
        var w = await WorkOrderAsync(db, workOrderId, ct);
        if (p.Status == WorkOrderStatus.Completed && w.Status is WorkOrderStatus.Completed or WorkOrderStatus.Closed)
        {
            // Two technicians completed it offline: keep what the second one wrote instead of making them type it again.
            if (p.CompletionNotes.Clean() is not { } notes) return new Answer("done", "This job was already completed.");
            Ensure(WorkOrderEndpoints.AddComment(db, ctx, w.Id, $"Completion notes from {ctx.UserName}: {notes}", at));
            await db.SaveChangesAsync(ct);
            return new Answer("done", "This job was already completed; your notes were added as a comment.");
        }
        if (p.Status is WorkOrderStatus.InProgress or WorkOrderStatus.OnHold && w.Status is WorkOrderStatus.Completed or WorkOrderStatus.Closed)
            throw new Rejected($"This work order was already {Words(w.Status)}, so it wasn't reopened. Ask the office if it needs more work.");
        if (w.Status == p.Status)
        {
            // Already so (another phone or the office did it): keep the note the technician typed instead of dropping it.
            if (p.Status == WorkOrderStatus.OnHold && p.Note.Clean() is { } note)
            {
                var why = p.HoldReason is { } hr ? $" ({Words(hr)})" : "";
                Ensure(WorkOrderEndpoints.AddComment(db, ctx, w.Id, $"Hold note from {ctx.UserName}{why}: {note}", at));
                await db.SaveChangesAsync(ct);
            }
            return new Answer("done");
        }
        if (WorkOrderWorkflow.RequiresClosePermission(w.Status, p.Status) && !allowed.Contains(Permissions.WorkOrdersClose))
            throw new Rejected("You can't reopen closed or cancelled work orders.");
        if (!WorkOrderWorkflow.CanTransition(w.Status, p.Status))
            throw new Rejected($"This work order is now {Words(w.Status)}, so it can't be {Words(p.Status)}.");
        var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings;
        var completed = p.Status == WorkOrderStatus.Completed;
        var input = new WorkOrderEndpoints.StatusInput(p.Status, p.HoldReason, p.Note, p.CompletionNotes, p.CauseNotes, p.FailureCodeId, p.AssetWasDown, p.DowntimeHours,
            // When the technician started (offline) or, on completion, never later than when they finished.
            ActualStart: p.Status == WorkOrderStatus.InProgress || (completed && w.StartedAt > at) ? at : null, ActualEnd: completed ? at : null, At: at,
            CancelReasonId: p.CancelReasonId, RemedyId: p.RemedyId, SymptomId: p.SymptomId, ClearSymptom: p.ClearSymptom);
        Ensure(await WorkOrderEndpoints.ChangeStatusAsync(db, ctx, mail, settings, w, input, ct, fromPhone: true));
        await db.SaveChangesAsync(ct);
        return new Answer("done");
    }

    private static string Words(HoldReason r) => System.Text.RegularExpressions.Regex.Replace(r.ToString(), "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();

    private static string Words(WorkOrderStatus s) => s switch
    {
        WorkOrderStatus.InProgress => "in progress", WorkOrderStatus.OnHold => "on hold", _ => s.ToString().ToLowerInvariant(),
    };

    internal static async Task<string> LocalTimeAsync(CmmsDbContext db, DateTimeOffset at, CancellationToken ct)
    {
        var zone = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings.TimeZone;
        try { return TimeZoneInfo.ConvertTime(at, TimeZoneInfo.FindSystemTimeZoneById(zone)).ToString("d MMM HH:mm"); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return at.ToString("d MMM HH:mm") + " UTC"; }
    }
}
