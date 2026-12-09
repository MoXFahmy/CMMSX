// 4CSQL → CMX cloud importer.
// Reads a legacy 4CSQL (SQL Server) database and upserts sites, departments, locations, asset categories,
// assets (incl. nameplate fields, parent/child links) and transfer history into a tenant, then its work, PM, materials and lists.
// Idempotent: every imported record carries a LegacyRef, so re-running updates instead of duplicating.
// 0.29.7: it saves in small batches, a re-run finishes a stopped or failed run, and it writes one activity line per run.
using System.Diagnostics;
using System.Reflection;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace FourC.Cmms.Migration;

/// <summary>
/// How an import runs. Its changes are recorded under <paramref name="ActorName"/>; no save writes more than <paramref name="BatchSize"/> rows.
/// <paramref name="Mirror"/> (0.45.0 shadow sync) also removes, in a last stage, the records that came from 4CSQL and that 4CSQL no longer has,
/// unless the removal guard holds their kind back (<see cref="MirrorGuard"/>); <paramref name="ApplyRemovals"/> lets the "none returned" and
/// "more than 10 %" holds through, for this run only (D7). A normal import removes nothing.
/// </summary>
public sealed record LegacyImportOptions(string ActorName, int BatchSize = ImportBatch.Size, bool Mirror = false, bool ApplyRemovals = false);

/// <summary>
/// Where an import is: stage <paramref name="Step"/> of <paramref name="Steps"/> (<see cref="LegacyImporter.Stages"/>), and
/// <paramref name="Done"/> of the stage's <paramref name="Total"/> rows (0 while the stage doesn't know its size).
/// </summary>
public sealed record LegacyProgress(string Stage, int Step, int Steps, long Done, long Total);

/// <summary>
/// The 4CSQL importer (0.29.7: a library; the command line and the app's import machine run it). It reads the 4CSQL database
/// through <c>legacy</c> and writes into an existing organization. It never runs migrations and never creates the organization.
/// It runs on the live database while other clients work, so it saves in small transactions (<see cref="LegacyImportOptions.BatchSize"/>
/// rows at most), and what it saved stays when it is stopped: running it again finishes the job. It writes no activity line per record,
/// only one for the run (<see cref="ImportedAction"/>).
/// </summary>
public static class LegacyImporter
{
    /// <summary>The action of an import's activity line, and of the line a record it brought shows while it has no history of its own.</summary>
    public const string ImportedAction = "ImportedFrom4CSQL";

    /// <summary>The stages an import reports, in the order it goes through them. The last runs only in a mirror sync (0.45.0).</summary>
    public static IReadOnlyList<string> Stages { get; } =
    [
        "Reading 4CSQL", "Sites and locations", "Assets", "Transfers", "People and requests", "Work orders", "Work order details",
        "PM", "PM steps", "Parts and stock", "PM parts", "Lists", RemoveStage,
    ];

    /// <summary>A mirror sync's last stage: it removes what 4CSQL no longer has, after every read pass of the run finished.</summary>
    public const string RemoveStage = "Removing what 4CSQL no longer has";

    /// <summary>
    /// The context an import into <paramref name="tenantId"/> writes through: its changes come from "Import", under <paramref name="actorName"/>,
    /// with no activity line per record.
    /// </summary>
    public static CmmsDbContext ContextFor(DbContextOptions<CmmsDbContext> options, Guid tenantId, string actorName) =>
        new(options, new FixedTenantContext(tenantId, null, actorName, "Import", recordsChanges: false));

    /// <summary>Imports into <paramref name="tenantId"/> through a context of its own (<see cref="ContextFor"/>).</summary>
    public static async Task<LegacyReport> RunAsync(SqlConnection legacy, DbContextOptions<CmmsDbContext> target, Guid tenantId, LegacyImportOptions options,
        IProgress<LegacyProgress>? progress, CancellationToken ct)
    {
        await using var db = ContextFor(target, tenantId, options.ActorName);
        return await RunAsync(legacy, db, tenantId, options, progress, ct);
    }

    /// <summary>
    /// Imports through <paramref name="db"/>, which the caller owns (the command line's dry run wraps it in a transaction it rolls back). The
    /// import lets go of what it tracks as it saves, so the context's change tracker is empty afterwards.
    /// </summary>
    public static Task<LegacyReport> RunAsync(SqlConnection legacy, CmmsDbContext db, Guid tenantId, LegacyImportOptions options,
        IProgress<LegacyProgress>? progress, CancellationToken ct) =>
        RunAsync(legacy, db, tenantId, options, progress, log: null, ct);

    /// <summary>The command line's form: <paramref name="log"/> gets the running commentary it prints (row counts, batches, skipped queries).</summary>
    internal static async Task<LegacyReport> RunAsync(SqlConnection legacy, CmmsDbContext db, Guid tenantId, LegacyImportOptions options,
        IProgress<LegacyProgress>? progress, Action<string>? log, CancellationToken ct)
    {
        // The reads happen in one snapshot when 4CSQL allows it (D11); it ends after the last read, or when the run throws.
        var snapshot = new SnapshotScope(legacy);
        try { return await RunCoreAsync(legacy, db, tenantId, options, progress, log, snapshot, ct); }
        finally { await snapshot.EndAsync(); }
    }

    /// <summary>The snapshot of one run: started once before the first read, ended once (by the run after its last read, or on the way out).</summary>
    private sealed class SnapshotScope(SqlConnection legacy)
    {
        private bool _active;
        public async Task<bool> BeginAsync(CancellationToken ct) => _active = await LegacySnapshot.BeginAsync(legacy, ct);
        public async Task EndAsync()
        {
            if (!_active) return;
            _active = false;
            await LegacySnapshot.EndAsync(legacy, CancellationToken.None);
        }
    }

