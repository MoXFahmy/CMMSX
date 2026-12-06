using FourC.Cmms.Api.Features.Qualifications;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Safety;

/// <summary>A hazard to save; <c>RowVersion</c> is the one the screen showed (left out = no check).</summary>
public sealed record HazardInput(string Code, string Name, string? NameAr, string? Precautions, string? PrecautionsAr, bool IsActive = true, string? RowVersion = null);

public sealed record HazardView(Guid Id, string Code, string Name, string? NameAr, string? Precautions, string? PrecautionsAr, bool IsActive, string RowVersion);

/// <summary>
/// A permit type to save: its gas readings, questions and extra signatures replace what it had. A new type with no <c>Sequence</c> goes last.
/// <c>QualificationIds</c> (0.41.0): what everyone on work that requires the type must hold; left out = kept, at most 10.
/// </summary>
public sealed record PermitTypeInput(string Code, string Name, string? NameAr, bool GasTestRequired, List<GasReading> GasReadings, int MaxValidityHours, bool NeedsApproval,
    List<PermitQuestion> Questions, List<PermitRole> ExtraSignatures, bool IsActive = true, int Sequence = 0, string? RowVersion = null, List<Guid>? QualificationIds = null);

public sealed record PermitTypeView(Guid Id, string Code, string Name, string? NameAr, bool GasTestRequired, List<GasReading> GasReadings, int MaxValidityHours, bool NeedsApproval,
    List<PermitQuestion> Questions, List<PermitRole> ExtraSignatures, bool IsActive, int Sequence, string RowVersion, List<Guid>? QualificationIds = null);

/// <summary>An isolation point to save; its asset and location, when given, are on <c>SiteId</c>. <c>FromAi</c> marks a point an AI suggestion proposed and a person ticked.</summary>
public sealed record IsolationPointInput(Guid SiteId, Guid? AssetId, Guid? LocationId, string Code, string Where, string? WhereAr, EnergyType EnergyType, LockType LockType,
    VerifyMethod VerifyMethod, string? VerifyNotes, string? VerifyNotesAr, bool FromAi = false, bool IsActive = true, string? RowVersion = null);

public sealed record IsolationPointView(Guid Id, Guid SiteId, string? SiteName, Guid? AssetId, string? AssetName, Guid? LocationId, string? LocationName, string Code, string Where,
    string? WhereAr, EnergyType EnergyType, LockType LockType, VerifyMethod VerifyMethod, string? VerifyNotes, string? VerifyNotesAr, bool FromAi, bool IsActive, string RowVersion);

public sealed record StandardListResult(int HazardsAdded, int PermitTypesAdded);

/// <summary>
/// The safety library (0.40.0): hazards and permit types (organization-wide, no site filter) and isolation points (one site each, seen by
/// the people of that site). Everyone who may see work orders reads them; <c>permits.manage</c> changes them. Deleting is soft, so plans and
/// work orders that used an item keep their link.
/// </summary>
public static class SafetyLibraryEndpoints
{
    public const int MaxHazards = 200, MaxPermitTypes = 30, MaxQuestions = 20, MaxExtraSignatures = 5, MaxGasReadings = 6;
    public const int MaxCode = 20, MaxPointCode = 30, MaxName = 100, MaxPrecautions = 800, MaxQuestion = 300, MaxRole = 60, MaxReadingName = 40, MaxUnit = 10, MaxWhere = 300, MaxVerifyNotes = 500;
    /// <summary>The largest gas limit the decimal(18,3) column holds, plus one unit of its integer part.</summary>
    private const decimal GasLimitBound = 1_000_000_000_000_000m;

