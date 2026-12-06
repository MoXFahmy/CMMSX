using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Identity;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

public static class AssetCategoryEndpoints
{
    public sealed record CategoryInput(string Code, string Name, string? Description, string? Color, bool IsActive = true, decimal? DowntimeCostPerHour = null,
        string? NameAr = null, decimal? ExpectedLifeYears = null);

    public static void MapAssetCategoryEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/asset-categories").WithTags("Asset categories");

        g.MapGet("/", async (CmmsDbContext db, CancellationToken ct) =>
        {
            var counts = await db.Assets.Where(a => a.CategoryId != null).GroupBy(a => a.CategoryId!.Value).Select(x => new { x.Key, C = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.C, ct);
            var cats = await db.AssetCategories.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
            return cats.Select(c => new { c.Id, c.Code, c.Name, c.NameAr, c.Description, c.Color, c.IsActive, c.DowntimeCostPerHour, c.ExpectedLifeYears, AssetCount = counts.GetValueOrDefault(c.Id) });
        }).RequirePermission(Permissions.AssetsView);

        g.MapPost("/", async (CategoryInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var v = await ValidateAsync(input, null, db, ct);
            if (!v.IsValid) return v.Problem();
            var c = CreateCategory(db, input);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/asset-categories/{c.Id}", new { c.Id });
        }).RequirePermission(Permissions.SettingsManage);

        g.MapPut("/{id:guid}", async (Guid id, CategoryInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var c = await db.AssetCategories.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (c is null) return Results.NotFound();
            var v = await ValidateAsync(input, id, db, ct);
            if (!v.IsValid) return v.Problem();
            UpdateCategory(c, input);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { c.Id });
        }).RequirePermission(Permissions.SettingsManage);

        g.MapDelete("/{id:guid}", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var c = await db.AssetCategories.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (c is null) return Results.NotFound();
            if (await db.Assets.AllSites().AnyAsync(a => a.CategoryId == id, ct)) throw new DomainException("This category is used by assets. Re-categorize them first or mark the category inactive.");
            db.AssetCategories.Remove(c);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.SettingsManage);
    }

    /// <summary>The checks that need no database (shared with the import).</summary>
    internal static Validator CategoryRules(CategoryInput i) => new Validator().Required("code", i.Code, "Code", 50).Required("name", i.Name, "Name", 200).MaxLength("nameAr", i.NameAr, "Name (Arabic)", 200).MaxLength("color", i.Color, "Color", 20)
        .When(i.DowntimeCostPerHour is < 0, "downtimeCostPerHour", "Downtime cost can't be negative.")
        .When(i.ExpectedLifeYears is < 0.5m or > 100m, "expectedLifeYears", "Enter between 0.5 and 100 years.");

    internal static AssetCategory CreateCategory(CmmsDbContext db, CategoryInput i)
    {
        var c = new AssetCategory { Code = i.Code.Trim(), Name = i.Name.Trim() };
        UpdateCategory(c, i);
        db.AssetCategories.Add(c);
        return c;
    }

    internal static void UpdateCategory(AssetCategory c, CategoryInput i)
    {
        c.Code = i.Code.Trim(); c.Name = i.Name.Trim(); if (i.NameAr is not null) c.NameAr = i.NameAr.Clean(); c.Description = i.Description.Clean(); c.Color = i.Color.Clean(); c.IsActive = i.IsActive;
        c.DowntimeCostPerHour = i.DowntimeCostPerHour;
        c.ExpectedLifeYears = i.ExpectedLifeYears is { } life ? Math.Round(life, 1) : null;
    }

    private static async Task<Validator> ValidateAsync(CategoryInput i, Guid? id, CmmsDbContext db, CancellationToken ct)
    {
        var v = CategoryRules(i);
        if (!string.IsNullOrWhiteSpace(i.Code) && await db.AssetCategories.AnyAsync(c => c.Code == i.Code.Trim() && c.Id != id, ct)) v.Add("code", "Another category uses this code.");
        return v;
    }
}