    private static async Task<LegacyReport> RunCoreAsync(SqlConnection legacy, CmmsDbContext db, Guid tenantId, LegacyImportOptions options,
        IProgress<LegacyProgress>? progress, Action<string>? log, SnapshotScope snapshot, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var report = new LegacyReport();
        var run = new ImportProgress(progress, log, ct);
        var b = new ImportBatcher(db, run, options.BatchSize, ct, report.Warn);
        // Every 4CSQL key read, by kind (kept on every run; only a mirror sync removes by it).
        var book = new MirrorBook(options.Mirror);
        report.Mirror = options.Mirror;
        void Skipped(string message) { report.Warn(message); run.Log($"  ! {message}"); }

        run.Start("Reading 4CSQL");
        report.Snapshot = await snapshot.BeginAsync(ct);
        report.LegacyVersion = await Legacy.VersionAsync(legacy, report.Warn, ct);
        var data = await Legacy.LoadAsync(legacy, Skipped, ct);
        run.Log($"Legacy rows: {data.Sites.Count} sites, {data.Departments.Count} departments, {data.Locations.Count} locations, " +
                $"{data.Categories.Count} categories, {data.Assets.Count} assets, {data.Siblings.Count} parent links, {data.Transfers.Count} transfers");

        var ci = StringComparer.OrdinalIgnoreCase;
        string K(string? s) => (s ?? "").Trim();

        // ---------- Terminology (legacy "relable" table) ----------
        run.Start("Sites and locations", data.Sites.Count + data.Departments.Count + data.Locations.Count);
        var tenant = await db.Tenants.FirstAsync(t => t.Id == tenantId, ct);
        foreach (var (from, to) in data.Relabels)
        {
            var target = K(to);
            if (target.Length == 0) continue;
            switch (K(from).ToLowerInvariant())
            {
                case "site": tenant.Settings.Terminology.Site = target; tenant.Settings.Terminology.Sites = target + "s"; break;
                case "location": tenant.Settings.Terminology.Location = target; tenant.Settings.Terminology.Locations = target + "s"; break;
                case "asset": tenant.Settings.Terminology.Asset = target; tenant.Settings.Terminology.Assets = target + "s"; break;
                case "department" or "departments" or "dept" or "section":
                    report.Warn($"Legacy label '{from}' was renamed '{to}'; departments are imported as top-level Area locations."); break;
                default: break; // branding or other UI relabels do not affect the data model

            }
        }
        tenant.Settings = Clone(tenant.Settings);
        await b.KeepAsync(); // the organization's row

        // ---------- Sites ----------
        var sites = await db.Sites.IgnoreQueryFilters().Where(s => s.TenantId == tenantId && !s.IsDeleted).ToListAsync(ct);
        var siteByRef = sites.Where(s => s.LegacyRef != null).ToDictionary(s => s.LegacyRef!, ci);
        Site UpsertSite(string code, string? name)
        {
            var key = $"site:{code}";
            if (!siteByRef.TryGetValue(key, out var s))
            {
                s = sites.FirstOrDefault(x => ci.Equals(x.Code, code)) ?? new Site { Code = Trunc(code, 50)!, Name = "" };
                if (s.TenantId == Guid.Empty) { db.Sites.Add(s); report.Created("Site"); } else report.Updated("Site");
                s.LegacyRef = key;
                siteByRef[key] = s;
            }
            else report.Updated("Site");
            s.Name = Trunc(string.IsNullOrWhiteSpace(name) ? code : name.Trim(), 200)!;
            return s;
        }
        foreach (var s in data.Sites)
        {
            book.Seen("Site", $"site:{K(s.SiteCode)}");
            UpsertSite(K(s.SiteCode), s.Sitename);
            await b.KeepAsync();
        }
        Site? fallbackSite = null;
        // A site this run saw in 4CSQL first (R10), so no record is placed on a site 4CSQL deleted; then any other; then LEGACY.
        Site DefaultSite() => fallbackSite ??= siteByRef.Values.FirstOrDefault(s => book.SeenOf("Site").Contains(s.LegacyRef!))
            ?? siteByRef.Values.FirstOrDefault() ?? UpsertSite("LEGACY", "Imported (no site)");
        Site SiteFor(string? code) => !string.IsNullOrWhiteSpace(code) && siteByRef.TryGetValue($"site:{K(code)}", out var s) ? s : DefaultSite();
        // The site records without one go to: made now when 4CSQL has no site, so it is saved (and counted) with the sites.
        DefaultSite();
        await b.KeepAsync();
        await b.FlushAsync();

        // ---------- Departments → top-level "Area" locations; Locations → children ----------
        var locs = await db.Locations.IgnoreQueryFilters().Where(l => l.TenantId == tenantId && !l.IsDeleted).ToListAsync(ct);
        var locByRef = locs.Where(l => l.LegacyRef != null).ToDictionary(l => l.LegacyRef!, ci);
        Location UpsertLocation(string key, Site site, Location? parent, string code, string name, LocationType type, Action<Location>? apply = null)
        {
            if (!locByRef.TryGetValue(key, out var l))
            {
                l = new Location { SiteId = site.Id, Code = "", Name = "" , LegacyRef = key };
                db.Locations.Add(l); locByRef[key] = l; report.Created(type == LocationType.Area ? "Department" : "Location");
            }
            else report.Updated(type == LocationType.Area ? "Department" : "Location");
            l.SiteId = site.Id; l.ParentId = parent?.Id; l.Type = type;
            l.Code = Trunc(code, 100)!; l.Name = Trunc(string.IsNullOrWhiteSpace(name) ? code : name.Trim(), 300)!;
            l.Path = (parent?.Path ?? "/") + Location.Segment(l.Id); l.Depth = parent is null ? 0 : parent.Depth + 1;
            apply?.Invoke(l);
            return l;
        }
        // Departments and locations share one code space per site in the cloud edition (4CSQL allows a section and a location
        // to have the same code), so a clashing code gets a numeric suffix. Deterministic, so re-runs give the same codes.
        var usedCodes = new HashSet<string>(ci);
        string UniqueCode(Site site, string code, string what)
        {
            if (usedCodes.Add($"{site.Id}|{code}")) return code;
            for (var n = 2; ; n++)
                if (usedCodes.Add($"{site.Id}|{code}-{n}")) { report.Warn($"{what} {code}: code already used in site {site.Code}; imported as {code}-{n}."); return $"{code}-{n}"; }
        }
        var deptByCode = new Dictionary<string, Location>(ci);
        foreach (var d in data.Departments)
        {
            book.Seen("Department", $"dept:{K(d.SiteCode)}|{K(d.DepartmentNo)}");
            var site = SiteFor(d.SiteCode);
            var node = UpsertLocation($"dept:{K(d.SiteCode)}|{K(d.DepartmentNo)}", site, null, UniqueCode(site, K(d.DepartmentNo), "Department"), d.DepartmentDescription ?? "", LocationType.Area,
                l => { l.IsActive = d.Active ?? true; l.Latitude = ParseDouble(d.Latitude); l.Longitude = ParseDouble(d.Longitude); });
            deptByCode.TryAdd($"{K(d.SiteCode)}|{K(d.DepartmentNo)}", node);
            deptByCode.TryAdd(K(d.DepartmentNo), node);
            await b.KeepAsync();
        }
        Location? Dept(string? site, string? dept) =>
            string.IsNullOrWhiteSpace(dept) ? null : deptByCode.GetValueOrDefault($"{K(site)}|{K(dept)}") ?? deptByCode.GetValueOrDefault(K(dept));

        var locByCode = new Dictionary<string, Location>(ci);
        foreach (var l in data.Locations)
        {
            book.Seen("Location", $"loc:{K(l.LocationNo)}");
            var dept = Dept(l.SiteCode, l.DeptNo);
            var site = string.IsNullOrWhiteSpace(l.SiteCode) && dept is not null ? sites.Concat(siteByRef.Values).First(s => s.Id == dept.SiteId) : SiteFor(l.SiteCode);
            if (dept is not null && dept.SiteId != site.Id) { report.Warn($"Location {l.LocationNo}: department {l.DeptNo} belongs to another site; placed at site root."); dept = null; }
            var code = UniqueCode(site, K(l.LocationNo), "Location");
            locByCode[K(l.LocationNo)] = UpsertLocation($"loc:{K(l.LocationNo)}", site, dept, code, l.LocationDescription ?? "", LocationType.Space, x =>
            {
                x.NotesToTechnician = Trunc(l.NotetoTech, 4000);
                x.Criticality = MapCriticality(l.LocCriticality);
            });
            await b.KeepAsync();
        }
        await b.EndAsync();

        // ---------- Asset categories ----------
        run.Start("Assets", data.Assets.Count);
        var cats = await db.AssetCategories.IgnoreQueryFilters().Where(c => c.TenantId == tenantId && !c.IsDeleted).ToListAsync(ct);
        var catByCode = new Dictionary<string, AssetCategory>(ci);
        foreach (var c in cats) catByCode.TryAdd(c.Code, c);
        foreach (var c in data.Categories)
        {
            var code = Trunc(K(c.AssetCatCode), 50)!;
            book.Seen("Category", $"cat:{code}");
            if (!catByCode.TryGetValue(code, out var cat)) { cat = new AssetCategory { Code = code, Name = "" }; db.AssetCategories.Add(cat); catByCode[code] = cat; report.Created("Category"); }
            else report.Updated("Category");
            cat.LegacyRef = $"cat:{code}";
            cat.Name = Trunc(string.IsNullOrWhiteSpace(c.AssetCategory) ? code : c.AssetCategory.Trim(), 200)!;
            await b.KeepAsync();
        }
        await b.FlushAsync();

        // ---------- Custom fields from nameplate columns (labels from the customer's own captions) ----------
        var fields = await db.CustomFields.IgnoreQueryFilters().Where(f => f.TenantId == tenantId && !f.IsDeleted && f.EntityType == "Asset").ToListAsync(ct);
        var usedNameplates = Enumerable.Range(1, 30).Where(n => data.Assets.Any(a => !string.IsNullOrWhiteSpace(a.Nameplate(n)))).ToList();
        foreach (var n in usedNameplates)
        {
            var key = $"nameplate_{n}";
            var label = data.NameplateCaptions.GetValueOrDefault(n) is { Length: > 0 } cap ? cap : $"Additional Info {n}";
            var f = fields.FirstOrDefault(x => x.Key == key);
            if (f is null) { f = new CustomFieldDefinition { EntityType = "Asset", Key = key, Label = "" }; db.CustomFields.Add(f); report.Created("Custom field"); }
            f.Label = Trunc(label, 200)!; f.SortOrder = n; f.LegacyRef = $"nameplate:{n}";
            await b.KeepAsync();
        }
        await b.FlushAsync();

        // ---------- Assets ----------
        var statusNames = data.Statuses.ToDictionary(s => s.AssetStatusID, s => (s.AssetStatusDesc ?? "").Trim().ToLowerInvariant());
        var warrantyNames = data.Warranty.ToDictionary(w => w.Warranty_contractID, w => (w.Warranty_contract ?? "").Trim().ToLowerInvariant());
        var assets = await db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == tenantId && !a.IsDeleted).ToListAsync(ct);
        var assetByNumber = new Dictionary<string, Asset>(ci);
        foreach (var a in assets) assetByNumber.TryAdd(a.AssetNumber, a);
        var assetCount = 0;
        foreach (var r in data.Assets)
        {
            run.Advance();
            var number = Trunc(K(r.AssetNumber), 100)!;
            if (number.Length == 0) { report.Warn("Skipped an asset with an empty asset number."); continue; }
            book.Seen("Asset", $"asset:{number}"); // R18: a row without a key can make no record, so it is not seen
            var loc = locByCode.GetValueOrDefault(K(r.LocationNo)) ?? Dept(r.SiteCode, r.DepartmentNo);
            var site = loc is not null ? siteByRef.Values.First(s => s.Id == loc.SiteId) : SiteFor(r.SiteCode);
            if (!string.IsNullOrWhiteSpace(r.LocationNo) && !locByCode.ContainsKey(K(r.LocationNo))) report.Warn($"Asset {number}: location '{r.LocationNo}' not found.");
            if (!assetByNumber.TryGetValue(number, out var a)) { a = new Asset { AssetNumber = number, Name = "" }; db.Assets.Add(a); assetByNumber[number] = a; report.Created("Asset"); }
            else report.Updated("Asset");
            a.LegacyRef = $"asset:{number}";
            a.Name = Trunc(FirstLine(r.AssetDescription) ?? number, 300)!;
            a.Description = r.AssetDescription is { } desc && desc.Trim() != a.Name ? Trunc(desc.Trim(), 4000) : null;
            a.SiteId = site.Id; a.LocationId = loc?.Id;
            a.CategoryId = !string.IsNullOrWhiteSpace(r.AssetCatCode) && catByCode.TryGetValue(K(r.AssetCatCode), out var cat) ? cat.Id : null;
            a.Status = MapStatus(r.Status is { } st ? statusNames.GetValueOrDefault(st) : null);
            a.Criticality = MapCriticality(r.Criticality);
            a.Manufacturer = Trunc(r.Manufacturer, 200); a.Model = Trunc(r.ModelNumber, 200); a.SerialNumber = Trunc(r.SerialNumber, 200);
            a.OperationNumber = Trunc(r.OpNo, 50);
            a.CommissionedOn = ToDate(r.DateAcquired); a.DisposedOn = ToDate(r.DataDisposed) ?? ToDate(r.DateSold);
            a.PurchasePrice = Money(r.PurchasePrice ?? r.Price); a.CurrentValue = Money(r.CurrentValue); a.SalvageValue = Money(r.SalvageValue);
            a.ExpectedLifeYears = Money(r.EstLife); a.DowntimeCostPerHour = Money((double?)r.DowntimeCostPerHour);
            var w = r.Warranty_Contract is { } wc ? warrantyNames.GetValueOrDefault(wc) : null;
            a.WarrantyType = w is null || w == "none" ? (r.Warranty_ContractExpiry is null ? WarrantyType.None : WarrantyType.Warranty) : w.StartsWith("contract") ? WarrantyType.ServiceContract : WarrantyType.Warranty;
            a.WarrantyExpiresOn = ToDate(r.Warranty_ContractExpiry); a.WarrantyNotes = Trunc(r.Warranty_ContractNotes, 4000);
            a.Notes = Trunc(r.Comments, 4000); a.NotesToTechnician = Trunc(r.NotesToTech, 4000);
            var custom = new Dictionary<string, string?>(a.CustomFields);
            foreach (var n in usedNameplates) { var v = r.Nameplate(n); if (!string.IsNullOrWhiteSpace(v)) custom[$"nameplate_{n}"] = Trunc(v.Trim(), 4000); }
            a.CustomFields = custom;
            await b.KeepAsync();
            if (++assetCount % b.Size == 0) run.Log($"  … {assetCount} assets");
        }
        await b.FlushAsync();

