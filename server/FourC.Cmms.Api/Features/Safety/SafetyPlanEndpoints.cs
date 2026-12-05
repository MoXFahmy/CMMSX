using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Safety;

/// <summary>An item to put on a safety plan: exactly one of a hazard, a permit type or an isolation point. <c>FromAi</c> marks one an AI suggestion proposed and a person ticked.</summary>
public sealed record SafetyItemInput(Guid? HazardId, Guid? PermitTypeId, Guid? IsolationPointId, bool FromAi);

public sealed record SafetyItemsInput(List<SafetyItemInput> Items);

/// <summary>A lock going on an isolation row of a work order (web).</summary>
public sealed record LockApplyInput(string? LockNumber);

/// <summary>
/// An item of a template's or an asset's safety plan, named in the reader's language (a point by where it is). <c>Kind</c> is "hazard",
/// "permitType" or "isolationPoint". On an asset's plan a point may be <c>OnAnotherSite</c> (after a transfer, B6); <c>UsedBy</c> lists the live
/// permits of work orders that have the point and haven't taken it off.
/// </summary>
public sealed record PlanItemView(Guid Id, int Sequence, string Kind, Guid? HazardId, Guid? PermitTypeId, Guid? IsolationPointId, string Code, string Name, bool IsActive,
    bool FromAi, string? AddedByName, bool OnAnotherSite, IReadOnlyList<string> UsedBy);

/// <summary>
/// Safety plans (0.40.0): a work template's (hazards and permit types; read with <c>pm.view</c>), an asset's (also isolation points on its site;
/// read with <c>assets.view</c>), both changed with <c>permits.manage</c>; and a work order's own copy, read with <c>workorders.view</c>, added to
/// with <c>workorders.edit</c> (by hand or "Add from the plan") and removed from with <c>permits.manage</c> (C22). Adding a permit type or an
/// isolation point to work in progress holds it until its permits and locks are in place (B2); adding a hazard never does. A newly chosen
/// inactive library item is refused as unknown, as an inactive code is (<c>Codes.CheckAsync</c>); one already on the plan stays, and repeats are ignored.
/// </summary>
public static class SafetyPlanEndpoints
{
    internal const string UnknownHazard = "Unknown hazard.";
    internal const string UnknownPermitType = "Unknown permit type.";
    internal const string UnknownPoint = "Unknown isolation point.";
    internal const string OneOfEach = "Each item names exactly one hazard, permit type or isolation point.";
    internal const string TemplateHoldsNoPoints = "A work template's safety plan holds hazards and permit types only.";
    internal const string PointOffAssetSite = "The isolation point must be on the asset's site.";
    internal const string PointOffWorkOrderSite = "The isolation point must be on the work order's site.";
    internal const string LockUsed = "This lock was used on this work order, so it stays on its record.";
    internal const string TypeHasLivePermit = "This permit type has a live permit on this work order. Close or cancel the permit first.";

    /// <summary>An item as a plan holds it: one of the three ids.</summary>
    private readonly record struct Key(Guid? HazardId, Guid? PermitTypeId, Guid? IsolationPointId)
    {
        public static Key Of(SafetyItemInput i) => new(i.HazardId, i.PermitTypeId, i.IsolationPointId);
    }

    /// <summary>A plan item to show.</summary>
    private sealed record Item(Guid Id, int Sequence, Guid? HazardId, Guid? PermitTypeId, Guid? IsolationPointId, bool FromAi, string? AddedByName);

    public static void Map(RouteGroupBuilder api)
    {
        MapTemplates(api.MapGroup("/pm-tasks").WithTags("Safety plans"));
        MapAssets(api.MapGroup("/assets").WithTags("Safety plans"));
        MapWorkOrders(api.MapGroup("/work-orders").WithTags("Safety plans"));
    }

    // ---------------- Work templates ----------------