public static partial class CustomFieldEndpoints
{
    /// <summary>
    /// A custom field as sent. 0.32.0 added the specification mark, unit, usual range and Arabic label; a caller written before then
    /// leaves them out, so an edit keeps what is stored for any it leaves out (like an asset's NameplateText): for the mark, unit and
    /// Arabic label null leaves it and empty clears it; Min and Max, which have no "empty", change only when sent, and sent as null they
    /// clear. The web sends them all. StarterKey is never set from input.
    /// </summary>
    public sealed record FieldInput(string EntityType, string? Key, string Label, CustomFieldType DataType, List<string>? Options, bool IsRequired,
        int SortOrder, List<Guid>? CategoryIds, bool ShowInList,
        bool? IsSpecification = null, string? Unit = null, string? LabelAr = null)
    {
        private readonly decimal? _min, _max;
        public decimal? Min { get => _min; init { _min = value; MinSent = true; } }
        public decimal? Max { get => _max; init { _max = value; MaxSent = true; } }
        [JsonIgnore] public bool MinSent { get; private init; }
        [JsonIgnore] public bool MaxSent { get; private init; }

        /// <summary>This edit over the stored field: whatever it left out is the stored value (the unit and range only while it stays a number).</summary>
        internal FieldInput Over(CustomFieldDefinition f)
        {
            var number = DataType == CustomFieldType.Number;
            return this with
            {
                IsSpecification = IsSpecification ?? f.IsSpecification,
                Unit = Unit ?? (number ? f.Unit : null),
                Min = MinSent ? Min : number ? f.Min : null,
                Max = MaxSent ? Max : number ? f.Max : null,
                LabelAr = LabelAr ?? f.LabelAr,
            };
        }
    }

    public static void MapCustomFieldEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/custom-fields").WithTags("Custom fields");

        g.MapGet("/", async (string? entityType, CmmsDbContext db, CancellationToken ct) =>
            await db.CustomFields.AsNoTracking().Where(c => entityType == null || c.EntityType == entityType).OrderBy(c => c.SortOrder).ThenBy(c => c.Label)
                .Select(c => new { c.Id, c.EntityType, c.Key, c.Label, c.DataType, c.Options, c.IsRequired, c.SortOrder, c.CategoryIds, c.ShowInList,
                    c.IsSpecification, c.Unit, c.Min, c.Max, c.LabelAr, c.StarterKey })
                .ToListAsync(ct)).RequireAuthorization();

        g.MapPost("/", async (FieldInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var key = string.IsNullOrWhiteSpace(input.Key) ? KeyFrom(input.Label ?? "") : input.Key.Trim();
            var v = await ValidateAsync(input with { Key = key }, null, db, ct);
            if (!v.IsValid) return v.Problem();
            var f = new CustomFieldDefinition { EntityType = input.EntityType, Key = key, Label = input.Label!.Trim() };
            Apply(f, input);
            db.CustomFields.Add(f);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/custom-fields/{f.Id}", new { f.Id });
        }).RequirePermission(Permissions.SettingsManage);

