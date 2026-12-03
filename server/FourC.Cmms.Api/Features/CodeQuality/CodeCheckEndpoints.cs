using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.CodeQuality;

/// <summary>What the work order's detail shows of its code check (null when it has none, or it is cleared).</summary>
public sealed record CodeCheckDto(CodeCheckStatus Status, List<CodeCheckReason> Reasons, CodeCheckSource Source, DateTimeOffset FlaggedAt, DateTimeOffset? ReviewedAt, string? ReviewedByName)
{
    public static CodeCheckDto? From(WorkOrderCodeCheck? row) =>
        row is null or { Status: CodeCheckStatus.Cleared } ? null : new CodeCheckDto(row.Status, row.Reasons, row.Source, row.FlaggedAt, row.ReviewedAt, row.ReviewedByName);
}

/// <summary>A supervisor's decision on a work order's codes (0.31.0): correct them, or confirm them as they are. Null clears a code.</summary>
public sealed record CodesInput(Guid? SymptomId, Guid? CauseId, Guid? RemedyId);

/// <summary>A past check run as the settings page shows it (0.31.0). <c>Counts</c> is the number of jobs per reason.</summary>
public sealed record CodeCheckRunDto(Guid Id, CodeCheckRunMode Mode, CodeCheckRunStatus Status, string RequestedByName, DateTimeOffset RequestedAt,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, int Total, Dictionary<CodeCheckReason, int> Counts, string? Error)
{
    public static CodeCheckRunDto From(CodeCheckRun r) =>
        new(r.Id, r.Mode, r.Status, r.RequestedByName, r.RequestedAt, r.StartedAt, r.FinishedAt, r.Total, r.Counts, r.Error);
}

/// <summary>
/// A supervisor's review of finished work's codes: correct them, confirm one, confirm many (<c>workorders.close</c>). And the past 12 months
/// check: an administrator queues a count, then the flagging (<c>settings.manage</c>); <see cref="CodeCheckRunWorker"/> does the runs.
/// </summary>
public static class CodeCheckEndpoints
{
    public const string OnlyFinished = "Only completed or closed work can have its codes corrected here.";
    public const string NothingToConfirm = "There is nothing to confirm on this work order.";
    public const string CheckOff = "The code check is off for this organization.";
    public const string AlreadyRunning = "A check is already running.";
    public const string ChooseMode = "Choose to count the jobs or to flag them.";

    private sealed record ConfirmInput(Guid[]? Ids);

    private sealed record RunInput(CodeCheckRunMode Mode);

    public static void Map(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/work-orders").WithTags("Work orders");

        // Corrects the three codes of completed or closed work without reopening it. It records the decision; it does not re-run the rules.
        g.MapPut("/{id:guid}/codes", async (Guid id, CodesInput input, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var w = await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (w is null) return Results.NotFound();
            if (w.Status is not (WorkOrderStatus.Completed or WorkOrderStatus.Closed)) return Results.Problem(title: Translator.T(OnlyFinished), statusCode: 409);
            var v = new Validator();
            if (await Codes.CheckAsync(db.Symptoms, input.SymptomId, w.SymptomId, Codes.UnknownSymptom, ct) is { } symptom) v.Add("symptomId", symptom);
            if (await Codes.CheckAsync(db.FailureCodes, input.CauseId, w.FailureCodeId, Codes.UnknownCause, ct) is { } cause) v.Add("failureCodeId", cause);
            if (await Codes.CheckAsync(db.Remedies, input.RemedyId, w.RemedyId, Codes.UnknownRemedy, ct) is { } remedy) v.Add("remedyId", remedy);
            if (!v.IsValid) return v.Problem();

            var now = DateTimeOffset.UtcNow;
            (w.SymptomId, w.FailureCodeId, w.RemedyId) = (input.SymptomId, input.CauseId, input.RemedyId);
            var row = await db.WorkOrderCodeChecks.FirstOrDefaultAsync(x => x.WorkOrderId == id, ct);
            if (row is null)
            {
                row = new WorkOrderCodeCheck { TenantId = w.TenantId, WorkOrderId = id, Source = CodeCheckSource.Manual, FlaggedAt = now };
                db.WorkOrderCodeChecks.Add(row);
            }
            Review(row, w, CodeCheckStatus.Changed, ctx, now);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { w.Id, w.SymptomId, CauseId = w.FailureCodeId, w.RemedyId, CodeCheck = CodeCheckDto.From(row) });
        }).RequirePermission(Permissions.WorkOrdersClose);