    private static void MapTemplates(RouteGroupBuilder g)
    {
        g.MapGet("/{id:guid}/safety", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            if (!await db.PmTasks.AnyAsync(t => t.Id == id, ct)) return Results.NotFound();
            var items = await db.PmTaskSafetyItems.AsNoTracking().Where(x => x.PmTaskId == id).OrderBy(x => x.Sequence)
                .Select(x => new Item(x.Id, x.Sequence, x.HazardId, x.PermitTypeId, null, x.FromAi, x.AddedByName)).ToListAsync(ct);
            return Results.Ok(new { Items = await ViewsAsync(db, items, null, ct) });
        }).RequirePermission(Permissions.PmView);

        g.MapPost("/{id:guid}/safety-items", async (Guid id, SafetyItemsInput input, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            if (!await db.PmTasks.AnyAsync(t => t.Id == id, ct)) return Results.NotFound();
            var (v, items, inactive) = await CheckAsync(db, input, null, ct);
            if (!v.IsValid) return v.Problem();
            var plan = await db.PmTaskSafetyItems.Where(x => x.PmTaskId == id).ToListAsync(ct);
            var fresh = Fresh(v, items, plan.Select(x => new Key(x.HazardId, x.PermitTypeId, null)), inactive);
            if (!v.IsValid) return v.Problem();
            var next = plan.Select(x => x.Sequence).DefaultIfEmpty(0).Max();
            foreach (var i in fresh)
                db.PmTaskSafetyItems.Add(new PmTaskSafetyItem
                {
                    PmTaskId = id, Sequence = ++next, HazardId = i.HazardId, PermitTypeId = i.PermitTypeId, FromAi = i.FromAi, AddedById = ctx.UserId, AddedByName = Person(ctx),
                });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { Added = fresh.Count });
        }).RequirePermission(Permissions.PermitsManage);

        g.MapDelete("/{id:guid}/safety-items/{itemId:guid}", async (Guid id, Guid itemId, CmmsDbContext db, CancellationToken ct) =>
        {
            var item = await db.PmTaskSafetyItems.FirstOrDefaultAsync(x => x.Id == itemId && x.PmTaskId == id, ct);
            if (item is null) return Results.NotFound();
            db.PmTaskSafetyItems.Remove(item);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.PermitsManage);
    }

    // ---------------- Assets ----------------

    private static void MapAssets(RouteGroupBuilder g)
    {
        g.MapGet("/{id:guid}/safety", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var site = await db.Assets.AsNoTracking().Where(a => a.Id == id).Select(a => (Guid?)a.SiteId).FirstOrDefaultAsync(ct);
            if (site is null) return Results.NotFound();
            var items = await db.AssetSafetyItems.AsNoTracking().Where(x => x.AssetId == id).OrderBy(x => x.Sequence)
                .Select(x => new Item(x.Id, x.Sequence, x.HazardId, x.PermitTypeId, x.IsolationPointId, x.FromAi, x.AddedByName)).ToListAsync(ct);
            return Results.Ok(new { Items = await ViewsAsync(db, items, site, ct) });
        }).RequirePermission(Permissions.AssetsView);

        g.MapPost("/{id:guid}/safety-items", async (Guid id, SafetyItemsInput input, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            var site = await db.Assets.Where(a => a.Id == id).Select(a => (Guid?)a.SiteId).FirstOrDefaultAsync(ct);
            if (site is null) return Results.NotFound();
            var (v, items, inactive) = await CheckAsync(db, input, (site.Value, PointOffAssetSite), ct);
            if (!v.IsValid) return v.Problem();
            var plan = await db.AssetSafetyItems.Where(x => x.AssetId == id).ToListAsync(ct);
            var fresh = Fresh(v, items, plan.Select(x => new Key(x.HazardId, x.PermitTypeId, x.IsolationPointId)), inactive);
            if (!v.IsValid) return v.Problem();
            var next = plan.Select(x => x.Sequence).DefaultIfEmpty(0).Max();
            foreach (var i in fresh)
                db.AssetSafetyItems.Add(new AssetSafetyItem
                {
                    AssetId = id, Sequence = ++next, HazardId = i.HazardId, PermitTypeId = i.PermitTypeId, IsolationPointId = i.IsolationPointId, FromAi = i.FromAi,
                    AddedById = ctx.UserId, AddedByName = Person(ctx),
                });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { Added = fresh.Count });
        }).RequirePermission(Permissions.PermitsManage);

        g.MapDelete("/{id:guid}/safety-items/{itemId:guid}", async (Guid id, Guid itemId, CmmsDbContext db, CancellationToken ct) =>
        {
            var item = await db.AssetSafetyItems.FirstOrDefaultAsync(x => x.Id == itemId && x.AssetId == id, ct);
            if (item is null) return Results.NotFound();
            db.AssetSafetyItems.Remove(item);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.PermitsManage);
    }

    // ---------------- Work orders ----------------

    private static void MapWorkOrders(RouteGroupBuilder g)
    {
        // The Safety tab: hazards (its safety steps), permit types with their permits, isolation rows with their lock's cycle and the other live
        // permits relying on the same point, whether the plans have more, and the gate as it stands now.
        g.MapGet("/{id:guid}/safety", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var w = await db.WorkOrders.AsNoTracking().Include(x => x.Assets).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (w is null) return Results.NotFound();
            var rows = await SafetyRows.LoadAsync(db, w, ct);
            var now = DateTimeOffset.UtcNow;
            var startBlock = PermitGate.StartBlock(rows.Requirements, rows.Permits, rows.Isolations, now);
            var completeBlock = PermitGate.CompleteBlock(rows.Requirements, rows.Permits, rows.Isolations);

            var steps = rows.Steps.Where(t => t.HazardId is not null).OrderBy(t => t.Sequence).ToList();
            var hazardIds = steps.Select(t => t.HazardId!.Value).Distinct().ToList();
            var hazards = await db.Hazards.IgnoreQueryFilters().AsNoTracking().Where(h => h.TenantId == w.TenantId && hazardIds.Contains(h.Id))
                .Select(h => new { h.Id, h.Code, h.Name, h.NameAr }).ToDictionaryAsync(h => h.Id, ct);
            var requirements = await db.WorkOrderPermitRequirements.AsNoTracking().Where(r => r.WorkOrderId == id).ToListAsync(ct);
            var typeIds = requirements.Select(r => r.PermitTypeId).ToList();
            var types = await db.PermitTypes.IgnoreQueryFilters().AsNoTracking().Where(t => t.TenantId == w.TenantId && typeIds.Contains(t.Id))
                .Select(t => new { t.Id, t.Code, t.Name, t.NameAr, t.Sequence }).ToDictionaryAsync(t => t.Id, ct);
            var permits = await db.Permits.AsNoTracking().Where(p => p.WorkOrderId == id).OrderBy(p => p.Number)
                .Select(p => new { p.Id, p.PermitTypeId, p.Number, p.Status, p.IssuedAt, p.ValidTo, p.HolderName }).ToListAsync(ct);
            var isolations = await db.WorkOrderIsolations.AsNoTracking().Where(i => i.WorkOrderId == id).OrderBy(i => i.Sequence).ToListAsync(ct);
            var shared = await UsedByAsync(db, isolations.Select(i => i.IsolationPointId).Distinct().ToList(), id, ct);

            return Results.Ok(new
            {
                Hazards = steps.Select(t => new
                {
                    StepId = t.Id, HazardId = t.HazardId!.Value, t.Sequence, Code = hazards.GetValueOrDefault(t.HazardId.Value)?.Code,
                    Name = hazards.GetValueOrDefault(t.HazardId.Value) is { } h ? Bilingual.Pick(h.Name, h.NameAr) : null,
                    Description = Bilingual.Pick(t.Description, t.DescriptionAr), Answered = FourC.Cmms.Core.Pm.StepRules.Answered(t),
                }),
                Requirements = requirements
                    .Select(r => new { r, Type = types.GetValueOrDefault(r.PermitTypeId) })
                    .OrderBy(x => x.Type?.Sequence ?? int.MaxValue).ThenBy(x => x.Type is null ? "" : Bilingual.Pick(x.Type.Name, x.Type.NameAr), StringComparer.CurrentCulture)
                    .Select(x => new
                    {
                        x.r.Id, x.r.PermitTypeId, Code = x.Type?.Code, Name = x.Type is null ? null : Bilingual.Pick(x.Type.Name, x.Type.NameAr), x.r.Source,
                        Permits = permits.Where(p => p.PermitTypeId == x.r.PermitTypeId),
                    }),
                Isolations = isolations.Select(i => new
                {
                    i.Id, i.IsolationPointId, i.Sequence, i.Source, i.Code, Where = Bilingual.Pick(i.Where, i.WhereAr), i.EnergyType, i.LockType, i.VerifyMethod, i.LockNumber,
                    i.AppliedAt, i.AppliedByName, i.VerifiedAt, i.VerifiedByName, i.RemovedAt, i.RemovedByName, i.SignedOffAt, i.SignedOffByName,
                    SharedWith = shared[i.IsolationPointId].ToList(), RowVersion = Convert.ToBase64String(i.RowVersion),
                }),
                PlanHasMore = await SafetyPlans.HasMoreAsync(db, w, ct),
                Gate = new
                {
                    Reasons = (startBlock?.Messages ?? []).Select(m => Translator.T(m)).ToList(),
                    CompleteReasons = (completeBlock?.Messages ?? []).Select(m => Translator.T(m)).ToList(),
                },
            });
        }).RequirePermission(Permissions.WorkOrdersView);

        // By hand (or ticked from an AI suggestion): hazards become safety steps, permit types requirements, points isolation rows.
        g.MapPost("/{id:guid}/safety-items", async (Guid id, SafetyItemsInput input, CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, CancellationToken ct) =>
        {
            await WorkOrderEndpoints.RequireOpenAsync(db, id, ct);
            var site = await db.WorkOrders.Where(x => x.Id == id).Select(x => x.SiteId).FirstAsync(ct);
            var (v, items, inactive) = await CheckAsync(db, input, (site, PointOffWorkOrderSite), ct);
            if (!v.IsValid) return v.Problem();
            var hazardIds = Ids(items, i => i.HazardId);
            var hazards = await db.Hazards.AsNoTracking().Where(h => hazardIds.Contains(h.Id)).ToDictionaryAsync(h => h.Id, ct);
            var pointIds = Ids(items, i => i.IsolationPointId);
            var points = await db.IsolationPoints.AsNoTracking().Where(p => pointIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
            return await Atomic.RunAsync<IResult>(db, async tk =>
            {
                db.ChangeTracker.Clear(); // a retry starts again from what is saved
                var w = await db.WorkOrders.FirstAsync(x => x.Id == id, tk);
                var present = await SafetyPlans.PresentAsync(db, w, saved: true, tk);
                var limits = new Validator();
                var fresh = Fresh(limits, items, present.Hazards.Select(h => new Key(h, null, null))
                    .Concat(present.Types.Select(t => new Key(null, t, null))).Concat(present.Points.Select(p => new Key(null, null, p))), inactive);
                if (!limits.IsValid) return limits.Problem();
                var (step, row) = (present.NextStep, present.NextRow);
                foreach (var i in fresh)
                {
                    var source = i.FromAi ? SafetySource.Ai : SafetySource.Added;
                    if (i.HazardId is { } h) db.WorkOrderTasks.Add(SafetyPlans.HazardStep(hazards[h], w.Id, step++));
                    else if (i.PermitTypeId is { } t) db.WorkOrderPermitRequirements.Add(new WorkOrderPermitRequirement { WorkOrderId = w.Id, PermitTypeId = t, Source = source });
                    else db.WorkOrderIsolations.Add(SafetyPlans.Row(points[i.IsolationPointId!.Value], w.Id, source, row++));
                }
                await db.SaveChangesAsync(tk);
                // B2: a permit type or a lock added to running work holds it; a hazard waits for the next start.
                var held = fresh.Any(i => i.HazardId is null) && await SafetyHold.ApplyAsync(db, ctx, mail, w, PermitGate.AddedHeld, tk);
                return Results.Ok(new { Added = fresh.Count, Held = held });
            }, ct);
        }).RequirePermission(Permissions.WorkOrdersEdit);

        // "Add from the plan": the template's and asset's items the work order doesn't have, and how many points were left out (B6).
        g.MapPost("/{id:guid}/safety/from-plan", async (Guid id, CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, CancellationToken ct) =>
        {
            await WorkOrderEndpoints.RequireOpenAsync(db, id, ct);
            return await Atomic.RunAsync<IResult>(db, async tk =>
            {
                db.ChangeTracker.Clear(); // a retry starts again from what is saved
                var w = await db.WorkOrders.Include(x => x.Assets).FirstAsync(x => x.Id == id, tk);
                var copy = await SafetyPlans.CopyAsync(db, w, onlyMissing: true, tk);
                await db.SaveChangesAsync(tk);
                var held = copy.Requirements + copy.Isolations > 0 && await SafetyHold.ApplyAsync(db, ctx, mail, w, PermitGate.AddedHeld, tk);
                return Results.Ok(new { copy.Added, SkippedIsolationPoints = copy.SkippedOffSite, Held = held });
            }, ct);
        }).RequirePermission(Permissions.WorkOrdersEdit);

        // Removing needs permits.manage (C22). Neither removal can hold work: the gate only gets easier. A permit type stays required while the work
        // order has a live permit of it, so the permit stays on the Safety tab (it is listed under its requirement).
        g.MapDelete("/{id:guid}/permit-requirements/{reqId:guid}", async (Guid id, Guid reqId, CmmsDbContext db, CancellationToken ct) =>
        {
            await WorkOrderEndpoints.RequireOpenAsync(db, id, ct);
            var requirement = await db.WorkOrderPermitRequirements.FirstOrDefaultAsync(x => x.Id == reqId && x.WorkOrderId == id, ct);
            if (requirement is null) return Results.NotFound();
            if (await db.Permits.AnyAsync(p => p.WorkOrderId == id && p.PermitTypeId == requirement.PermitTypeId
                    && (p.Status == PermitStatus.Requested || p.Status == PermitStatus.Approved || p.Status == PermitStatus.Issued || p.Status == PermitStatus.Suspended), ct))
                throw new DomainException(TypeHasLivePermit, 409);
            db.WorkOrderPermitRequirements.Remove(requirement);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.PermitsManage);

        // A planned point that wasn't needed comes off before completion (B4); a lock that ever went on stays on the record.
        g.MapDelete("/{id:guid}/isolations/{rowId:guid}", async (Guid id, Guid rowId, CmmsDbContext db, CancellationToken ct) =>
        {
            await WorkOrderEndpoints.RequireOpenAsync(db, id, ct);
            var row = await db.WorkOrderIsolations.FirstOrDefaultAsync(x => x.Id == rowId && x.WorkOrderId == id, ct);
            if (row is null) return Results.NotFound();
            if (row.AppliedAt is not null) throw new DomainException(LockUsed);
            db.WorkOrderIsolations.Remove(row);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { throw new DomainException(LockUsed); } // a phone put the lock on meanwhile
            return Results.NoContent();
        }).RequirePermission(Permissions.PermitsManage);

        // Lock-out on the web (spec §4): the phone's moves through the same service, at the time of the click. Each answers { message }: the other
        // live permits relying on the point after a lock goes on, else null. The sign-off takes the drawn signature as a picture of the work order.
        // A lock is put on, checked, taken off and signed for by a person: an API key (a service account) is refused; planning stays open to keys.
        g.MapPost("/{id:guid}/isolations/{rowId:guid}/apply", async (Guid id, Guid rowId, LockApplyInput input, HttpContext http, CmmsDbContext db, ITenantContext ctx,
            CancellationToken ct) =>
        {
            PersonOnly(http);
            if (!await db.WorkOrders.AnyAsync(w => w.Id == id, ct)) return Results.NotFound();
            var message = await Lockout.ApplyAsync(db, ctx, id, rowId, input.LockNumber, DateTimeOffset.UtcNow, ct);
            return Results.Ok(new { Message = message is null ? null : Translator.T(message) });
        }).RequirePermission(Permissions.WorkOrdersExecute);

        g.MapPost("/{id:guid}/isolations/{rowId:guid}/verify", async (Guid id, Guid rowId, HttpContext http, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            PersonOnly(http);
            if (!await db.WorkOrders.AnyAsync(w => w.Id == id, ct)) return Results.NotFound();
            await Lockout.VerifyAsync(db, ctx, id, rowId, DateTimeOffset.UtcNow, ct);
            return Results.Ok(new { Message = (string?)null });
        }).RequirePermission(Permissions.WorkOrdersExecute);

        g.MapPost("/{id:guid}/isolations/{rowId:guid}/remove", async (Guid id, Guid rowId, HttpContext http, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        {
            PersonOnly(http);
            if (!await db.WorkOrders.AnyAsync(w => w.Id == id, ct)) return Results.NotFound();
            await Lockout.RemoveAsync(db, ctx, id, rowId, DateTimeOffset.UtcNow, ct);
            return Results.Ok(new { Message = (string?)null });
        }).RequirePermission(Permissions.WorkOrdersExecute);

        g.MapPost("/{id:guid}/isolations/sign-off", async (Guid id, HttpRequest req, CmmsDbContext db, ITenantContext ctx, IFileStorage storage, CancellationToken ct) =>
        {
            PersonOnly(req.HttpContext);
            if (!await db.WorkOrders.AnyAsync(w => w.Id == id, ct)) return Results.NotFound();
            if (!req.HasFormContentType) throw new DomainException("Upload must be multipart/form-data.");
            var file = (await req.ReadFormAsync(ct)).Files.GetFile("file") ?? throw new DomainException("The file is missing.");
            if (file.Length == 0) throw new DomainException($"{file.FileName} is empty.");
            if (!TechEndpoints.ImageTypes.Contains(AttachmentEndpoints.ContentTypeOf(file.FileName, file.ContentType)))
                throw new DomainException($"{file.FileName} isn't a photo (JPEG, PNG or WebP).");
            if (file.Length > TechEndpoints.MaxImageBytes) throw new DomainException($"{file.FileName} is larger than 10 MB.");
            var signature = await AttachmentEndpoints.SaveAttachmentAsync(db, storage, "WorkOrder", id, file, ct);
            signature.IsSignature = true;
            signature.SignedBy = Person(ctx);
            var signedOff = 0;
            // A refused sign-off keeps no picture. The service captions it and marks it as the locks' record.
            await Housekeeping.SaveOrRemoveFileAsync(storage, signature.StorageKey,
                async () => signedOff = await Lockout.SignOffAsync(db, ctx, id, signature, DateTimeOffset.UtcNow, ct), ct);
            return Results.Ok(new { Message = (string?)null, SignedOff = signedOff });
        }).RequirePermission(Permissions.WorkOrdersExecute).DisableAntiforgery();
    }

    // ---------------- Shared ----------------

    private static void PersonOnly(HttpContext http)
    {
        if (ApiKeyAuth.IsKey(http.User)) throw new DomainException(Lockout.ByAPerson);
    }

    /// <summary>
    /// The items, each once, checked against the library as the person sees it: each names exactly one thing and it exists. <paramref name="points"/>
    /// is the site points must be on and the sentence when one isn't; null where a plan holds no points (a template). <c>Inactive</c> holds the
    /// items whose library entry is inactive: <see cref="Fresh"/> refuses those the plan doesn't already hold.
    /// </summary>
    private static async Task<(Validator Validator, List<SafetyItemInput> Items, HashSet<Key> Inactive)> CheckAsync(CmmsDbContext db, SafetyItemsInput input,
        (Guid Site, string OffSite)? points, CancellationToken ct)
    {
        var v = new Validator();
        var inactive = new HashSet<Key>();
        var items = (input.Items ?? []).Where(i => i is not null).DistinctBy(Key.Of).ToList();
        if (items.Any(i => (i.HazardId is null ? 0 : 1) + (i.PermitTypeId is null ? 0 : 1) + (i.IsolationPointId is null ? 0 : 1) != 1))
        {
            v.Add("items", OneOfEach);
            return (v, items, inactive);
        }
        if (points is null && items.Any(i => i.IsolationPointId is not null))
        {
            v.Add("items", TemplateHoldsNoPoints);
            return (v, items, inactive);
        }
        var hazardIds = Ids(items, i => i.HazardId);
        if (hazardIds.Count > 0)
        {
            var found = await db.Hazards.Where(h => hazardIds.Contains(h.Id)).Select(h => new { h.Id, h.IsActive }).ToListAsync(ct);
            if (found.Count != hazardIds.Count) v.Add("items", UnknownHazard);
            inactive.UnionWith(found.Where(h => !h.IsActive).Select(h => new Key(h.Id, null, null)));
        }
        var typeIds = Ids(items, i => i.PermitTypeId);
        if (typeIds.Count > 0)
        {
            var found = await db.PermitTypes.Where(t => typeIds.Contains(t.Id)).Select(t => new { t.Id, t.IsActive }).ToListAsync(ct);
            if (found.Count != typeIds.Count) v.Add("items", UnknownPermitType);
            inactive.UnionWith(found.Where(t => !t.IsActive).Select(t => new Key(null, t.Id, null)));
        }
        var pointIds = Ids(items, i => i.IsolationPointId);
        if (pointIds.Count > 0 && points is { } on)
        {
            var found = await db.IsolationPoints.Where(p => pointIds.Contains(p.Id)).Select(p => new { p.Id, p.SiteId, p.IsActive }).ToListAsync(ct);
            if (found.Count != pointIds.Count) v.Add("items", UnknownPoint);
            else if (found.Any(p => p.SiteId != on.Site)) v.Add("items", on.OffSite);
            inactive.UnionWith(found.Where(p => !p.IsActive).Select(p => new Key(null, null, p.Id)));
        }
        return (v, items, inactive);
    }

    private static List<Guid> Ids(IEnumerable<SafetyItemInput> items, Func<SafetyItemInput, Guid?> id) => items.Select(id).OfType<Guid>().Distinct().ToList();

    /// <summary>
    /// The items the plan doesn't hold yet. Each must be active (an inactive one is refused as unknown, as an inactive code is; one the plan already
    /// holds stays); the plan's limits are checked on what it would hold with them.
    /// </summary>
    private static List<SafetyItemInput> Fresh(Validator v, List<SafetyItemInput> items, IEnumerable<Key> plan, IReadOnlySet<Key> inactive)
    {
        var held = plan.ToHashSet();
        var fresh = items.Where(i => !held.Contains(Key.Of(i))).ToList();
        var off = fresh.Select(Key.Of).Where(inactive.Contains).ToList();
        if (off.Any(k => k.HazardId is not null)) v.Add("items", UnknownHazard);
        if (off.Any(k => k.PermitTypeId is not null)) v.Add("items", UnknownPermitType);
        if (off.Any(k => k.IsolationPointId is not null)) v.Add("items", UnknownPoint);
        var all = held.Concat(fresh.Select(Key.Of)).ToList();
        if (all.Count(k => k.HazardId is not null) > SafetyPlans.MaxHazards) v.Add("items", SafetyPlans.TooManyHazards);
        if (all.Count(k => k.IsolationPointId is not null) > SafetyPlans.MaxIsolationPoints) v.Add("items", SafetyPlans.TooManyPoints);
        if (all.Count(k => k.PermitTypeId is not null) > SafetyPlans.MaxPermitTypes) v.Add("items", SafetyPlans.TooManyTypes);
        return fresh;
    }

    private static string? Person(ITenantContext ctx) => ctx.UserName is { Length: > 200 } name ? name[..200] : ctx.UserName;

    /// <summary>
    /// Plan items named in the reader's language. The names are label lookups (an item whose library entry was deleted since still has its
    /// name), the organization matched by hand. <paramref name="assetSite"/> marks points on another site (an asset's plan).
    /// </summary>
    private static async Task<List<PlanItemView>> ViewsAsync(CmmsDbContext db, List<Item> items, Guid? assetSite, CancellationToken ct)
    {
        var tenant = db.CurrentTenantId!.Value;
        var hazardIds = items.Select(i => i.HazardId).OfType<Guid>().ToList();
        var typeIds = items.Select(i => i.PermitTypeId).OfType<Guid>().ToList();
        var pointIds = items.Select(i => i.IsolationPointId).OfType<Guid>().ToList();
        var hazards = await db.Hazards.IgnoreQueryFilters().AsNoTracking().Where(h => h.TenantId == tenant && hazardIds.Contains(h.Id))
            .Select(h => new { h.Id, h.Code, h.Name, h.NameAr, Active = h.IsActive && !h.IsDeleted }).ToDictionaryAsync(h => h.Id, ct);
        var types = await db.PermitTypes.IgnoreQueryFilters().AsNoTracking().Where(t => t.TenantId == tenant && typeIds.Contains(t.Id))
            .Select(t => new { t.Id, t.Code, t.Name, t.NameAr, Active = t.IsActive && !t.IsDeleted }).ToDictionaryAsync(t => t.Id, ct);
        var points = await db.IsolationPoints.IgnoreQueryFilters().AsNoTracking().Where(p => p.TenantId == tenant && pointIds.Contains(p.Id))
            .Select(p => new { p.Id, p.SiteId, p.Code, p.Where, p.WhereAr, Active = p.IsActive && !p.IsDeleted }).ToDictionaryAsync(p => p.Id, ct);
        var usedBy = await UsedByAsync(db, pointIds, null, ct);
        return items.Select(i =>
            i.HazardId is { } h && hazards.TryGetValue(h, out var hazard)
                ? new PlanItemView(i.Id, i.Sequence, "hazard", h, null, null, hazard.Code, Bilingual.Pick(hazard.Name, hazard.NameAr), hazard.Active, i.FromAi, i.AddedByName, false, [])
            : i.PermitTypeId is { } t && types.TryGetValue(t, out var type)
                ? new PlanItemView(i.Id, i.Sequence, "permitType", null, t, null, type.Code, Bilingual.Pick(type.Name, type.NameAr), type.Active, i.FromAi, i.AddedByName, false, [])
            : i.IsolationPointId is { } p && points.TryGetValue(p, out var point)
                ? new PlanItemView(i.Id, i.Sequence, "isolationPoint", null, null, p, point.Code, Bilingual.Pick(point.Where, point.WhereAr), point.Active, i.FromAi, i.AddedByName,
                    assetSite is { } site && point.SiteId != site, usedBy[p].ToList())
            : null).OfType<PlanItemView>().ToList();
    }

    /// <summary>
    /// For each point, the numbers of live permits on work orders that have the point and haven't taken it off (leaving out
    /// <paramref name="except"/>), as the person sees them.
    /// </summary>
    internal static async Task<ILookup<Guid, string>> UsedByAsync(CmmsDbContext db, List<Guid> pointIds, Guid? except, CancellationToken ct) =>
        (await RelyingAsync(db, pointIds, ct)).Where(r => r.WorkOrderId != except).Select(r => (r.PointId, r.Number)).Distinct()
            .OrderBy(r => r.Number, StringComparer.Ordinal).ToLookup(r => r.PointId, r => r.Number);

    /// <summary>A live permit relying on a point: its work order has the point and hasn't taken it off.</summary>
    internal sealed record Reliance(Guid PointId, Guid WorkOrderId, string Number);

    /// <summary>The live permits relying on each of the points, with their work orders, as the person sees them (each work order leaves out its own: the phone's bundle).</summary>
    internal static async Task<List<Reliance>> RelyingAsync(CmmsDbContext db, List<Guid> pointIds, CancellationToken ct)
    {
        if (pointIds.Count == 0) return [];
        var rows = await (from i in db.WorkOrderIsolations
                          join p in db.Permits on i.WorkOrderId equals p.WorkOrderId
                          where pointIds.Contains(i.IsolationPointId) && i.RemovedAt == null
                                && (p.Status == PermitStatus.Requested || p.Status == PermitStatus.Approved || p.Status == PermitStatus.Issued || p.Status == PermitStatus.Suspended)
                          select new { i.IsolationPointId, i.WorkOrderId, p.Number }).Distinct().ToListAsync(ct);
        return rows.Select(r => new Reliance(r.IsolationPointId, r.WorkOrderId, r.Number)).ToList();
    }
}