        g.MapPut("/{id:guid}", async (Guid id, FieldInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var f = await db.CustomFields.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (f is null) return Results.NotFound();
            input = input.Over(f); // 0.32.0: what the edit leaves out stays as stored
            var v = await ValidateAsync(input with { Key = f.Key, EntityType = f.EntityType }, id, db, ct, f.StarterKey is not null);
            if (!v.IsValid) return v.Problem();
            f.Label = input.Label.Trim();
            Apply(f, input);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { f.Id });
        }).RequirePermission(Permissions.SettingsManage);

        g.MapDelete("/{id:guid}", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var f = await db.CustomFields.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (f is null) return Results.NotFound();
            db.CustomFields.Remove(f);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.SettingsManage);
    }

    private static void Apply(CustomFieldDefinition f, FieldInput i)
    {
        f.DataType = i.DataType; f.IsRequired = i.IsRequired; f.SortOrder = i.SortOrder; f.ShowInList = i.ShowInList;
        f.Options = (i.Options ?? []).Select(o => o.Trim()).Where(o => o.Length > 0).Distinct().ToList();
        f.CategoryIds = (i.CategoryIds ?? []).Distinct().ToList();
        // 0.32.0: units and ranges belong to numbers only; a known unit is stored as its symbol ("KW" -> "kW"), another as typed.
        var numeric = i.DataType == CustomFieldType.Number;
        f.IsSpecification = i.IsSpecification ?? false; // any field type can be a specification; only the unit and range are number-only
        f.Unit = numeric && i.Unit.Clean() is { } unit ? Units.Normalize(unit) ?? unit : null;
        f.Min = numeric ? i.Min : null; f.Max = numeric ? i.Max : null;
        f.LabelAr = i.LabelAr.Clean();
    }

    private static async Task<Validator> ValidateAsync(FieldInput i, Guid? id, CmmsDbContext db, CancellationToken ct, bool fromStarter = false)
    {
        var v = new Validator().Required("label", i.Label, "Label", 200).Required("key", i.Key, "Key", 100)
            .When(i.EntityType is not "Asset" and not "Location", "entityType", "Unsupported entity type.")
            .When(!Enum.IsDefined(i.DataType), "dataType", "Choose a valid field type.")
            .When(i.DataType == CustomFieldType.Select && (i.Options ?? []).All(string.IsNullOrWhiteSpace), "options", "Add at least one option.")
            .MaxLength("unit", i.Unit, "Unit", 20).MaxLength("labelAr", i.LabelAr, "Label (Arabic)", 200)
            .When(i.DataType != CustomFieldType.Number && (!string.IsNullOrWhiteSpace(i.Unit) || i.Min is not null || i.Max is not null), "unit", "Units and ranges are for number fields.")
            .When(i.Min is { } lo && i.Max is { } hi && lo > hi, "min", "The usual range's lowest value is above its highest.")
            // 0.32.0: a field a starter made belongs to the categories it was attached to; with none it would mean "every category".
            .When(fromStarter && (i.CategoryIds ?? []).Count == 0, "categoryIds", "Pick at least one category, or delete the field.");
        if (!string.IsNullOrWhiteSpace(i.Key) && !KeyPattern().IsMatch(i.Key)) v.Add("key", "Key may contain only letters, digits and underscores.");
        if (!string.IsNullOrWhiteSpace(i.Key) && await db.CustomFields.AnyAsync(c => c.EntityType == i.EntityType && c.Key == i.Key && c.Id != id, ct))
            v.Add("key", "A field with this key already exists.");
        return v;
    }

    public static string KeyFrom(string label)
    {
        var k = NonWord().Replace(label.Trim(), "_").Trim('_');
        if (k.Length == 0) k = "field";
        if (char.IsDigit(k[0])) k = "f_" + k;
        return k.Length > 60 ? k[..60] : k;
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")] private static partial Regex KeyPattern();
    [GeneratedRegex("[^A-Za-z0-9]+")] private static partial Regex NonWord();
}

