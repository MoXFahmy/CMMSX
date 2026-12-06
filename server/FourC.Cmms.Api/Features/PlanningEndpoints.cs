using FourC.Cmms.Api.Features.Qualifications;
using FourC.Cmms.Api.Features.Tools;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>Planned parts, tools and hours on a work order. Changing the plan needs Edit work orders and View inventory.</summary>
public static class PlanningEndpoints
{
    public sealed record PlannedPartInput(Guid? PartId, Guid? StoreId, decimal Quantity, string? Notes);
    public sealed record PlannedHoursLine(Guid EmployeeId, decimal? PlannedHours);
    public sealed record PlannedHoursInput(List<PlannedHoursLine>? Lines);
    /// <summary>The work order's own qualification list (0.41.0): replaces what it had; empty = none. <c>RowVersion</c> is the one the page showed.</summary>
    public sealed record QualificationsInput(List<Guid>? QualificationIds, string? RowVersion = null);

    private const decimal MaxQuantity = 1_000_000_000m;
    private const decimal MaxHours = 10_000m;

    public static void MapPlanningEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/work-orders/{id:guid}").WithTags("Work order planning")
            .RequirePermission(Permissions.WorkOrdersEdit).RequirePermission(Permissions.InventoryView);
        // Planned hours are part of editing the work order; they don't touch inventory.
        var hoursGroup = api.MapGroup("/work-orders/{id:guid}").WithTags("Work order planning").RequirePermission(Permissions.WorkOrdersEdit);

        g.MapPost("/planned-parts", async (Guid id, PlannedPartInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var w = await PlannableAsync(db, id, ct);
            if (w is null) return Results.NotFound();
            var v = Validate(i).When(i.PartId is null, "partId", "Choose a part.");
            if (!v.IsValid) return v.Problem();
            var part = await db.Parts.AsNoTracking().Where(p => p.Id == i.PartId).Select(p => new { p.Id, p.PartNumber }).FirstOrDefaultAsync(ct)
                       ?? throw new DomainException("Part not found.");
            var already = $"{part.PartNumber} is already planned on this work order. Change that line instead.";
            if (await db.WorkOrderParts.AnyAsync(x => x.WorkOrderId == id && x.PartId == part.Id, ct)) throw new DomainException(already);
            var line = new WorkOrderPart
            {
                WorkOrderId = id, PartId = part.Id, Quantity = Math.Round(i.Quantity, 3), Notes = Notes(i.Notes),
                StoreId = i.StoreId is { } sid ? await ActiveStoreAsync(db, sid, ct) : await Planning.DefaultStoreAsync(db, part.Id, w.SiteId, ct),
            };
            if (line.StoreId is { } chosen) await EnsureLevelAsync(db, part.Id, chosen, ct);
            db.WorkOrderParts.Add(line);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { throw new DomainException(already); } // two people planned it at the same moment
            return Results.Created($"/api/work-orders/{id}/planned-parts/{line.Id}", new { line.Id });
        });

        // A null store keeps the line's current store.
        g.MapPut("/planned-parts/{lineId:guid}", async (Guid id, Guid lineId, PlannedPartInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            if (await PlannableAsync(db, id, ct) is null) return Results.NotFound();
            var line = await db.WorkOrderParts.FirstOrDefaultAsync(x => x.Id == lineId && x.WorkOrderId == id, ct);
            if (line is null) return Results.NotFound();
            var v = Validate(i);
            if (!v.IsValid) return v.Problem();
            line.Quantity = Math.Round(i.Quantity, 3);
            line.Notes = Notes(i.Notes);
            if (i.StoreId is { } sid)
            {
                if (line.StagedQuantity > 0 && sid != line.StoreId) throw new DomainException("Put the staged parts back first.");
                line.StoreId = await ActiveStoreAsync(db, sid, ct);
                await EnsureLevelAsync(db, line.PartId, sid, ct);
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { line.Id });
        });