    internal const string TooManyHazards = "An organization can have at most 200 hazards.";
    internal const string TooManyPermitTypes = "An organization can have at most 30 permit types.";
    internal const string TooManyQuestions = "A permit type can have at most 20 questions.";
    internal const string TooManyExtraSignatures = "A permit type can have at most 5 extra signatures.";
    internal const string TooManyGasReadings = "A permit type can have at most 6 gas readings.";
    internal const string ValidityRange = "The longest validity must be between 1 and 168 hours.";
    internal const string GasMinAboveMax = "A gas reading's minimum can't be above its maximum.";
    internal const string GasLimitTooLarge = "A gas reading's limit is too large.";
    internal const string GasTestNeedsReading = "A gas test needs at least one reading.";
    internal const string GasReadingNeedsOwnName = "Each gas reading needs its own name.";
    internal const string EmptyEntry = "A list can't contain an empty entry.";
    internal const string PointLocked = "This isolation point has a lock on it. Remove the lock first.";
    internal const string PointOffSite = "The asset and location must be on the isolation point's site.";
    internal const string HazardChanged = "This hazard was changed by someone else. Reload to see the change.";
    internal const string PermitTypeChanged = "This permit type was changed by someone else. Reload to see the change.";
    internal const string TypeInUse = "This permit type is used by open work. Make it inactive instead.";
    internal const string PointChanged = "This isolation point was changed by someone else. Reload to see the change.";