public static class AttachmentEndpoints
{
    private const long MaxSize = 25 * 1024 * 1024;
    internal const string SignatureKept = "This signature is part of a safety record and can't be deleted.";
    private static readonly Dictionary<string, (string View, string Edit)> EntityPermissions = new()
    {
        ["Asset"] = (Permissions.AssetsView, Permissions.AssetsEdit),
        ["Location"] = (Permissions.LocationsView, Permissions.LocationsManage),
        ["Site"] = (Permissions.LocationsView, Permissions.LocationsManage),
        ["WorkOrder"] = (Permissions.WorkOrdersView, Permissions.WorkOrdersExecute),
        ["WorkRequest"] = (Permissions.RequestsCreate, Permissions.RequestsCreate),
        ["PmTask"] = (Permissions.PmView, Permissions.PmManage),
        ["Part"] = (Permissions.InventoryView, Permissions.InventoryManage),
        ["Supplier"] = (Permissions.PurchasingView, Permissions.SuppliersManage),
        ["PurchaseOrder"] = (Permissions.PurchasingView, Permissions.PurchasingCreate),
        // Purchase requests (0.16.0): anyone who may use requests (checked in AllowedAsync).
        ["PurchaseRequest"] = (Permissions.PurchasingRequest, Permissions.PurchasingRequest),
        // Service contracts (0.17.0).
        ["Contract"] = (Permissions.ContractsView, Permissions.ContractsManage),
        // A category's manuals (0.39.0): anyone who sees assets sees them; the people who manage failure modes add and remove them.
        ["AssetCategory"] = (Permissions.AssetsView, Permissions.FmeaManage),
        // A permit's drawn signatures (0.40.0): anyone who sees work orders sees them; the people who issue permits add them.
        ["Permit"] = (Permissions.WorkOrdersView, Permissions.PermitsIssue),
        // A person's qualification record's files (0.41.0): the people who see people see them; the people who manage people add and remove them.
        ["EmployeeQualification"] = (Permissions.PeopleView, Permissions.PeopleManage),
    };