        // ---------- Parent/child links (legacy sibling: AssetNo = parent, Sibling = child) ----------
        var parentOf = new Dictionary<Guid, Guid?>();
        foreach (var a in assetByNumber.Values) parentOf[a.Id] = a.ParentAssetId;
        bool CreatesCycle(Guid child, Guid parent)
        {
            Guid? cursor = parent;
            for (var i = 0; cursor is not null && i < 50; i++) { if (cursor == child) return true; cursor = parentOf.GetValueOrDefault(cursor.Value); }
            return false;
        }
        foreach (var s in data.Siblings)
        {
            if (!assetByNumber.TryGetValue(K(s.AssetNo), out var parent) || !assetByNumber.TryGetValue(K(s.Sibling), out var child)) { report.Warn($"Parent link {s.AssetNo} → {s.Sibling}: asset missing."); continue; }
            if (child.Id == parent.Id || CreatesCycle(child.Id, parent.Id)) { report.Warn($"Parent link {s.AssetNo} → {s.Sibling}: would create a cycle, skipped."); continue; }
            if (child.ParentAssetId != parent.Id)
            {
                child.ParentAssetId = parent.Id; parentOf[child.Id] = parent.Id; report.Updated("Parent link");
                await b.KeepAsync();
            }
        }
        await b.EndAsync();