    public static void Map(RouteGroupBuilder api)
    {
        MapHazards(api);
        MapPermitTypes(api);
        MapIsolationPoints(api);

        // "Add the standard list": only the codes the organization doesn't have. Nothing is saved when the additions would pass a limit.
        api.MapPost("/safety/standard-list", async (CmmsDbContext db, CancellationToken ct) =>
        {
            var (hazards, types) = await StandardSafetyLists.AddAsync(db, db.CurrentTenantId!.Value, ct);
            if (hazards > 0 && await db.Hazards.CountAsync(ct) + hazards > MaxHazards) throw new DomainException(TooManyHazards);
            if (types > 0 && await db.PermitTypes.CountAsync(ct) + types > MaxPermitTypes) throw new DomainException(TooManyPermitTypes);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new StandardListResult(hazards, types));
        }).WithTags("Safety library").RequirePermission(Permissions.PermitsManage);
    }

    /// <summary>The screen's version differs from the stored one: someone saved in between. No version sent means no check.</summary>
    private static bool Stale(byte[] stored, string? sent) => !string.IsNullOrEmpty(sent) && !stored.AsSpan().SequenceEqual(sent.ToVersion());

    // ---------------- Hazards ----------------

    private static void MapHazards(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/hazards").WithTags("Safety library");

        g.MapGet("/", async (bool? active, CmmsDbContext db, CancellationToken ct) =>
        {
            var q = db.Hazards.AsNoTracking();
            if (active is { } a) q = q.Where(h => h.IsActive == a);
            return (await q.OrderBy(h => h.Code).ToListAsync(ct)).Select(View);
        }).RequirePermission(Permissions.WorkOrdersView);

        g.MapPost("/", async (HazardInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var v = await ValidateAsync(db, i, null, ct);
            if (await db.Hazards.CountAsync(ct) >= MaxHazards) v.Add("code", TooManyHazards);
            if (!v.IsValid) return v.Problem();
            var h = new Hazard { Code = "", Name = "" };
            Apply(h, i);
            db.Hazards.Add(h);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/hazards/{h.Id}", View(h));
        }).RequirePermission(Permissions.PermitsManage);

        g.MapPut("/{id:guid}", async (Guid id, HazardInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var h = await db.Hazards.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (h is null) return Results.NotFound();
            if (Stale(h.RowVersion, i.RowVersion)) return Results.Problem(title: Translator.T(HazardChanged), statusCode: 409);
            var v = await ValidateAsync(db, i, id, ct);
            if (!v.IsValid) return v.Problem();
            Apply(h, i);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Problem(title: Translator.T(HazardChanged), statusCode: 409); }
            return Results.Ok(View(h));
        }).RequirePermission(Permissions.PermitsManage);

        g.MapDelete("/{id:guid}", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var h = await db.Hazards.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (h is null) return Results.NotFound();
            db.Hazards.Remove(h);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.PermitsManage);
    }

    private static async Task<Validator> ValidateAsync(CmmsDbContext db, HazardInput i, Guid? id, CancellationToken ct)
    {
        var v = new Validator();
        v.Required("code", i.Code, "Code", MaxCode).Required("name", i.Name, "Name", MaxName)
            .MaxLength("nameAr", i.NameAr.Clean(), "Arabic name", MaxName)
            .MaxLength("precautions", i.Precautions.Clean(), "Precautions", MaxPrecautions)
            .MaxLength("precautionsAr", i.PrecautionsAr.Clean(), "Arabic precautions", MaxPrecautions);
        if (i.Code.Clean() is { } code && code.Length <= MaxCode && await db.Hazards.AnyAsync(x => x.Code == code && x.Id != (id ?? Guid.Empty), ct))
            v.Add("code", $"{code} is already used.");
        return v;
    }

    private static void Apply(Hazard h, HazardInput i)
    {
        h.Code = i.Code.Trim(); h.Name = i.Name.Trim(); h.NameAr = i.NameAr.Clean();
        h.Precautions = i.Precautions.Clean(); h.PrecautionsAr = i.PrecautionsAr.Clean();
        h.IsActive = i.IsActive;
    }

    private static HazardView View(Hazard h) => new(h.Id, h.Code, h.Name, h.NameAr, h.Precautions, h.PrecautionsAr, h.IsActive, Convert.ToBase64String(h.RowVersion));

    // ---------------- Permit types ----------------

    private static void MapPermitTypes(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/permit-types").WithTags("Safety library");

        g.MapGet("/", async (bool? active, CmmsDbContext db, CancellationToken ct) =>
        {
            var q = db.PermitTypes.AsNoTracking();
            if (active is { } a) q = q.Where(t => t.IsActive == a);
            return (await q.OrderBy(t => t.Sequence).ThenBy(t => t.Code).ToListAsync(ct)).Select(View);
        }).RequirePermission(Permissions.WorkOrdersView);

        g.MapPost("/", async (PermitTypeInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var v = await ValidateAsync(db, i, null, ct);
            if (await db.PermitTypes.CountAsync(ct) >= MaxPermitTypes) v.Add("code", TooManyPermitTypes);
            if (!v.IsValid) return v.Problem();
            var t = new PermitType { Code = "", Name = "" };
            Apply(t, i);
            if (i.Sequence <= 0) t.Sequence = (await db.PermitTypes.MaxAsync(x => (int?)x.Sequence, ct) ?? 0) + 1;
            db.PermitTypes.Add(t);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/permit-types/{t.Id}", View(t));
        }).RequirePermission(Permissions.PermitsManage);

        g.MapPut("/{id:guid}", async (Guid id, PermitTypeInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var t = await db.PermitTypes.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            if (Stale(t.RowVersion, i.RowVersion)) return Results.Problem(title: Translator.T(PermitTypeChanged), statusCode: 409);
            var v = await ValidateAsync(db, i, id, ct);
            if (!v.IsValid) return v.Problem();
            Apply(t, i);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Problem(title: Translator.T(PermitTypeChanged), statusCode: 409); }
            return Results.Ok(View(t));
        }).RequirePermission(Permissions.PermitsManage);

        g.MapDelete("/{id:guid}", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var t = await db.PermitTypes.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (t is null) return Results.NotFound();
            // A type that running work still needs, or that a live permit is of, stays: deleting it would take its rules (questions, gas limits,
            // signatures) away from work under way. Finished work keeps naming it (types are read past their deletion). Any branch counts.
            var inUse = await db.WorkOrderPermitRequirements.IgnoreQueryFilters().AnyAsync(r => r.TenantId == t.TenantId && r.PermitTypeId == t.Id
                    && db.WorkOrders.IgnoreQueryFilters().Any(w => w.TenantId == t.TenantId && w.Id == r.WorkOrderId && !w.IsDeleted
                        && w.Status != WorkOrderStatus.Completed && w.Status != WorkOrderStatus.Closed && w.Status != WorkOrderStatus.Cancelled), ct)
                || await db.Permits.IgnoreQueryFilters().AnyAsync(p => p.TenantId == t.TenantId && p.PermitTypeId == t.Id && !p.IsDeleted
                    && (p.Status == PermitStatus.Requested || p.Status == PermitStatus.Approved || p.Status == PermitStatus.Issued || p.Status == PermitStatus.Suspended), ct);
            if (inUse) return Results.Problem(title: Translator.T(TypeInUse), statusCode: 409);
            db.PermitTypes.Remove(t);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.PermitsManage);
    }

    private static async Task<Validator> ValidateAsync(CmmsDbContext db, PermitTypeInput i, Guid? id, CancellationToken ct)
    {
        var v = new Validator();
        v.Required("code", i.Code, "Code", MaxCode).Required("name", i.Name, "Name", MaxName).MaxLength("nameAr", i.NameAr.Clean(), "Arabic name", MaxName);
        if (i.MaxValidityHours is < 1 or > 168) v.Add("maxValidityHours", ValidityRange);
        if (i.Code.Clean() is { } code && code.Length <= MaxCode && await db.PermitTypes.AnyAsync(x => x.Code == code && x.Id != (id ?? Guid.Empty), ct))
            v.Add("code", $"{code} is already used.");

        var readings = i.GasReadings ?? [];
        var questions = i.Questions ?? [];
        var roles = i.ExtraSignatures ?? [];
        // A null entry can't be read; the sentence stands in for the per-entry checks below.
        if (readings.Contains(null!)) { v.Add("gasReadings", EmptyEntry); readings = []; }
        if (questions.Contains(null!)) { v.Add("questions", EmptyEntry); questions = []; }
        if (roles.Contains(null!)) { v.Add("extraSignatures", EmptyEntry); roles = []; }
        if (i.GasTestRequired && readings.Count == 0 && i.GasReadings?.Contains(null!) != true) v.Add("gasReadings", GasTestNeedsReading);
        if (readings.Select(r => (r.Name ?? "").Trim()).Where(n => n.Length > 0).GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1)) v.Add("gasReadings", GasReadingNeedsOwnName);
        if (readings.Count > MaxGasReadings) v.Add("gasReadings", TooManyGasReadings);
        for (var n = 0; n < readings.Count; n++)
        {
            var (r, at) = (readings[n], $"gasReadings[{n}]");
            v.Required($"{at}.name", r.Name, "Gas reading name", MaxReadingName).MaxLength($"{at}.nameAr", r.NameAr.Clean(), "Arabic gas reading name", MaxReadingName)
                .MaxLength($"{at}.unit", r.Unit.Clean(), "Unit", MaxUnit);
            if (r.Min is { } min && r.Max is { } max && min > max) v.Add($"{at}.min", GasMinAboveMax);
            if (r.Min is { } lo && Math.Abs(lo) >= GasLimitBound) v.Add($"{at}.min", GasLimitTooLarge);
            if (r.Max is { } hi && Math.Abs(hi) >= GasLimitBound) v.Add($"{at}.max", GasLimitTooLarge);
        }

        if (questions.Count > MaxQuestions) v.Add("questions", TooManyQuestions);
        for (var n = 0; n < questions.Count; n++)
            v.Required($"questions[{n}].text", questions[n].Text, "Question", MaxQuestion).MaxLength($"questions[{n}].textAr", questions[n].TextAr.Clean(), "Arabic question", MaxQuestion);

        if (roles.Count > MaxExtraSignatures) v.Add("extraSignatures", TooManyExtraSignatures);
        for (var n = 0; n < roles.Count; n++)
            v.Required($"extraSignatures[{n}].name", roles[n].Name, "Extra signature", MaxRole).MaxLength($"extraSignatures[{n}].nameAr", roles[n].NameAr.Clean(), "Arabic extra signature", MaxRole);

        var needed = (i.QualificationIds ?? []).Distinct().ToList();
        if (needed.Count > QualificationEndpoints.MaxListed) v.Add("qualificationIds", QualificationRules.TooManyListed);
        else if (needed.Count > 0 && await db.Qualifications.CountAsync(q => needed.Contains(q.Id), ct) != needed.Count) v.Add("qualificationIds", QualificationEndpoints.UnknownQualification);
        return v;
    }

    private static void Apply(PermitType t, PermitTypeInput i)
    {
        t.Code = i.Code.Trim(); t.Name = i.Name.Trim(); t.NameAr = i.NameAr.Clean();
        t.GasTestRequired = i.GasTestRequired;
        t.GasReadings = [.. (i.GasReadings ?? []).Select(r => new GasReading(r.Name.Trim(), r.NameAr.Clean(), r.Unit.Clean() ?? "", r.Min, r.Max))];
        t.MaxValidityHours = i.MaxValidityHours; t.NeedsApproval = i.NeedsApproval;
        t.Questions = [.. (i.Questions ?? []).Select(q => new PermitQuestion(q.Text.Trim(), q.TextAr.Clean()))];
        t.ExtraSignatures = [.. (i.ExtraSignatures ?? []).Select(r => new PermitRole(r.Name.Trim(), r.NameAr.Clean()))];
        t.IsActive = i.IsActive;
        if (i.Sequence > 0) t.Sequence = i.Sequence;
        if (i.QualificationIds is not null) t.QualificationIds = QualificationCheck.Union([i.QualificationIds]); // an empty list is kept as none
    }

    private static PermitTypeView View(PermitType t) => new(t.Id, t.Code, t.Name, t.NameAr, t.GasTestRequired, t.GasReadings, t.MaxValidityHours, t.NeedsApproval, t.Questions,
        t.ExtraSignatures, t.IsActive, t.Sequence, Convert.ToBase64String(t.RowVersion), t.QualificationIds ?? []);

    // ---------------- Isolation points ----------------

    private static void MapIsolationPoints(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/isolation-points").WithTags("Safety library");

        // Only the points of the sites the person sees (the model's site filter).
        g.MapGet("/", async (Guid? siteId, Guid? assetId, bool? active, CmmsDbContext db, CancellationToken ct) =>
        {
            var q = db.IsolationPoints.AsNoTracking();
            if (siteId is { } s) q = q.Where(p => p.SiteId == s);
            if (assetId is { } a) q = q.Where(p => p.AssetId == a);
            if (active is { } on) q = q.Where(p => p.IsActive == on);
            return await ViewsAsync(db, await q.OrderBy(p => p.Code).ToListAsync(ct), ct);
        }).RequirePermission(Permissions.WorkOrdersView);

        g.MapPost("/", async (IsolationPointInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var v = await ValidateAsync(db, i, null, ct);
            if (!v.IsValid) return v.Problem();
            var p = new IsolationPoint { Code = "", Where = "" };
            Apply(p, i);
            db.IsolationPoints.Add(p);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/isolation-points/{p.Id}", (await ViewsAsync(db, [p], ct))[0]);
        }).RequirePermission(Permissions.PermitsManage);

        g.MapPut("/{id:guid}", async (Guid id, IsolationPointInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var p = await db.IsolationPoints.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p is null) return Results.NotFound();
            if (Stale(p.RowVersion, i.RowVersion)) return Results.Problem(title: Translator.T(PointChanged), statusCode: 409);
            if ((i.SiteId != p.SiteId || (p.IsActive && !i.IsActive)) && await LockedAsync(db, p, ct)) return Results.Problem(title: Translator.T(PointLocked), statusCode: 409);
            var v = await ValidateAsync(db, i, id, ct);
            if (!v.IsValid) return v.Problem();
            Apply(p, i);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Problem(title: Translator.T(PointChanged), statusCode: 409); }
            return Results.Ok((await ViewsAsync(db, [p], ct))[0]);
        }).RequirePermission(Permissions.PermitsManage);

        g.MapDelete("/{id:guid}", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var p = await db.IsolationPoints.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p is null) return Results.NotFound();
            if (await LockedAsync(db, p, ct)) return Results.Problem(title: Translator.T(PointLocked), statusCode: 409);
            db.IsolationPoints.Remove(p);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.PermitsManage);
    }

    /// <summary>A lock is on the point somewhere: a work order's row for it was applied and not yet signed off as removed (read across sites: the point's use is not the reader's to hide).</summary>
    private static Task<bool> LockedAsync(CmmsDbContext db, IsolationPoint p, CancellationToken ct) =>
        db.WorkOrderIsolations.IgnoreQueryFilters().AnyAsync(r => r.TenantId == p.TenantId && r.IsolationPointId == p.Id && r.AppliedAt != null && r.SignedOffAt == null, ct);

    private static async Task<Validator> ValidateAsync(CmmsDbContext db, IsolationPointInput i, Guid? id, CancellationToken ct)
    {
        var v = new Validator();
        v.Required("code", i.Code, "Code", MaxPointCode).Required("where", i.Where, "Where", MaxWhere).MaxLength("whereAr", i.WhereAr.Clean(), "Arabic where", MaxWhere)
            .MaxLength("verifyNotes", i.VerifyNotes.Clean(), "Check notes", MaxVerifyNotes).MaxLength("verifyNotesAr", i.VerifyNotesAr.Clean(), "Arabic check notes", MaxVerifyNotes)
            .When(!Enum.IsDefined(i.EnergyType), "energyType", "Choose an energy type.")
            .When(!Enum.IsDefined(i.LockType), "lockType", "Choose a lock type.")
            .When(!Enum.IsDefined(i.VerifyMethod), "verifyMethod", "Choose a check method.");

        // The site is one the person sees; the asset and location, when given, belong to it.
        if (!await db.Sites.AnyAsync(s => s.Id == i.SiteId, ct)) v.Add("siteId", "Choose a site.");
        else
        {
            if (i.AssetId is { } a && !await db.Assets.AnyAsync(x => x.Id == a && x.SiteId == i.SiteId, ct)) v.Add("assetId", PointOffSite);
            if (i.LocationId is { } l && !await db.Locations.AnyAsync(x => x.Id == l && x.SiteId == i.SiteId, ct)) v.Add("locationId", PointOffSite);
            // A code is used once per site (live rows; the same code may serve another site).
            if (i.Code.Clean() is { } code && code.Length <= MaxPointCode && await db.IsolationPoints.AnyAsync(x => x.SiteId == i.SiteId && x.Code == code && x.Id != (id ?? Guid.Empty), ct))
                v.Add("code", $"{code} is already used.");
        }
        return v;
    }

    private static void Apply(IsolationPoint p, IsolationPointInput i)
    {
        p.SiteId = i.SiteId; p.AssetId = i.AssetId; p.LocationId = i.LocationId;
        p.Code = i.Code.Trim(); p.Where = i.Where.Trim(); p.WhereAr = i.WhereAr.Clean();
        p.EnergyType = i.EnergyType; p.LockType = i.LockType; p.VerifyMethod = i.VerifyMethod;
        p.VerifyNotes = i.VerifyNotes.Clean(); p.VerifyNotesAr = i.VerifyNotesAr.Clean();
        p.FromAi = i.FromAi; p.IsActive = i.IsActive;
    }

    /// <summary>The points with their site, asset and location names (the reader's language where the record has one).</summary>
    private static async Task<List<IsolationPointView>> ViewsAsync(CmmsDbContext db, List<IsolationPoint> points, CancellationToken ct)
    {
        var siteIds = points.Select(p => p.SiteId).Distinct().ToList();
        var assetIds = points.Where(p => p.AssetId != null).Select(p => p.AssetId!.Value).Distinct().ToList();
        var locationIds = points.Where(p => p.LocationId != null).Select(p => p.LocationId!.Value).Distinct().ToList();
        var sites = await db.Sites.AsNoTracking().Where(s => siteIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var assets = (await db.Assets.AsNoTracking().Where(a => assetIds.Contains(a.Id)).Select(a => new { a.Id, a.Name, a.NameAr }).ToListAsync(ct))
            .ToDictionary(a => a.Id, a => Bilingual.Pick(a.Name, a.NameAr));
        var locations = (await db.Locations.AsNoTracking().Where(l => locationIds.Contains(l.Id)).Select(l => new { l.Id, l.Name, l.NameAr }).ToListAsync(ct))
            .ToDictionary(l => l.Id, l => Bilingual.Pick(l.Name, l.NameAr));
        return [.. points.Select(p => new IsolationPointView(p.Id, p.SiteId, sites.GetValueOrDefault(p.SiteId), p.AssetId, p.AssetId is { } a ? assets.GetValueOrDefault(a) : null,
            p.LocationId, p.LocationId is { } l ? locations.GetValueOrDefault(l) : null, p.Code, p.Where, p.WhereAr, p.EnergyType, p.LockType, p.VerifyMethod,
            p.VerifyNotes, p.VerifyNotesAr, p.FromAi, p.IsActive, Convert.ToBase64String(p.RowVersion)))];
    }
}