    // Files are served from the app's own origin, so a file the browser runs as a page (SVG, HTML, any XML) would run
    // its script as the signed-in user. Only these types open in place; everything else is downloaded.
    private static readonly HashSet<string> ShownInPlace = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png", "image/jpeg", "image/gif", "image/webp", "image/bmp", "image/avif", "application/pdf",
    };
    // No script and nothing loaded from anywhere (inline styles only), plus a sandbox. Chrome shows an error page
    // instead of a sandboxed PDF, so PDFs shown in place go without the sandbox: with nosniff the browser only ever
    // reads them as a PDF.
    private const string NoScript = "default-src 'none'; style-src 'unsafe-inline'";
    private const string NoScriptSandboxed = NoScript + "; sandbox";
    private static readonly FileExtensionContentTypeProvider TypesByExtension = new();

    private static string MediaType(string? contentType) =>
        Microsoft.Net.Http.Headers.MediaTypeHeaderValue.TryParse(contentType, out var t) && t.MediaType.HasValue
            ? t.MediaType.Value!.ToLowerInvariant() : "application/octet-stream";

    /// <summary>The stored type comes from the file's extension, not from the browser; failing that, the browser's
    /// type is kept only when it is safe to show in place.</summary>
    /// <summary>Stores an uploaded file and adds its attachment record (not yet saved). The type follows the file's extension.</summary>
    internal static async Task<Attachment> SaveAttachmentAsync(CmmsDbContext db, IFileStorage storage, string entityType, Guid entityId, IFormFile file, CancellationToken ct)
    {
        var fileName = Path.GetFileName(file.FileName);
        var att = new Attachment
        {
            EntityType = entityType, EntityId = entityId, FileName = fileName, ContentType = ContentTypeOf(fileName, file.ContentType), Size = file.Length, StorageKey = "",
        };
        att.StorageKey = $"{db.CurrentTenantId:N}/{entityType.ToLowerInvariant()}/{entityId:N}/{att.Id:N}";
        await using (var s = file.OpenReadStream()) await storage.SaveAsync(att.StorageKey, s, ct);
        db.Attachments.Add(att);
        return att;
    }

    internal static string ContentTypeOf(string fileName, string? claimed)
    {
        if (TypesByExtension.TryGetContentType(fileName, out var type)) return type;
        var media = MediaType(claimed);
        return ShownInPlace.Contains(media) ? media : "application/octet-stream";
    }

    public static void MapAttachmentEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/attachments").WithTags("Attachments").RequireAuthorization();

        g.MapGet("/", async (string entityType, Guid entityId, CmmsDbContext db, HttpContext http, PermissionService perms, CancellationToken ct) =>
        {
            if (!await AllowedAsync(http, perms, entityType, edit: false, db, entityId)) return Results.Forbid();
            if (!await SiteAccess.VisibleAsync(db, entityType, entityId, ct)) return Results.NotFound();
            // A nameplate reading's photos stay out of the list until the reading is saved and one becomes the nameplate photo (0.32.0).
            var rows = await db.Attachments.AsNoTracking().Where(a => a.EntityType == entityType && a.EntityId == entityId && (a.NameplateReadingId == null || a.IsNameplate))
                .OrderByDescending(a => a.CreatedAt).ToListAsync(ct);
            var userIds = rows.Select(r => r.CreatedById).OfType<Guid>().Distinct().ToList();
            var users = await db.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
            // A lock sign-off's caption is CMX's own sentence ("Locks removed — signed by …", 0.40.0): shown in the reader's language.
            return Results.Ok(rows.Select(a => new { a.Id, a.FileName, a.ContentType, a.Size,
                Description = a.SafetyRecord == Attachment.LockSignOff ? Translator.T(a.Description) : a.Description, a.IsPrimaryImage, a.IsSignature, a.SignedBy, a.CreatedAt,
                CreatedBy = a.CreatedById is { } c ? users.GetValueOrDefault(c) : null, a.WorkOrderTaskId, a.SafetyRecord }));
        });

        g.MapPost("/", async (HttpRequest req, CmmsDbContext db, IFileStorage storage, PermissionService perms, CancellationToken ct) =>
        {
            if (!req.HasFormContentType) throw new DomainException("Upload must be multipart/form-data.");
            var form = await req.ReadFormAsync(ct);
            var entityType = form["entityType"].ToString();
            if (!Guid.TryParse(form["entityId"], out var entityId)) throw new DomainException("Missing entity id.");
            if (!await AllowedAsync(req.HttpContext, perms, entityType, edit: true, db, entityId)) return Results.Forbid();
            var exists = entityType switch
            {
                "Asset" => await db.Assets.AnyAsync(a => a.Id == entityId, ct),
                "Location" => await db.Locations.AnyAsync(a => a.Id == entityId, ct),
                "Site" => await db.Sites.AnyAsync(a => a.Id == entityId, ct),
                "WorkOrder" => await db.WorkOrders.AnyAsync(a => a.Id == entityId, ct),
                "WorkRequest" => await db.WorkRequests.AnyAsync(a => a.Id == entityId, ct),
                "PmTask" => await db.PmTasks.AnyAsync(a => a.Id == entityId, ct),
                "Part" => await db.Parts.AnyAsync(a => a.Id == entityId, ct),
                "Supplier" => await db.Suppliers.AnyAsync(a => a.Id == entityId, ct),
                "PurchaseOrder" => await db.PurchaseOrders.AnyAsync(a => a.Id == entityId, ct),
                "PurchaseRequest" => await db.PurchaseRequests.AnyAsync(a => a.Id == entityId, ct),
                "Contract" => await db.Contracts.AnyAsync(a => a.Id == entityId, ct),
                "AssetCategory" => await db.AssetCategories.AnyAsync(a => a.Id == entityId, ct),
                // A person's qualification record (0.41.0): files for the licence or certificate.
                "EmployeeQualification" => await db.EmployeeQualifications.AnyAsync(a => a.Id == entityId, ct),
                _ => false,
            };
            if (!exists) return Results.NotFound();
            // A work order photo taken on one of its checklist steps (0.13.0).
            Guid? stepId = null;
            if (Guid.TryParse(form["stepId"], out var sid))
            {
                if (entityType != "WorkOrder" || !await db.WorkOrderTasks.AnyAsync(t => t.Id == sid && t.WorkOrderId == entityId, ct)) throw new DomainException("This checklist step was removed.");
                stepId = sid;
            }
            // A category's files are manuals (0.39.0): PDFs up to 20 MB, checked before the general size rule so a bigger one gets the 20 MB text.
            if (entityType == "AssetCategory")
                foreach (var file in form.Files.Where(f => f.Length > 0))
                    if (await Fmea.ManualReading.RefusalAsync(file, ct) is { } refusal) throw new DomainException(refusal);
            // Sizes are checked before anything is stored, so a too-large third file doesn't leave the first two behind.
            if (form.Files.FirstOrDefault(f => f.Length > MaxSize) is { } tooLarge) throw new DomainException($"{tooLarge.FileName} is larger than 25 MB.");
            var saved = new List<Attachment>();
            foreach (var file in form.Files.Where(f => f.Length > 0))
            {
                var att = await SaveAttachmentAsync(db, storage, entityType, entityId, file, ct);
                att.WorkOrderTaskId = stepId;
                saved.Add(att);
            }
            await Housekeeping.SaveOrRemoveFilesAsync(storage, saved.Select(a => a.StorageKey).ToList(), () => db.SaveChangesAsync(ct), ct);
            return Results.Ok(saved.Select(a => new { a.Id, a.FileName }));
        }).DisableAntiforgery();

        g.MapGet("/{id:guid}/content", async (Guid id, bool? download, CmmsDbContext db, IFileStorage storage, HttpContext http, PermissionService perms, CancellationToken ct) =>
        {
            var a = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a is null || !await SiteAccess.VisibleAsync(db, a.EntityType, a.EntityId, ct)) return Results.NotFound();
            if (!await AllowedAsync(http, perms, a.EntityType, edit: false, db, a.EntityId)) return Results.Forbid();
            var stream = await storage.OpenReadAsync(a.StorageKey, ct);
            if (stream is null) return Results.NotFound();
            // Decided from the stored type at every request, so files uploaded before types were checked are covered too.
            var type = MediaType(a.ContentType);
            var inline = download != true && ShownInPlace.Contains(type);
            http.Response.Headers.CacheControl = "private, max-age=3600";
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            http.Response.Headers.ContentSecurityPolicy = inline && type == "application/pdf" ? NoScript : NoScriptSandboxed;
            if (inline)
            {
                // Shown in the browser, but saved under its own name (the Android app downloads PDFs it cannot show).
                var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline");
                disposition.SetHttpFileName(a.FileName);
                http.Response.Headers.ContentDisposition = disposition.ToString();
            }
            return Results.File(stream, a.ContentType, inline ? null : a.FileName, enableRangeProcessing: true);
        });

        g.MapPut("/{id:guid}/primary", async (Guid id, CmmsDbContext db, HttpContext http, PermissionService perms, CancellationToken ct) =>
        {
            var a = await db.Attachments.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a is null || !await SiteAccess.VisibleAsync(db, a.EntityType, a.EntityId, ct)) return Results.NotFound();
            if (!await AllowedAsync(http, perms, a.EntityType, edit: true, db, a.EntityId)) return Results.Forbid();
            if (!a.ContentType.StartsWith("image/")) throw new DomainException("Only images can be the primary photo.");
            await db.Attachments.Where(x => x.EntityType == a.EntityType && x.EntityId == a.EntityId && x.Id != id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsPrimaryImage, false), ct);
            a.IsPrimaryImage = true;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapDelete("/{id:guid}", async (Guid id, CmmsDbContext db, IFileStorage storage, HttpContext http, PermissionService perms, CancellationToken ct) =>
        {
            var a = await db.Attachments.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a is null || !await SiteAccess.VisibleAsync(db, a.EntityType, a.EntityId, ct)) return Results.NotFound();
            if (!await AllowedAsync(http, perms, a.EntityType, edit: true, db, a.EntityId)) return Results.Forbid();
            // A permit's or a lock sign-off's signature stays with its safety record (0.40.0, F27), whatever the caller's scope: marked when it was saved
            // (so a re-applied lock's earlier sign-off stays kept), or still named by a signature or lock row of its own record (pictures saved before the mark).
            if (a.SafetyRecord is not null
                || (a.EntityType == "Permit" && await db.PermitSignatures.IgnoreQueryFilters()
                    .AnyAsync(s => s.TenantId == a.TenantId && s.PermitId == a.EntityId && s.AttachmentId == a.Id, ct))
                || (a.EntityType == "WorkOrder" && await db.WorkOrderIsolations.IgnoreQueryFilters()
                    .AnyAsync(i => i.TenantId == a.TenantId && i.WorkOrderId == a.EntityId && i.SignOffAttachmentId == a.Id, ct)))
                throw new DomainException(SignatureKept, 409);
            db.Attachments.Remove(a);
            await db.SaveChangesAsync(ct);
            await storage.DeleteAsync(a.StorageKey, ct);
            return Results.NoContent();
        });
    }

    private static async Task<bool> AllowedAsync(HttpContext http, PermissionService perms, string entityType, bool edit, CmmsDbContext db, Guid entityId)
    {
        if (!EntityPermissions.TryGetValue(entityType, out var p)) return false;
        var userId = Guid.Parse(http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
        if (entityType == "PurchaseRequest") return await PurchaseRequestEndpoints.FilesAllowedAsync(db, await perms.GetAsync(userId), userId, entityId, edit);
        return (await perms.GetAsync(userId)).Contains(edit ? p.Edit : p.View);
    }
}