        g.MapDelete("/planned-parts/{lineId:guid}", async (Guid id, Guid lineId, CmmsDbContext db, CancellationToken ct) =>
        {
            if (await PlannableAsync(db, id, ct) is null) return Results.NotFound();
            var line = await db.WorkOrderParts.FirstOrDefaultAsync(x => x.Id == lineId && x.WorkOrderId == id, ct);
            if (line is null) return Results.NotFound();
            if (line.StagedQuantity > 0) throw new DomainException("Put the staged parts back first.");
            db.WorkOrderParts.Remove(line);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // Planned tools (0.41.0): a tool part, a store, 1–10 units and planned hours; at most 30 lines; a part may be on several lines. Planning
        // reserves no unit: a shortage on the job day is a warning on the line and the board's card, never a refusal.
        g.MapPost("/tools", async (Guid id, WorkOrderToolInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var w = await PlannableAsync(db, id, ct);
            if (w is null) return Results.NotFound();
            var v = ToolPlan.CheckLine(i);
            if (!v.IsValid) return v.Problem();
            if (await ToolPartProblemAsync(db, i.PartId, ct) is { } notTool) return notTool.Problem();
            if (i.StoreId is { } chosen && await ToolStoreProblemAsync(db, chosen, w.SiteId, ct) is { } away) return away.Problem();
            var sequences = await db.WorkOrderTools.Where(x => x.WorkOrderId == id).Select(x => x.Sequence).ToListAsync(ct);
            if (sequences.Count >= ToolPlan.MaxLines) throw new DomainException(ToolRules.TooManyTools);
            var line = new WorkOrderTool
            {
                WorkOrderId = id, PartId = i.PartId, Quantity = i.Quantity, PlannedHours = i.PlannedHours is { } h ? Math.Round(h, 2) : null, Notes = Notes(i.Notes),
                Sequence = sequences.DefaultIfEmpty(0).Max() + 1,
                StoreId = i.StoreId ?? await Planning.DefaultStoreAsync(db, i.PartId, w.SiteId, ct),
            };
            db.WorkOrderTools.Add(line);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/work-orders/{id}/tools/{line.Id}", new { line.Id });
        });

        // A null store keeps the line's current store.
        g.MapPut("/tools/{lineId:guid}", async (Guid id, Guid lineId, WorkOrderToolInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var w = await PlannableAsync(db, id, ct);
            if (w is null) return Results.NotFound();
            var line = await db.WorkOrderTools.FirstOrDefaultAsync(x => x.Id == lineId && x.WorkOrderId == id, ct);
            if (line is null) return Results.NotFound();
            var v = ToolPlan.CheckLine(i);
            if (!v.IsValid) return v.Problem();
            if (i.PartId != line.PartId && await ToolPartProblemAsync(db, i.PartId, ct) is { } notTool) return notTool.Problem();
            if (i.StoreId is { } chosen && chosen != line.StoreId && await ToolStoreProblemAsync(db, chosen, w.SiteId, ct) is { } away) return away.Problem();
            line.PartId = i.PartId;
            line.Quantity = i.Quantity;
            line.PlannedHours = i.PlannedHours is { } h ? Math.Round(h, 2) : null;
            line.Notes = Notes(i.Notes);
            if (i.StoreId is { } sid) line.StoreId = sid;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { line.Id });
        });

        g.MapDelete("/tools/{lineId:guid}", async (Guid id, Guid lineId, CmmsDbContext db, CancellationToken ct) =>
        {
            if (await PlannableAsync(db, id, ct) is null) return Results.NotFound();
            var line = await db.WorkOrderTools.FirstOrDefaultAsync(x => x.Id == lineId && x.WorkOrderId == id, ct);
            if (line is null) return Results.NotFound();
            db.WorkOrderTools.Remove(line);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        hoursGroup.MapPut("/planned-hours", async (Guid id, PlannedHoursInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var w = await PlannableAsync(db, id, ct);
            if (w is null) return Results.NotFound();
            var lines = input.Lines ?? [];
            var v = new Validator().When(lines.Any(l => l.PlannedHours is < 0 or > MaxHours), "lines", $"Planned hours must be between 0 and {MaxHours:0}.");
            if (!v.IsValid) return v.Problem();
            foreach (var l in lines)
            {
                var a = w.Assignees.FirstOrDefault(x => x.EmployeeId == l.EmployeeId) ?? throw new DomainException("Plan hours only for technicians assigned to this work order.");
                a.PlannedHours = l.PlannedHours is { } h ? Math.Round(h, 2) : null;
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { w.Id });
        });

        // The qualifications the work needs besides its permit types' (0.41.0): a warning, never a refusal. The answer warns about the people already
        // on the job who lack one just added (on its job day); what was there before isn't checked again.
        hoursGroup.MapPut("/qualifications", async (Guid id, QualificationsInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var w = await PlannableAsync(db, id, ct);
            if (w is null) return Results.NotFound();
            var listed = (input.QualificationIds ?? []).Distinct().ToList();
            var added = listed.Except(w.QualificationIds ?? []).ToList();
            // Only what the edit adds is limited and looked up: a round's copy may hold more than 10, or an id since deleted, and removing from
            // it is never refused.
            var v = new Validator();
            if (listed.Count > QualificationEndpoints.MaxListed && added.Count > 0) v.Add("qualificationIds", QualificationRules.TooManyListed);
            else if (added.Count > 0 && await db.Qualifications.CountAsync(q => added.Contains(q.Id), ct) != added.Count) v.Add("qualificationIds", QualificationEndpoints.UnknownQualification);
            if (!v.IsValid) return v.Problem();
            if (input.RowVersion is not null) db.Entry(w).Property(x => x.RowVersion).OriginalValue = input.RowVersion.ToVersion();
            w.QualificationIds = QualificationCheck.Union([listed]);
            await db.SaveChangesAsync(ct);

            var warnings = new List<string>();
            var people = w.Assignees.Select(a => a.EmployeeId).ToList();
            if (added.Count > 0 && people.Count > 0)
            {
                // A qualification a required permit type also needs stays a Block need, checked where people are put on the job, not here.
                var needs = (await QualificationCheck.NeedsAsync(db, w, ct)).Where(n => n.Level == QualificationLevel.Warn && added.Contains(n.QualificationId)).ToList();
                var check = await QualificationCheck.CheckAsync(db, needs, people, await QualificationCheck.JobDayAsync(db, w, DateTimeOffset.UtcNow, ct), ct);
                warnings.AddRange(check.Warns.Select(p => Translator.T(p.WarnText())));
            }
            return Results.Ok(new { w.Id, QualificationIds = w.QualificationIds ?? [], RowVersion = Convert.ToBase64String(w.RowVersion), QualificationWarnings = warnings });
        });
    }

    /// <summary>The work order, tracked with its technicians, if its plan may still change; null when it does not exist.</summary>
    private static async Task<WorkOrder?> PlannableAsync(CmmsDbContext db, Guid id, CancellationToken ct)
    {
        var w = await db.WorkOrders.Include(x => x.Assignees).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is not null && !WorkOrderWorkflow.IsActive(w.Status))
            throw new DomainException("This work order is no longer open, so its plan can't change. Reopen it first.");
        return w;
    }

    /// <summary>Why the part can't be a planned tool: unknown (an error, as for planned parts) or not a tool (a field problem); null when it can.</summary>
    private static async Task<Validator?> ToolPartProblemAsync(CmmsDbContext db, Guid partId, CancellationToken ct)
    {
        var isTool = await db.Parts.AsNoTracking().Where(p => p.Id == partId).Select(p => (bool?)p.IsTool).FirstOrDefaultAsync(ct) ?? throw new DomainException("Part not found.");
        return isTool ? null : new Validator().When(true, "partId", ToolRules.NotATool);
    }

    /// <summary>
    /// A tool line's chosen store (0.41.0): active and visible to the person (else the planned parts' error), and at the job's site, as checking a unit
    /// out to the job will need (<see cref="ToolRules.WrongSite"/>); another site's store is a problem on the store field.
    /// </summary>
    private static async Task<Validator?> ToolStoreProblemAsync(CmmsDbContext db, Guid storeId, Guid siteId, CancellationToken ct)
    {
        var site = await db.Stores.AsNoTracking().Where(s => s.Id == storeId && s.IsActive).Select(s => (Guid?)s.SiteId).FirstOrDefaultAsync(ct)
                   ?? throw new DomainException("Choose an active store.");
        return site == siteId ? null : new Validator().When(true, "storeId", ToolRules.StoreSite);
    }

    private static Validator Validate(PlannedPartInput i) => new Validator()
        .When(Math.Round(i.Quantity, 3) <= 0, "quantity", "Enter a quantity above zero.") // checked as it will be saved (3 decimals)
        .When(i.Quantity > MaxQuantity, "quantity", "This quantity is too large.")
        .When(i.Notes?.Trim().Length > 500, "notes", "Keep the notes to 500 characters.");

    private static string? Notes(string? notes) => string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();

    /// <summary>
    /// Gives the part a (zero) stock level in a store it is planned in, so every screen that lists store levels — the part page,
    /// its "reserved for" list, the proposal — sees the reservation, as the parts list (which sums the view) does.
    /// </summary>
    private static async Task EnsureLevelAsync(CmmsDbContext db, Guid partId, Guid storeId, CancellationToken ct)
    {
        if (!await db.StockLevels.AnyAsync(l => l.PartId == partId && l.StoreId == storeId, ct))
            db.StockLevels.Add(new StockLevel { PartId = partId, StoreId = storeId });
    }

    private static async Task<Guid> ActiveStoreAsync(CmmsDbContext db, Guid storeId, CancellationToken ct) =>
        await db.Stores.AnyAsync(s => s.Id == storeId && s.IsActive, ct) ? storeId : throw new DomainException("Choose an active store.");
}