        g.MapPost("/{id:guid}/code-check/confirm", async (Guid id, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var w = await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (w is null) return Results.NotFound();
            var row = await db.WorkOrderCodeChecks.FirstOrDefaultAsync(x => x.WorkOrderId == id && x.Status == CodeCheckStatus.Flagged, ct);
            if (row is null) return Results.Problem(title: Translator.T(NothingToConfirm), statusCode: 409);
            Review(row, w, CodeCheckStatus.Confirmed, ctx, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { w.Id, CodeCheck = CodeCheckDto.From(row) });
        }).RequirePermission(Permissions.WorkOrdersClose);

        g.MapPost("/code-check/confirm", async (ConfirmInput input, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var ids = Bulk.Ids(input.Ids, "work orders");
            var orders = await db.WorkOrders.Where(w => ids.Contains(w.Id)).OrderBy(w => w.Number).ToListAsync(ct);
            var rows = (await db.WorkOrderCodeChecks.Where(c => ids.Contains(c.WorkOrderId)).ToListAsync(ct)).ToDictionary(c => c.WorkOrderId);
            var now = DateTimeOffset.UtcNow;
            var skipped = new List<BulkSkip>();
            var confirmed = 0;
            foreach (var w in orders)
            {
                // Only finished work is on the list; a job reopened and then cancelled is skipped.
                if (w.Status is WorkOrderStatus.Completed or WorkOrderStatus.Closed && rows.GetValueOrDefault(w.Id) is { Status: CodeCheckStatus.Flagged } row) { Review(row, w, CodeCheckStatus.Confirmed, ctx, now); confirmed++; }
                else skipped.Add(new BulkSkip(w.Id, w.Number, "Nothing to confirm."));
            }
            skipped.AddRange(ids.Except(orders.Select(o => o.Id)).Select(missing => new BulkSkip(missing, "", "Not found.")));
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { Confirmed = confirmed, Skipped = skipped });
        }).RequirePermission(Permissions.WorkOrdersClose);

        var runs = api.MapGroup("/code-check/runs").WithTags("Settings");

        runs.MapGet("/latest", async (CmmsDbContext db, CancellationToken ct) =>
            await db.CodeCheckRuns.AsNoTracking().OrderByDescending(r => r.RequestedAt).ThenByDescending(r => r.Id).FirstOrDefaultAsync(ct) is { } run
                ? Results.Ok(CodeCheckRunDto.From(run))
                : Results.NoContent()).RequirePermission(Permissions.SettingsManage);

        // Queues a run: a count first, then the flagging. One run per organization at a time; the worker picks it up within seconds.
        runs.MapPost("", async (RunInput input, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var v = new Validator().When(!Enum.IsDefined(input.Mode), "mode", ChooseMode);
            if (!v.IsValid) return v.Problem();
            if (!(await SlaQueries.SettingsAsync(db, ct)).CodeCheckEnabled) return Results.Problem(title: Translator.T(CheckOff), statusCode: 409);
            if (await db.CodeCheckRuns.AnyAsync(r => r.Status == CodeCheckRunStatus.Queued || r.Status == CodeCheckRunStatus.Running, ct))
                return Results.Problem(title: Translator.T(AlreadyRunning), statusCode: 409);

            var name = ctx.UserName ?? "";
            var run = new CodeCheckRun
            {
                Mode = input.Mode, Status = CodeCheckRunStatus.Queued, RequestedById = ctx.UserId, RequestedByName = name.Length > 200 ? name[..200] : name,
                RequestedAt = DateTimeOffset.UtcNow,
            };
            db.CodeCheckRuns.Add(run);
            await db.SaveChangesAsync(ct);
            return Results.Created("/api/code-check/runs/latest", CodeCheckRunDto.From(run));
        }).RequirePermission(Permissions.SettingsManage);
    }

    private static void Review(WorkOrderCodeCheck row, WorkOrder w, CodeCheckStatus status, ITenantContext ctx, DateTimeOffset now)
    {
        row.Status = status;
        (row.SymptomId, row.CauseId, row.RemedyId) = (w.SymptomId, w.FailureCodeId, w.RemedyId);
        (row.ReviewedAt, row.ReviewedById, row.ReviewedByName) = (now, ctx.UserId, ctx.UserName);
    }
}