public static class AuditEndpoints
{
    /// <summary>History that needs more than seeing the record: a person's sign-ins and details, roles, and the organization's settings.</summary>
    private static readonly Dictionary<string, string> Restricted = new()
    {
        ["AppUser"] = Permissions.UsersManage, ["Role"] = Permissions.UsersManage, ["Tenant"] = Permissions.SettingsManage,
    };

    public static void MapAuditEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/audit", async (string entityType, Guid entityId, HttpContext http, PermissionService perms, CmmsDbContext db, CancellationToken ct) =>
        {
            // Users' sign-ins and profile changes, roles and organization settings (0.25.0) only for those who manage them.
            if (Restricted.TryGetValue(entityType, out var needs))
            {
                var userId = Guid.Parse(http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
                if (!(await perms.GetAsync(userId)).Contains(needs)) return Results.Forbid();
            }
            if (!await SiteAccess.VisibleAsync(db, entityType, entityId, ct)) return Results.NotFound();
            // The record's own changes and its child rows' (0.25.0: labour lines, comments, files…), with where each came from. The
            // record's own are taken apart, so a long checklist doesn't push its creation out of the tab.
            var own = await db.AuditEntries.AsNoTracking().Where(a => a.EntityType == entityType && a.EntityId == entityId && a.ParentType == null)
                .OrderByDescending(a => a.Timestamp).Take(200).ToListAsync(ct);
            var lines = await db.AuditEntries.AsNoTracking().Where(a => a.ParentType == entityType && a.ParentId == entityId)
                .OrderByDescending(a => a.Timestamp).Take(300).ToListAsync(ct);
            // A record from 4CSQL with no history of its own (0.29.7: an import writes no line per record): "Imported from 4CSQL".
            if (own.Count == 0 && lines.Count == 0 && await ActivityEndpoints.ImportedAtAsync(db, entityType, entityId, ct) is { } importedAt)
                return Results.Ok(new[] { new { Id = Guid.Empty, Action = FourC.Cmms.Migration.LegacyImporter.ImportedAction, Changes = (string?)null,
                    UserName = ActivityEndpoints.ImportedBy, Timestamp = importedAt, EntityType = entityType, EntityId = entityId, Source = "Import", ChangeId = Guid.Empty } });
            return Results.Ok(own.Concat(lines).OrderByDescending(a => a.Timestamp)
                .Select(a => new { a.Id, a.Action, Changes = StoredText.Changes(a.Changes), a.UserName, a.Timestamp, a.EntityType, a.EntityId, a.Source, a.ChangeId }));
        }).WithTags("Audit").RequireAuthorization();
    }
}