        // ---------- Transfer history ----------
        run.Start("Transfers", data.Transfers.Count);
        var existingTransfers = (await db.AssetTransfers.IgnoreQueryFilters().Where(t => t.TenantId == tenantId && t.LegacyRef != null).Select(t => t.LegacyRef!).ToListAsync(ct)).ToHashSet(ci);
        foreach (var t in data.Transfers) book.Seen("Transfer", $"transfer:{t.TransferId}");
        var orphanTransfers = data.Transfers.Count(t => !assetByNumber.ContainsKey(K(t.AssetNo)));
        if (orphanTransfers > 0) report.Warn($"{orphanTransfers} transfer(s) belong to assets that no longer exist in 4CSQL; skipped.");
        foreach (var group in data.Transfers.GroupBy(t => K(t.AssetNo), ci))
        {
            if (!assetByNumber.TryGetValue(group.Key, out var asset)) continue;
            (Guid? site, Guid? loc) previous = (null, null);
            foreach (var t in group.OrderBy(t => t.TransferDate).ThenBy(t => t.TransferId))
            {
                var toLoc = locByCode.GetValueOrDefault(K(t.LocationNo));
                var toSite = toLoc is not null ? toLoc.SiteId : SiteFor(t.SiteCode).Id;
                var key = $"transfer:{t.TransferId}";
                if (!existingTransfers.Contains(key))
                {
                    var transfer = new AssetTransfer
                    {
                        TenantId = tenantId, AssetId = asset.Id, FromSiteId = previous.site, FromLocationId = previous.loc, ToSiteId = toSite, ToLocationId = toLoc?.Id,
                        Reason = Trunc(string.Join(" · ", new[] { t.TransferType, t.Remarks }.Where(x => !string.IsNullOrWhiteSpace(x))), 1000),
                        TransferredAt = t.TransferDate is { } d ? new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)) : DateTimeOffset.UtcNow, LegacyRef = key,
                    };
                    db.AssetTransfers.Add(transfer);
                    report.Created("Transfer");
                    await b.ReleaseAsync(transfer);
                }
                previous = (toSite, toLoc?.Id);
            }
        }
        await b.EndAsync();

        // ---------- Work management history ----------
        run.Start("People and requests");
        var work = await Legacy.LoadWorkAsync(legacy, Skipped, ct);
        run.Log($"Legacy work: {work.Employees.Count} employees, {work.Requests.Count} requests, {work.WorkOrders.Count} work orders, {work.Labor.Count} labour, {work.StatusAudit.Count} status changes");
        await WorkImport.RunAsync(db, tenantId, work, report, run, b, book, SiteFor, locByCode, assetByNumber);
        run.Start("PM", work.PmSchedules.Count);
        run.Log($"Legacy PM: {work.Checklists.Count} tasks, {work.PmSchedules.Count} schedules, {work.Meters.Count} meters, {work.Readings.Count} readings");
        await PmImport.RunAsync(db, tenantId, work, report, b, book, SiteFor, locByCode, assetByNumber, Dept);
        await DueBackfill.RunAsync(db, tenantId, options.BatchSize, ct); // imported due dates get their due time (end of that day)
        run.Start("PM steps");
        run.Log("PM steps and round work orders…");
        await StepImport.RunAsync(db, tenantId, legacy, report, run, b, book, assetByNumber, work.Skipped);
        run.Start("Parts and stock");
        var materials = await Legacy.LoadMaterialsAsync(legacy, Skipped, ct);
        await snapshot.EndAsync(); // the last read of 4CSQL: the snapshot (if any) ends here, not after the writes
        run.Log($"Legacy materials: {materials.Parts.Count} parts, {materials.Stores.Count} stores, {materials.Suppliers.Count} suppliers, {materials.Orders.Count} purchase orders, " +
            $"{materials.Receipts.Count + materials.Issues.Count + materials.Returns.Count + materials.Adjustments.Count} stock transactions");
        var baseCurrency = (await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == tenantId).Select(t => t.Settings).FirstAsync(ct)).Currency;
        await InventoryImport.RunAsync(db, tenantId, materials, report, run, b, book, SiteFor, baseCurrency);
        run.Start("PM parts", work.ChecklistParts.Count);
        run.Log($"Legacy PM parts: {work.ChecklistParts.Count} rows");
        await PmPartsImport.RunAsync(db, tenantId, work, report, b, book);
        // Brands, models and units from what was migrated (0.21.0): the tool writes texts straight to the database.
        run.Start("Lists");
        var (newBrands, newModels, newUnits) = await ReferenceLists.ReconcileAsync(db, tenantId, ct, options.BatchSize);
        run.Log($"Lists: {newBrands} brands, {newModels} models, {newUnits} units added");

        // ---------- Mirror: remove what 4CSQL no longer has (0.45.0), once every read pass finished ----------
        // Nothing here is caught: a failure ends the run (the batches saved before it stay removed; the next sync finds the rest again).
        if (options.Mirror)
        {
            run.Start(RemoveStage);
            var skippedTables = data.Skipped.Concat(work.Skipped).Concat(materials.Skipped).ToHashSet(ci);
            foreach (var kind in MirrorKinds.All)
            {
                await RemoveKindAsync(db, tenantId, kind, book, report, b, options.ApplyRemovals, kind.SourceTables.Any(skippedTables.Contains));
                await b.EndAsync(); // saved per kind (R10): a parent kind later in the list sees what this one removed (children first, D9)
            }
            // A ledger row or a store level removed, or an opening balance staged for after the removals: every level's balance is its ledger
            // total again, worked out by the same code as the materials pass (D10).
            int RemovedOf(string kind) => report.Counts.GetValueOrDefault(kind)?.Removed ?? 0;
            if (RemovedOf("Stock movement") > 0 || RemovedOf("Stock level") > 0 || (book.PendingOf("Stock movement").Count > 0 && !report.Held.Any(h => h.Kind == "Stock movement")))
                await InventoryImport.RecomputeBalancesAsync(db, tenantId, b.Size, ct);
        }

        // The comparison of CMX with 4CSQL, after the Remove stage and the balances it left (0.45.0): every run builds it, mirror or not.
        await LegacyComparison.BuildAsync(db, tenantId, report, book, work, materials, ct);

        // One activity line for the whole run (0.29.7): its records have none of their own, and show "Imported from 4CSQL" in their history.
        report.Seconds = sw.Elapsed.TotalSeconds;
        AuditLog.Event(db, "Organization", tenantId, ImportedAction, new { counts = report.Counts, by = options.ActorName, minutes = Math.Round(sw.Elapsed.TotalMinutes, 1) });
        await db.SaveChangesAsync(ct);
        return report;
    }

    private static readonly MethodInfo RemoveOfMethod = typeof(LegacyImporter).GetMethod(nameof(RemoveOfAsync), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo RemoveDoomedRecordsMethod = typeof(LegacyImporter).GetMethod(nameof(RemoveDoomedRecordsAsync), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo RemoveDoomedRowsMethod = typeof(LegacyImporter).GetMethod(nameof(RemoveDoomedRowsAsync), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo ReferencedOfMethod = typeof(LegacyImporter).GetMethod(nameof(ReferencedOfAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>The most ids one query of the Remove stage lists (R10): SQL Server takes at most 2,100 parameters.</summary>
    private const int MaxIds = 1000;

    /// <summary>
    /// The Remove stage for one <paramref name="kind"/>, through its entity type: a kind with a 4CSQL key by what this run did not see, one without
    /// (a work order's assignees, direct costs, notes comment and round assets) by what the passes marked doomed, and then what they staged to
    /// add (R15).
    /// </summary>
    private static Task RemoveKindAsync(CmmsDbContext db, Guid tenantId, MirrorKinds.MirrorKind kind, MirrorBook book, LegacyReport report, ImportBatcher b,
        bool applyRemovals, bool sourceSkipped)
    {
        var method = kind.Keyed ? RemoveOfMethod : typeof(Entity).IsAssignableFrom(kind.Entity) ? RemoveDoomedRecordsMethod : RemoveDoomedRowsMethod;
        return (Task)method.MakeGenericMethod(kind.Entity).Invoke(null, [db, tenantId, kind, book, report, b, applyRemovals, sourceSkipped])!;
    }

    /// <summary>
    /// Removes the organization's live records of <paramref name="kind"/> that came from 4CSQL (they have a ref) and that this run did not
    /// see, except the refs no 4CSQL row makes (<see cref="MirrorKinds.Never"/>), plus the rows a pass marked doomed. A candidate a live
    /// record still points to is kept and reported as in use (R10). The guard then decides on the rest: a hold is reported and nothing more
    /// of the kind is removed. Removal goes through the batcher: soft for a soft-deletable record, hard otherwise.
    /// </summary>
    private static async Task RemoveOfAsync<T>(CmmsDbContext db, Guid tenantId, MirrorKinds.MirrorKind kind, MirrorBook book, LegacyReport report, ImportBatcher b,
        bool applyRemovals, bool sourceSkipped) where T : Entity, ITenantOwned, ILegacyKeyed
    {
        var ct = b.Token;
        var rows = db.Set<T>().IgnoreQueryFilters().AsNoTracking()
            .Where(x => EF.Property<Guid>(x, nameof(ITenantOwned.TenantId)) == tenantId && EF.Property<string?>(x, nameof(ILegacyKeyed.LegacyRef)) != null);
        if (typeof(ISoftDeletable).IsAssignableFrom(typeof(T))) rows = rows.Where(x => !EF.Property<bool>(x, nameof(ISoftDeletable.IsDeleted)));
        var live = (await rows.Select(x => new { x.Id, Ref = EF.Property<string>(x, nameof(ILegacyKeyed.LegacyRef)) }).ToListAsync(ct))
            .Where(x => kind.Owns(x.Ref)).ToList();
        var seen = book.SeenOf(kind.Kind);
        var doomed = book.DoomedOf(kind.Kind).Select(r => r as T ?? throw new InvalidOperationException($"A doomed {kind.Kind} row is a {r.GetType().Name}, not a {typeof(T).Name}."));
        var candidates = live.Where(x => !seen.Contains(x.Ref) && !MirrorKinds.Never(x.Ref)).Select(x => x.Id).Concat(doomed.Select(x => x.Id)).Distinct().ToList();
        await RemoveRecordsAsync<T>(db, tenantId, kind, book, report, b, applyRemovals, sourceSkipped, candidates, live.Count);
    }

    /// <summary>
    /// The Remove stage for a kind of record without a 4CSQL key (a work order's direct costs and notes comment): only the records a pass
    /// marked doomed go. The guard weighs them against the records of the kind the passes compared (<see cref="MirrorBook.ManagedCount"/>).
    /// </summary>
    private static Task RemoveDoomedRecordsAsync<T>(CmmsDbContext db, Guid tenantId, MirrorKinds.MirrorKind kind, MirrorBook book, LegacyReport report, ImportBatcher b,
        bool applyRemovals, bool sourceSkipped) where T : Entity
    {
        var candidates = book.DoomedOf(kind.Kind).Select(r => r as T ?? throw new InvalidOperationException($"A doomed {kind.Kind} row is a {r.GetType().Name}, not a {typeof(T).Name}."))
            .Select(x => x.Id).Distinct().ToList();
        return RemoveRecordsAsync<T>(db, tenantId, kind, book, report, b, applyRemovals, sourceSkipped, candidates, book.ManagedCount(kind.Kind));
    }

    /// <summary>
    /// Removes the <paramref name="candidates"/> (ids of <typeparamref name="T"/>) of <paramref name="kind"/>: those a live record still points
    /// to are kept and reported as in use (R10), then the guard decides on the rest against <paramref name="cmxCount"/>; a hold is reported and
    /// nothing of the kind is removed or added (<see cref="Held"/>). Removal goes through the batcher, each query listing at most
    /// <see cref="MaxIds"/> ids: soft for a soft-deletable record, hard otherwise. The kind's staged additions follow (R15).
    /// </summary>
    private static async Task RemoveRecordsAsync<T>(CmmsDbContext db, Guid tenantId, MirrorKinds.MirrorKind kind, MirrorBook book, LegacyReport report, ImportBatcher b,
        bool applyRemovals, bool sourceSkipped, List<Guid> candidates, int cmxCount) where T : Entity
    {
        var ct = b.Token;
        var inUse = await InUseAsync(db, typeof(T), tenantId, candidates, ct);
        if (inUse.Count > 0) report.Hold(kind.Kind, inUse.Count, MirrorHold.InUse);
        var ids = candidates.Where(id => !inUse.Contains(id)).ToList();
        var hold = MirrorGuard.Decide(cmxCount, book.SourceCount(kind.Kind), ids.Count, sourceSkipped, applyRemovals);
        if (Held(kind, book, report, hold, ids.Count, sourceSkipped)) return;
        var removed = 0;
        // A row with no organization of its own (a PM task's steps and parts, an order's lines) is found by id: the ids are the organization's.
        var set = db.Set<T>().IgnoreQueryFilters();
        if (typeof(ITenantOwned).IsAssignableFrom(typeof(T))) set = set.Where(x => EF.Property<Guid>(x, nameof(ITenantOwned.TenantId)) == tenantId);
        foreach (var page in ids.Chunk(MaxIds))
            foreach (var row in await set.Where(x => page.Contains(x.Id)).ToListAsync(ct))
            {
                db.Remove(row);
                removed++;
                await b.ReleaseAsync(row);
            }
        if (removed > 0) report.Removed(kind.Kind, removed);
        await ApplyPendingAsync(kind, book);
    }

    /// <summary>
    /// The Remove stage for a kind of join row (a work order's assignees and round assets): no id, nothing points to them, and they count as
    /// seen through their work order, so only the rows a pass marked doomed go, behind the guard (<see cref="MirrorBook.ManagedCount"/>).
    /// The rows were read untracked in this run; each is removed by its key. The kind's staged additions follow (R15); a held kind gets neither.
    /// </summary>
    private static async Task RemoveDoomedRowsAsync<T>(CmmsDbContext db, Guid tenantId, MirrorKinds.MirrorKind kind, MirrorBook book, LegacyReport report, ImportBatcher b,
        bool applyRemovals, bool sourceSkipped) where T : class
    {
        var rows = book.DoomedOf(kind.Kind).Select(r => r as T ?? throw new InvalidOperationException($"A doomed {kind.Kind} row is a {r.GetType().Name}, not a {typeof(T).Name}.")).ToList();
        var hold = MirrorGuard.Decide(book.ManagedCount(kind.Kind), book.SourceCount(kind.Kind), rows.Count, sourceSkipped, applyRemovals);
        if (Held(kind, book, report, hold, rows.Count, sourceSkipped)) return;
        foreach (var row in rows)
        {
            db.Remove(row);
            await b.ReleaseAsync(row);
        }
        if (rows.Count > 0) report.Removed(kind.Kind, rows.Count);
        await ApplyPendingAsync(kind, book);
    }

    /// <summary>
    /// Whether <paramref name="kind"/> is held this run, reporting the hold with its <paramref name="removals"/>. A held kind gets neither its
    /// removals nor the additions its passes staged (R15): a glitch in 4CSQL that mismatches every row must not add a second copy of them all.
    /// The guard's <paramref name="hold"/> decides; a kind whose 4CSQL table was skipped is held too when it only has additions.
    /// </summary>
    private static bool Held(MirrorKinds.MirrorKind kind, MirrorBook book, LegacyReport report, MirrorHold hold, int removals, bool sourceSkipped)
    {
        if (hold == MirrorHold.None && sourceSkipped && book.PendingOf(kind.Kind).Count > 0) hold = MirrorHold.Skipped;
        if (hold == MirrorHold.None) return false;
        report.Hold(kind.Kind, removals, hold);
        return true;
    }

    /// <summary>Writes the additions the passes staged for <paramref name="kind"/> (<see cref="MirrorBook.Pending"/>), once the guard let it through.</summary>
    private static async Task ApplyPendingAsync(MirrorKinds.MirrorKind kind, MirrorBook book)
    {
        foreach (var change in book.PendingOf(kind.Kind)) await change.Apply();
    }

    /// <summary>
    /// The <paramref name="candidates"/> (ids of <paramref name="entity"/>) a live record of the organization still points to (R10), found from
    /// the model: every foreign key that targets <paramref name="entity"/>, so kinds added to <see cref="MirrorKinds.All"/> are covered too.
    /// A dependent that belongs to the record (an owned type, or a cascade foreign key: it would go with it) does not count, nor does a row
    /// pointing to itself. "Live" is not soft-deleted; each query lists at most <see cref="MaxIds"/> ids.
    /// </summary>
    private static async Task<HashSet<Guid>> InUseAsync(CmmsDbContext db, Type entity, Guid tenantId, List<Guid> candidates, CancellationToken ct)
    {
        var inUse = new HashSet<Guid>();
        var references = db.Model.FindEntityType(entity)!.GetReferencingForeignKeys()
            .Where(fk => !fk.IsOwnership && fk.DeleteBehavior is not (DeleteBehavior.Cascade or DeleteBehavior.ClientCascade)).ToList();
        foreach (var fk in references)
        {
            if (fk.Properties.Count != 1 || !fk.PrincipalKey.IsPrimaryKey() || (Nullable.GetUnderlyingType(fk.Properties[0].ClrType) ?? fk.Properties[0].ClrType) != typeof(Guid))
                throw new NotSupportedException($"The Remove stage can't check the foreign key {fk.DeclaringEntityType.DisplayName()}.{string.Join(",", fk.Properties.Select(p => p.Name))} → {entity.Name}.");
            var open = candidates.Where(id => !inUse.Contains(id)).ToList();
            foreach (var page in open.Chunk(MaxIds))
                inUse.UnionWith(await (Task<List<Guid>>)ReferencedOfMethod.MakeGenericMethod(fk.DeclaringEntityType.ClrType).Invoke(null, [db, tenantId, fk, page, ct])!);
        }
        return inUse;
    }

    /// <summary>The ids of <paramref name="page"/> that a live row of <typeparamref name="D"/> points to through <paramref name="fk"/>.</summary>
    private static async Task<List<Guid>> ReferencedOfAsync<D>(CmmsDbContext db, Guid tenantId, IForeignKey fk, Guid[] page, CancellationToken ct) where D : class
    {
        var dependent = fk.DeclaringEntityType;
        var column = fk.Properties[0].Name;
        var rows = (dependent.HasSharedClrType ? db.Set<D>(dependent.Name) : db.Set<D>()).IgnoreQueryFilters().AsNoTracking();
        // Organization-scoped where the row carries its organization; a row without one can only point to these ids, which are the organization's.
        if (typeof(ITenantOwned).IsAssignableFrom(typeof(D))) rows = rows.Where(x => EF.Property<Guid>(x, nameof(ITenantOwned.TenantId)) == tenantId);
        if (typeof(ISoftDeletable).IsAssignableFrom(typeof(D))) rows = rows.Where(x => !EF.Property<bool>(x, nameof(ISoftDeletable.IsDeleted)));
        var self = dependent.GetRootType() == fk.PrincipalEntityType.GetRootType() ? dependent.FindPrimaryKey()!.Properties.Single().Name : null;
        if (fk.Properties[0].ClrType == typeof(Guid))
        {
            rows = rows.Where(x => page.Contains(EF.Property<Guid>(x, column)));
            if (self is not null) rows = rows.Where(x => EF.Property<Guid>(x, self) != EF.Property<Guid>(x, column));
            return await rows.Select(x => EF.Property<Guid>(x, column)).Distinct().ToListAsync(ct);
        }
        var ids = page.Select(id => (Guid?)id).ToArray();
        rows = rows.Where(x => ids.Contains(EF.Property<Guid?>(x, column)));
        if (self is not null) rows = rows.Where(x => EF.Property<Guid?>(x, column) != (Guid?)EF.Property<Guid>(x, self));
        return await rows.Select(x => EF.Property<Guid?>(x, column)!.Value).Distinct().ToListAsync(ct);
    }

    private static string? Trunc(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
    private static string? FirstLine(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Split('\n')[0].Trim();
    private static DateOnly? ToDate(DateTime? d) => d is { Year: > 1900 } v ? DateOnly.FromDateTime(v) : null;
    private static decimal? Money(double? v) => v is null || double.IsNaN(v.Value) || double.IsInfinity(v.Value) || Math.Abs(v.Value) > 1e12 ? null : Math.Round((decimal)v.Value, 2);
    private static double? ParseDouble(string? s) => double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
    private static T Clone<T>(T v) => System.Text.Json.JsonSerializer.Deserialize<T>(System.Text.Json.JsonSerializer.Serialize(v))!;
    private static AssetStatus MapStatus(string? s) => s switch
    {
        null or "" => AssetStatus.Active,
        var x when x.Contains("repair") => AssetStatus.UnderRepair,
        var x when x.Contains("storage") => AssetStatus.InStorage,
        var x when x.Contains("dispos") => AssetStatus.Disposed,
        var x when x.Contains("in-active") || x.Contains("inactive") => AssetStatus.Inactive,
        _ => AssetStatus.Active,
    };
    private static Criticality MapCriticality(string? s) => (s ?? "").Trim().ToLowerInvariant() switch
    {
        "critical" => Criticality.Critical, "high" => Criticality.High, "low" => Criticality.Low, _ => Criticality.Medium,
    };
}

/// <summary>
/// An import's progress (stages and batches, checking for cancellation at each) and the command line's running commentary.
/// The steps of a stage count its 4CSQL rows: <see cref="Advance"/> as they are read, <see cref="Batch"/> when a batch is saved.
/// </summary>
internal sealed class ImportProgress(IProgress<LegacyProgress>? progress, Action<string>? log, CancellationToken ct)
{
    private int _step;
    private string _stage = "";
    private long _done, _total;

    public void Start(string stage, long total = 0)
    {
        var index = LegacyImporter.Stages.ToList().IndexOf(stage);
        if (index < 0) throw new ArgumentException($"Unknown import stage '{stage}'.", nameof(stage));
        ct.ThrowIfCancellationRequested();
        (_step, _stage, _done, _total) = (index + 1, stage, 0, total);
        Report();
    }

    /// <summary>The stage's size, once it is known (after its rows are read).</summary>
    public void Expect(long total)
    {
        _total = total;
        Report();
    }

    public void Advance(long rows = 1) => _done += rows;

    public void Batch()
    {
        ct.ThrowIfCancellationRequested();
        Report();
    }

    public void Log(string line) => log?.Invoke(line);

    private void Report() => progress?.Report(new LegacyProgress(_stage, _step, LegacyImporter.Stages.Count, _done, _total));
}