/// <summary>Records reached by type and id (attachments, the audit trail) answer "not found" outside the person's sites.</summary>
public static class SiteAccess
{
    public static async Task<bool> VisibleAsync(CmmsDbContext db, string entityType, Guid id, CancellationToken ct)
    {
        if (db.CurrentSiteIds is null) return true; // no limit: as before (the audit trail of a deleted record stays readable)
        return entityType switch
        {
            "Site" => await db.Sites.AnyAsync(x => x.Id == id, ct),
            "Location" => await db.Locations.AnyAsync(x => x.Id == id, ct),
            "Asset" => await db.Assets.AnyAsync(x => x.Id == id, ct),
            "WorkRequest" => await db.WorkRequests.AnyAsync(x => x.Id == id, ct),
            "WorkOrder" => await db.WorkOrders.AnyAsync(x => x.Id == id, ct),
            "PmSchedule" => await db.PmSchedules.AnyAsync(x => x.Id == id, ct),
            "Store" => await db.Stores.AnyAsync(x => x.Id == id, ct),
            "PurchaseOrder" => await db.PurchaseOrders.AnyAsync(x => x.Id == id, ct),
            "PurchaseRequest" => await db.PurchaseRequests.AnyAsync(x => x.Id == id, ct),
            "Contract" => await db.Contracts.AnyAsync(x => x.Id == id, ct),
            "Team" => await db.Teams.AnyAsync(x => x.Id == id, ct),
            "Meter" => await db.Meters.AnyAsync(x => x.Id == id, ct),
            "DowntimeEvent" => await db.DowntimeEvents.AnyAsync(x => x.Id == id, ct),
            // 0.40.0: a permit follows its work order.
            "Permit" => await db.Permits.AnyAsync(x => x.Id == id, ct),
            // 0.41.0: a person's qualification record is organization-wide (employees have no site filter); a checkout and a work order's planned
            // tool follow their site and work order.
            "EmployeeQualification" => await db.EmployeeQualifications.AnyAsync(x => x.Id == id, ct),
            "ToolCheckout" => await db.ToolCheckouts.AnyAsync(x => x.Id == id, ct),
            "WorkOrderTool" => await db.WorkOrderTools.AnyAsync(x => x.Id == id, ct),
            // Rows of a site's records: visible when their record is (their own site filters say so).
            "WorkOrderLabor" => await db.WorkOrderLabor.AnyAsync(x => x.Id == id, ct),
            "WorkOrderPart" => await db.WorkOrderParts.AnyAsync(x => x.Id == id, ct),
            "WorkOrderCost" => await db.WorkOrderCosts.AnyAsync(x => x.Id == id, ct),
            "WorkOrderTask" => await db.WorkOrderTasks.AnyAsync(x => x.Id == id, ct),
            "WorkOrderComment" => await db.WorkOrderComments.AnyAsync(x => x.Id == id, ct),
            "StockLevel" => await db.StockLevels.AnyAsync(x => x.Id == id, ct),
            "StockTransaction" => await db.StockTransactions.AnyAsync(x => x.Id == id, ct),
            "AssetPart" => await db.AssetParts.AnyAsync(x => x.Id == id, ct),
            "AssetTransfer" => await db.AssetTransfers.AnyAsync(x => x.Id == id, ct),
            "PurchaseOrderLine" => await db.PurchaseOrderLines.AnyAsync(x => x.Id == id, ct),
            // Shared by every site.
            "Part" or "PartGroup" or "Supplier" or "PmTask" or "Employee" or "Trade" or "FailureCode" or "AssetCategory" or "CustomFieldDefinition" => true,
            _ => false, // anything else: not shown to people with limited access
        };
    }
}
