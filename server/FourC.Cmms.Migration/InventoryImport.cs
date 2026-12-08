using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Purchasing;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Migration;

/// <summary>
/// Imports the 4CSQL materials and purchasing modules: suppliers, sub-stores, attribute groups, stock codes with store levels and
/// alternates, purchase requisitions/orders with their lines, and the receive / issue / return / adjustment ledger (transfers included).
/// Re-runnable: everything is matched on its legacy key, and ledger rows that were already imported are skipped.
/// The "Parts and stock" stage: it saves in batches (0.29.7) and lets go of everything at its end.
/// <para>
/// A mirror sync (0.45.0) also follows 4CSQL where it changed or deleted: ledger rows take 4CSQL's quantity, cost and date, order lines and
/// store levels its values, and the catalogue, order lines and ledger rows 4CSQL no longer has are left for the Remove stage (doomed, or not
/// seen); new catalogue rows and order lines wait for it too (R15). Store levels end on their ledger totals (<see cref="RecomputeBalancesAsync"/>).
/// The mirror helpers are in InventoryMirror.cs.
/// </para>
/// </summary>
static partial class InventoryImport
{
    public static async Task RunAsync(CmmsDbContext db, Guid tenantId, LegacyMaterials m, LegacyReport report, ImportProgress run, ImportBatcher b,
        MirrorBook book, Func<string?, Site> siteFor, string baseCurrency)
    {
        var ct = b.Token;
        var ci = StringComparer.OrdinalIgnoreCase;
        // Stores and stock levels made on the way, where a record needs one (StoreFor, Level): counted into the batch after that record.
        var made = 0;
        int Made() { var n = made; made = 0; return n; }
        static string K(string? s) => (s ?? "").Trim();
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        static string? Trunc(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
        static DateOnly? Day(DateTime? d) => d is { Year: > 1900 } v ? DateOnly.FromDateTime(v) : null;
        static decimal Num(double? v, int scale = 3) => v is null || double.IsNaN(v.Value) || double.IsInfinity(v.Value) || Math.Abs(v.Value) > 1e12 ? 0 : Math.Round((decimal)v.Value, scale);
        static DateTimeOffset At(DateTime? d) => d is { Year: > 1900 } v ? new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)) : DateTimeOffset.UtcNow;

        // ---------- Suppliers ----------
        var suppliers = (await db.Suppliers.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && !x.IsDeleted).ToListAsync(ct)).GroupBy(x => x.Code, ci).ToDictionary(g => g.Key, g => g.First(), ci);
        foreach (var s in m.Suppliers.Where(s => !string.IsNullOrWhiteSpace(s.SupplierNo)))
        {
            var code = Trunc(K(s.SupplierNo), 50)!;
            book.Seen("Supplier", $"supplier:{code}");
            if (!suppliers.TryGetValue(code, out var x)) { x = new Supplier { TenantId = tenantId, Code = code, Name = "" }; db.Suppliers.Add(x); suppliers[code] = x; report.Created("Supplier"); }
            else report.Updated("Supplier");
            x.Name = Trunc(Clean(s.SupplierName) ?? code, 200)!; x.ContactName = Trunc(Clean(s.ContactName), 200); x.Email = Trunc(Clean(s.EmailAddress), 200);
            x.Phone = Trunc(Clean(s.PhoneNumber), 50); x.City = Trunc(Clean(s.City), 100); x.Country = Trunc(Clean(s.Country), 100);
            x.Address = Trunc(string.Join("\n", new[] { s.Address, s.StateOrProvince, s.PostalCode }.Select(Clean).Where(v => v != null)), 1000) is { Length: > 0 } a ? a : null;
            x.Notes = Trunc(string.Join("\n", new[] { Clean(s.Services) is { } sv ? $"Services: {sv}" : null, Clean(s.AccountNo) is { } ac ? $"Account no.: {ac}" : null, Clean(s.FaxNumber) is { } fx ? $"Fax: {fx}" : null }.Where(v => v != null)), 4000) is { Length: > 0 } n ? n : null;
            x.IsActive = s.Active is null || s.Active != 0; x.LegacyRef = $"supplier:{code}";
            await b.KeepAsync();
        }
        await b.FlushAsync();

        // ---------- Stores (sub-stores) ----------
        var stores = (await db.Stores.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && !x.IsDeleted).ToListAsync(ct)).GroupBy(x => x.Code, ci).ToDictionary(g => g.Key, g => g.First(), ci);
        foreach (var s in m.Stores.Where(s => !string.IsNullOrWhiteSpace(s.SubStoreCode)))
        {
            var code = Trunc(K(s.SubStoreCode), 50)!;
            book.Seen("Store", $"store:{code}");
            if (!stores.TryGetValue(code, out var x)) { x = new Store { TenantId = tenantId, Code = code, Name = "" }; db.Stores.Add(x); stores[code] = x; report.Created("Store"); }
            else report.Updated("Store");
            x.Name = Trunc(Clean(s.SubStoreDesc) ?? code, 200)!; x.SiteId = siteFor(s.SiteCode).Id; x.LegacyRef = $"store:{code}";
            await b.KeepAsync();
        }
        var defaultStoreCode = m.Stores.Where(s => s.isDefault is not null and not 0).Select(s => K(s.SubStoreCode)).FirstOrDefault() ?? m.Stores.Select(s => K(s.SubStoreCode)).FirstOrDefault();
        Store StoreFor(string? code, string? siteCode)
        {
            if (!string.IsNullOrWhiteSpace(code) && stores.TryGetValue(K(code), out var s)) return s;
            if (!string.IsNullOrWhiteSpace(code))
            {   // referenced by the ledger but missing from the sub-store list
                s = new Store { TenantId = tenantId, Code = Trunc(K(code), 50)!, Name = K(code), SiteId = siteFor(siteCode).Id, LegacyRef = $"store:{K(code)}" };
                db.Stores.Add(s); stores[s.Code] = s; report.Created("Store"); report.Warn($"Store '{code}' is used by transactions but not defined in 4CSQL; created it.");
                made++;
                return s;
            }
            if (defaultStoreCode is not null && stores.TryGetValue(defaultStoreCode, out var d)) return d;
            return StoreFor("MAIN", siteCode);
        }
        await b.FlushAsync();

        // ---------- Part groups (attribute groups) ----------
        var groups = (await db.PartGroups.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && !x.IsDeleted).ToListAsync(ct)).GroupBy(x => x.Name, ci).ToDictionary(g => g.Key, g => g.First(), ci);
        var groupCodes = groups.Values.Select(g => g.Code).ToHashSet(ci);
        foreach (var name in m.Parts.Select(p => Clean(p.AttrGroup)).Where(n => n != null).Distinct(ci))
        {
            if (groups.ContainsKey(name!)) continue;
            var code = Trunc(new string(name!.ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray()), 20) is { Length: > 0 } c ? c : "GRP";
            for (var i = 2; groupCodes.Contains(code); i++) code = $"{Trunc(code, 17)}{i}";
            var g = new PartGroup { TenantId = tenantId, Code = code, Name = Trunc(name, 200)! };
            db.PartGroups.Add(g); groups[name] = g; groupCodes.Add(code); report.Created("Part group");
            await b.KeepAsync();
        }

        // ---------- Parts (stock codes) ----------
        var parts = (await db.Parts.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && !x.IsDeleted).ToListAsync(ct)).GroupBy(x => x.PartNumber, ci).ToDictionary(g => g.Key, g => g.First(), ci);
        var preferred = m.PartSuppliers.GroupBy(x => K(x.Part), ci).ToDictionary(g => g.Key, g => K(g.First().Supplier), ci);
        foreach (var s in m.Parts.Where(s => !string.IsNullOrWhiteSpace(s.StockNo)))
        {
            var no = Trunc(K(s.StockNo), 100)!;
            book.Seen("Part", $"stock:{no}");
            if (!parts.TryGetValue(no, out var p)) { p = new Part { TenantId = tenantId, PartNumber = no, Name = "", UnitOfMeasure = "" }; db.Parts.Add(p); parts[no] = p; report.Created("Part"); }
            else report.Updated("Part");
            p.Name = Trunc(Clean(s.StockDescription) ?? no, 300)!; p.UnitOfMeasure = Trunc(Clean(s.UOM) ?? "EA", 30)!;
            p.GroupId = Clean(s.AttrGroup) is { } gname && groups.TryGetValue(gname, out var g) ? g.Id : null;
            p.Specification = Trunc(Clean(s.Specification), 4000); p.Manufacturer = Trunc(Clean(s.Manufacturer), 200); p.Barcode = Trunc(Clean(s.BarcodeId), 100);
            p.StandardPrice = Math.Max(0, Num(s.Price2, 4)); p.AverageCost = Num(s.AvgPrice, 4) is > 0 and var avg ? avg : p.StandardPrice;
            p.LeadTimeDays = s.LeadTime is > 0 and < 10000 ? s.LeadTime : null; p.IsCritical = s.Criticality is not null and not 0; p.IsShelfItem = s.ShelfItem is not null and not 0;
            p.AllowNegativeStock = s.allow_negative_value == true;
            var supplierNo = Clean(s.supplier_no) ?? preferred.GetValueOrDefault(no);
            p.PreferredSupplierId = supplierNo is not null && suppliers.TryGetValue(supplierNo, out var sup) ? sup.Id : null;
            p.Notes = Trunc(string.Join("\n", new[] { Clean(s.Notes), Clean(s.SAPNo) is { } sap ? $"SAP no.: {sap}" : null }.Where(v => v != null)), 4000) is { Length: > 0 } n ? n : null;
            p.IsActive = Clean(s.Status) is not { } st || st.StartsWith('A') || st.StartsWith('a'); // 4CSQL: 'A' = active
            p.LegacyRef = $"stock:{no}";
            await b.KeepAsync();
        }
        foreach (var grp in m.Alternates.GroupBy(a => K(a.Part), ci))
            if (parts.TryGetValue(grp.Key, out var p))
            {
                p.AlternatePartIds = p.AlternatePartIds.Union(grp.Select(a => parts.GetValueOrDefault(K(a.Alternate))?.Id).OfType<Guid>().Where(id => id != p.Id)).ToList();
                await b.KeepAsync();
            }
        await b.FlushAsync();

        // ---------- Supplier catalogue (0.18.0) ----------
        // Every part–supplier pair 4CSQL lists, and each part's own supplier. 4CSQL keeps no prices or packs there: a pack of 1 in the part's
        // unit, no price, the company's currency (else the organization's), the part's lead time. Re-imports add only missing rows; a mirror
        // sync compares each part from 4CSQL with 4CSQL's pairs instead (MirrorCatalogueAsync).
        var catalogueCurrency = baseCurrency.Trim().ToUpperInvariant();
        foreach (var x in m.PartSuppliers) book.Seen("Catalogue row", $"catalogue:{K(x.Part)}|{K(x.Supplier)}");
        foreach (var s in m.Parts.Where(s => !string.IsNullOrWhiteSpace(s.StockNo) && Clean(s.supplier_no) is not null)) book.Seen("Catalogue row", $"catalogue:{K(s.StockNo)}|{K(s.supplier_no)}");
        SupplierPart CatalogueRow(Part part, Supplier supplier) => new()
        {
            TenantId = tenantId, PartId = part.Id, SupplierId = supplier.Id, PackName = part.UnitOfMeasure, PackSize = 1, MinPacks = 1, LeadTimeDays = part.LeadTimeDays,
            Currency = string.IsNullOrWhiteSpace(supplier.Currency) ? catalogueCurrency : supplier.Currency.Trim().ToUpperInvariant(),
        };
        if (book.Mirror) await MirrorCatalogueAsync(db, tenantId, m, report, b, book, parts, suppliers, CatalogueRow);
        else
        {
            var haveRows = (await db.SupplierParts.IgnoreQueryFilters().Where(r => r.TenantId == tenantId && !r.IsDeleted).Select(r => new { r.PartId, r.SupplierId }).ToListAsync(ct))
                .Select(r => (r.PartId, r.SupplierId)).ToHashSet();
            var pairs = m.PartSuppliers.Select(x => (Part: parts.GetValueOrDefault(K(x.Part)), Supplier: suppliers.GetValueOrDefault(K(x.Supplier))))
                .Concat(parts.Values.Where(p => p.PreferredSupplierId is not null).Select(p => (Part: (Part?)p, Supplier: suppliers.Values.FirstOrDefault(v => v.Id == p.PreferredSupplierId))));
            foreach (var (part, supplier) in pairs)
            {
                if (part is null || supplier is null || !haveRows.Add((part.Id, supplier.Id))) continue;
                var row = CatalogueRow(part, supplier);
                db.SupplierParts.Add(row);
                report.Created("Catalogue row");
                await b.ReleaseAsync(row);
            }
        }
        await b.FlushAsync();

        // ---------- Store levels ----------
        var levels = (await db.StockLevels.IgnoreQueryFilters().Where(l => l.TenantId == tenantId).ToListAsync(ct)).ToDictionary(l => (l.PartId, l.StoreId));
        var fresh = new HashSet<StockLevel>(ReferenceEqualityComparer.Instance); // the levels made in this run: a mirror sync reports them created, not updated
        StockLevel Level(Part p, Store s)
        {
            if (!levels.TryGetValue((p.Id, s.Id), out var l)) { l = new StockLevel { TenantId = tenantId, PartId = p.Id, StoreId = s.Id }; db.StockLevels.Add(l); levels[(p.Id, s.Id)] = l; fresh.Add(l); report.Created("Stock level"); made++; }
            return l;
        }
        foreach (var l in m.Levels.Where(l => !string.IsNullOrWhiteSpace(l.stock_no)))
        {
            book.Seen("Stock level", $"level:{K(l.stock_no)}:{K(l.sub_store_code)}");
            if (!string.IsNullOrWhiteSpace(l.sub_store_code)) book.Seen("Store", $"store:{K(l.sub_store_code)}"); // a store made for a level stays while a level names it
            if (!parts.TryGetValue(K(l.stock_no), out var p)) { report.Warn($"Store level for unknown part '{l.stock_no}' skipped."); continue; }
            await b.RoomForAsync(2); // the level, and a store made for it
            var lvl = Level(p, StoreFor(l.sub_store_code, null));
            var was = (lvl.MinLevel, lvl.ReorderLevel, lvl.MaxLevel, lvl.ReorderQuantity, lvl.LegacyRef);
            lvl.MinLevel = Math.Max(0, Num(l.min_level)); lvl.ReorderLevel = Math.Max(0, Num(l.re_order_level)); lvl.MaxLevel = Math.Max(0, Num(l.max_level)); lvl.ReorderQuantity = Math.Max(0, Num(l.reorder_qty));
            lvl.LegacyRef = $"level:{K(l.stock_no)}:{K(l.sub_store_code)}";
            if (book.Mirror && !fresh.Contains(lvl) && was != (lvl.MinLevel, lvl.ReorderLevel, lvl.MaxLevel, lvl.ReorderQuantity, lvl.LegacyRef)) report.Updated("Stock level");
            await b.KeepAsync(1 + Made());
        }
        // Parts without store levels get one in the default store, from the part-level min/max (older 4CSQL versions). A mirror sync whose read
        // of the level table failed leaves the levels as they are (a held kind changes nothing); otherwise a level 4CSQL no longer lists that is
        // now the part's default level loses its ref and stays, as that default (the Remove stage would take it for one 4CSQL deleted).
        if (!(book.Mirror && m.Skipped.Contains("stockcode_levels")))
        {
            var withLevels = m.Levels.Select(l => K(l.stock_no)).ToHashSet(ci);
            var levelRefs = book.SeenOf("Stock level");
            foreach (var s in m.Parts.Where(s => !string.IsNullOrWhiteSpace(s.StockNo) && !withLevels.Contains(K(s.StockNo))))
            {
                var p = parts[Trunc(K(s.StockNo), 100)!];
                await b.RoomForAsync(2);
                var lvl = Level(p, StoreFor(null, s.SiteCode));
                var was = (lvl.MinLevel, lvl.ReorderLevel, lvl.MaxLevel, lvl.Bin, lvl.LegacyRef);
                lvl.MinLevel = Math.Max(0, Num(s.MinLevel)); lvl.MaxLevel = Math.Max(lvl.MinLevel, Num(s.MaxLevel)); lvl.ReorderLevel = lvl.MinLevel;
                lvl.Bin ??= Trunc(Clean(s.Location), 50);
                if (book.Mirror)
                {
                    if (lvl.LegacyRef is { } r && !levelRefs.Contains(r)) lvl.LegacyRef = null;
                    if (!fresh.Contains(lvl) && was != (lvl.MinLevel, lvl.ReorderLevel, lvl.MaxLevel, lvl.Bin, lvl.LegacyRef)) report.Updated("Stock level");
                }
                await b.KeepAsync(1 + Made());
            }
        }
        await b.FlushAsync();

        // ---------- Purchase orders (purchase requisitions) ----------
        var wos = await db.WorkOrders.IgnoreQueryFilters().Where(w => w.TenantId == tenantId && !w.IsDeleted).Select(w => new { w.Id, w.Number }).ToListAsync(ct);
        var woByNo = wos.GroupBy(w => w.Number, ci).ToDictionary(g => g.Key, g => g.First().Id, ci);
        var pos = (await db.PurchaseOrders.IgnoreQueryFilters().Include(o => o.Lines).Where(o => o.TenantId == tenantId && !o.IsDeleted).ToListAsync(ct));
        var poByRef = pos.Where(o => o.LegacyRef != null).GroupBy(o => o.LegacyRef!, ci).ToDictionary(g => g.Key, g => g.First(), ci);
        var poNumbers = pos.Select(o => o.Number).ToHashSet(ci);
        var poByLegacyNo = new Dictionary<string, PurchaseOrder>(ci);
        var lines = m.OrderLines.GroupBy(l => K(l.po_req_no), ci).ToDictionary(g => g.Key, g => g.ToList(), ci);
        foreach (var (pr, rows) in lines) // before any rule leaves an order out
            for (var i = 0; i < rows.Count; i++)
            {
                book.Seen("PO line", $"poline:{pr}|{i + 1}");
                if (!string.IsNullOrWhiteSpace(rows[i].SubStoreCode)) book.Seen("Store", $"store:{K(rows[i].SubStoreCode)}");
            }
        var doomedLines = new HashSet<Guid>(); // a mirror sync's order lines marked doomed: no receipt is linked to one
        void FillLine(PurchaseOrderLine line, int n, LPrDetail d, string? siteCode, decimal lump)
        {
            var part = Clean(d.part_no) is { } pn && parts.TryGetValue(pn, out var pp) ? pp : null;
            var disc = Math.Clamp(d.disc ?? 0, 0, 100);
            line.LineNumber = n; line.PartId = part?.Id; line.Description = Trunc(Clean(d.part_desc) ?? part?.Name ?? Clean(d.part_no) ?? "Item", 500)!;
            line.UnitOfMeasure = Trunc(Clean(d.uom) ?? part?.UnitOfMeasure, 30); line.Quantity = Math.Max(0, d.qty ?? 0); line.UnitPrice = Math.Max(0, d.unit_price ?? 0);
            line.DiscountPercent = Math.Round(100 - (100 - disc) * (100 - lump) / 100, 4);
            line.QuantityReceived = Math.Max(0, d.received_qty ?? 0);
            line.StoreId = part is null ? null : StoreFor(d.SubStoreCode, siteCode).Id;
            line.WorkOrderId = Clean(d.wo_no) is { } wn && woByNo.TryGetValue(wn, out var wid) ? wid : null;
        }
        foreach (var r in m.Orders.Where(r => !string.IsNullOrWhiteSpace(r.pr_no)))
        {
            var key = $"pr:{K(r.pr_no)}";
            book.Seen("Purchase order", key);
            if (Clean(r.supplier_no) is not { } sno || !suppliers.TryGetValue(sno, out var sup)) { report.Warn($"PR {r.pr_no}: supplier '{r.supplier_no}' not found, skipped."); continue; }
            book.Made("Purchase order", key);
            if (!poByRef.TryGetValue(key, out var o))
            {
                var number = Trunc(Clean(r.po_no) ?? $"PR-{K(r.pr_no)}", 50)!;
                if (poNumbers.Contains(number)) number = Trunc($"{number}-{K(r.pr_no)}", 50)!;
                o = new PurchaseOrder { TenantId = tenantId, Number = number, LegacyRef = key }; db.PurchaseOrders.Add(o); poByRef[key] = o; poNumbers.Add(number); report.Created("Purchase order");
            }
            else report.Updated("Purchase order");
            o.SiteId = siteFor(r.sitecode).Id; o.SupplierId = sup.Id;
            o.OrderDate = Day(r.order_date) ?? Day(r.pr_date) ?? DateOnly.FromDateTime(DateTime.UtcNow); o.ExpectedDate = Day(r.exp_del_date);
            o.RequestedBy = Trunc(Clean(r.req_by) ?? Clean(r.order_by), 200); o.DeliverTo = Trunc(Clean(r.del_to), 1000); o.SupplierQuoteRef = Trunc(Clean(r.quote_ref), 100);
            o.PaymentTerms = r.pay_term_id is { } pt ? Trunc(m.PaymentTerms.GetValueOrDefault(pt), 100) : null;
            o.ShippingMethod = r.ship_id is { } sh ? Trunc(m.ShipVia.GetValueOrDefault((int)sh), 100) : null;
            var cur = r.currency_id is { } cid ? m.Currencies.GetValueOrDefault((int)cid) : null;
            o.Currency = cur is { Length: 3 } ? cur.ToUpperInvariant() : baseCurrency;
            o.ExchangeRate = Num(r.conv_rate, 6) is > 0 and var rate ? rate : 1; // 4CSQL: international → local currency
            o.TaxPercent = Math.Clamp(Num(r.gst_percent) + Num(r.TaxRate), 0, 100);
            o.ShippingCost = Math.Max(0, Math.Round((r.delivery_charges ?? 0) + Num(r.freight, 2) + Num(r.MiscValue, 2), 2));
            o.Notes = Trunc(Clean(r.order_notes), 4000); o.CreatedAt = At(r.pr_date ?? r.order_date);
            // Status: delivery status first, then authorisation (1 not authorised, 2 authorised, 3 cancelled, 4 partly authorised, 5 verified).
            o.Status = r.cancel_date is not null || r.status_id == 4 || r.auth_status == 3 ? PurchaseOrderStatus.Cancelled
                : r.status_id == 3 ? PurchaseOrderStatus.Received
                : r.status_id == 2 ? PurchaseOrderStatus.PartiallyReceived
                : r.auth_status == 2 ? PurchaseOrderStatus.Approved
                : r.auth_status is 4 or 5 || Clean(r.po_no) is not null ? PurchaseOrderStatus.Submitted : PurchaseOrderStatus.Draft;
            if (o.Status == PurchaseOrderStatus.Cancelled) { o.CancelledAt = At(r.cancel_date ?? r.order_date); o.CancelReason = Trunc(Clean(r.cancel_notes) ?? "Cancelled in 4CSQL", 1000); }
            if (o.Status is PurchaseOrderStatus.Approved or PurchaseOrderStatus.PartiallyReceived or PurchaseOrderStatus.Received) { o.ApprovedAt ??= At(r.order_date ?? r.pr_date); o.ApprovedByName ??= Trunc(Clean(r.order_by), 200); }
            if (Clean(r.po_no) is { } legacyPo) poByLegacyNo.TryAdd(legacyPo, o);
            poByLegacyNo.TryAdd(K(r.pr_no), o);
            var lump = Num(r.LumpDiscount);
            await b.KeepAsync(1 + Made());
            var source = lines.GetValueOrDefault(K(r.pr_no)) ?? [];
            if (book.Mirror)
            {
                // A mirror sync (R20): the order's saved lines against 4CSQL's (read in pr_id order, 4CSQL's line key), matched by part, then
                // by place among the lines of that part (CMX's by line number), so a deleted line takes no other line's place. A matched line
                // takes 4CSQL's values and place in place; a saved line left over is marked doomed; a 4CSQL line left over waits for the Remove
                // stage (R15).
                var saved = o.Lines.ToList();
                book.Managed("PO line", saved.Count);
                var savedByPart = saved.OrderBy(l => l.LineNumber).ThenBy(l => l.Id).GroupBy(l => l.PartId ?? Guid.Empty)
                    .ToDictionary(g => g.Key, g => new Queue<PurchaseOrderLine>(g));
                var added = new List<PurchaseOrderLine>();
                for (var i = 0; i < source.Count; i++)
                {
                    await b.RoomForAsync(2); // the line, and a store made for it
                    var partKey = Clean(source[i].part_no) is { } no && parts.TryGetValue(no, out var known) ? known.Id : Guid.Empty;
                    if (savedByPart.TryGetValue(partKey, out var same) && same.TryDequeue(out var line))
                    {
                        var was = LineState(line);
                        FillLine(line, i + 1, source[i], r.sitecode, lump);
                        if (LineState(line) != was) report.Updated("PO line");
                        await b.KeepAsync(1 + Made());
                        continue;
                    }
                    line = new PurchaseOrderLine { PurchaseOrderId = o.Id, Description = "" };
                    FillLine(line, i + 1, source[i], r.sitecode, lump);
                    added.Add(line);
                    await b.KeepAsync(Made());
                }
                foreach (var l in savedByPart.Values.SelectMany(q => q)) { book.Doomed("PO line", l); doomedLines.Add(l.Id); }
                if (added.Count > 0)
                    book.Pending("PO line", added.Count, async () =>
                    {
                        await b.StartGroupAsync(added.Count, "Lines of one purchase order");
                        foreach (var line in added)
                        {
                            db.PurchaseOrderLines.Add(line);
                            report.Created("PO line");
                            await b.ReleaseAsync(line);
                        }
                        await b.EndGroupAsync();
                    });
                continue;
            }
            var n = 0;
            foreach (var d in source)
            {
                n++;
                await b.RoomForAsync(2); // the line, and a store made for it
                var line = o.Lines.FirstOrDefault(l => l.LineNumber == n && db.Entry(l).State != EntityState.Added);
                // Added explicitly: its key is set when it is made, so found only through an order already saved it would pass for a saved row.
                if (line is null) { line = new PurchaseOrderLine { Description = "" }; o.Lines.Add(line); db.PurchaseOrderLines.Add(line); report.Created("PO line"); }
                FillLine(line, n, d, r.sitecode, lump);
                await b.KeepAsync(1 + Made());
            }
        }
        await b.FlushAsync();

        // ---------- Stock ledger ----------
        // A mirror sync reads its ledger rows once (key, part, quantity, cost and date only) and changes a row 4CSQL still has where its
        // quantity, cost or date differ, a page at a time after the new rows are saved. Opening balances follow the open: rule below.
        var ledger = book.Mirror
            ? (await db.StockTransactions.IgnoreQueryFilters().AsNoTracking().Where(t => t.TenantId == tenantId && t.LegacyRef != null)
                .Select(t => new LedgerRow(t.Id, t.LegacyRef!, t.PartId, t.Quantity, t.UnitCost, t.Date)).ToListAsync(ct)).GroupBy(t => t.Ref, ci).ToDictionary(g => g.Key, g => g.First(), ci)
            : null;
        var done = ledger is not null ? ledger.Keys.ToHashSet(ci)
            : (await db.StockTransactions.IgnoreQueryFilters().Where(t => t.TenantId == tenantId && t.LegacyRef != null).Select(t => t.LegacyRef!).ToListAsync(ct)).ToHashSet(ci);
        var changed = new Dictionary<Guid, (decimal Quantity, decimal UnitCost, DateOnly Date)>();
        var pending = new List<StockTransaction>();
        StockTransaction NewRow(string key, Part part, StockTransactionType type, decimal qty, decimal cost, DateTime? date, string? storeCode, string? siteCode, Action<StockTransaction>? more)
        {
            var store = StoreFor(storeCode, siteCode);
            Level(part, store);
            var t = new StockTransaction { TenantId = tenantId, Type = type, PartId = part.Id, StoreId = store.Id, Quantity = qty, UnitCost = Math.Max(0, cost), Date = Day(date) ?? DateOnly.FromDateTime(DateTime.UtcNow),
                CreatedAt = At(date), CreatedByName = "4CSQL import", LegacyRef = key };
            more?.Invoke(t);
            return t;
        }
        void Post(string key, string? stockNo, StockTransactionType type, decimal qty, decimal cost, DateTime? date, string? storeCode, string? siteCode, Action<StockTransaction>? more = null)
        {
            book.Seen("Stock movement", key);
            if (!string.IsNullOrWhiteSpace(storeCode)) book.Seen("Store", $"store:{K(storeCode)}"); // a store made for the ledger stays while a row names it
            if (done.Contains(key))
            {
                if (ledger is null) { report.Updated("Stock movement"); return; }
                // A mirror sync: the row 4CSQL still has takes its quantity, cost and date (an opening balance follows the open: rule).
                if (key.StartsWith("open:", StringComparison.OrdinalIgnoreCase) || !ledger.TryGetValue(key, out var have)) return;
                var want = (qty, Math.Max(0, cost), Day(date) ?? have.Date);
                if (want != (have.Quantity, have.UnitCost, have.Date)) changed[have.Id] = want;
                return;
            }
            if (string.IsNullOrWhiteSpace(stockNo) || !parts.TryGetValue(K(stockNo), out var part)) { report.Warn($"{key}: unknown part '{stockNo}', skipped."); return; }
            if (qty == 0) return;
            pending.Add(NewRow(key, part, type, qty, cost, date, storeCode, siteCode, more)); done.Add(key); report.Created("Stock movement");
        }
        Guid? Wo(string? no) => Clean(no) is { } n && woByNo.TryGetValue(n, out var id) ? id : null;
        foreach (var r in m.Receipts)
        {
            await b.RoomForAsync(2); // a ledger row may make a store and a stock level
            Post($"rcv:{r.ReceiveID}", r.Stockcode, r.Transfer is not null and not 0 ? StockTransactionType.TransferIn : StockTransactionType.Receipt, Num(r.QtyRec), Num(r.Price1, 4), r.Date, r.SubStoreCode, r.SiteCode, t =>
            {
                var po = Clean(r.PONo) is { } pn && poByLegacyNo.TryGetValue(pn, out var o) ? o : null;
                t.PurchaseOrderId = po?.Id; t.SupplierId = po?.SupplierId ?? (Clean(r.Vendor) is { } v && suppliers.TryGetValue(v, out var s) ? s.Id : suppliers.Values.FirstOrDefault(x => string.Equals(x.Name, Clean(r.Vendor), StringComparison.OrdinalIgnoreCase))?.Id);
                t.PurchaseOrderLineId = po?.Lines.FirstOrDefault(l => l.PartId == t.PartId && !doomedLines.Contains(l.Id))?.Id;
                t.Reference = Trunc(Clean(r.MRNNo) ?? Clean(r.PONo), 100); t.BatchNumber = Trunc(Clean(r.BatchNo), 100); t.ExpiryDate = Day(r.BatchExpiryDate);
                t.Notes = Trunc(string.Join(" · ", new[] { Clean(r.Comments), r.Transfer is not null and not 0 && Clean(r.FromSubStore) is { } f ? $"from {f}" : null }.Where(x => x != null)), 1000) is { Length: > 0 } nn ? nn : null;
            });
            await b.KeepAsync(Made());
        }
        foreach (var r in m.Issues)
        {
            await b.RoomForAsync(2);
            Post($"iss:{r.IssueID}", r.StockNo, r.Transfer is not null and not 0 ? StockTransactionType.TransferOut : StockTransactionType.Issue, -Num(r.QtyIssue), Num(r.Price3, 4), r.DateIssue, r.SubStoreCode, r.SiteCode, t =>
            {
                t.WorkOrderId = r.Transfer is not null and not 0 ? null : Wo(r.WONo); t.Reference = Trunc(Clean(r.IWTNo), 100); t.BatchNumber = Trunc(Clean(r.BatchNo), 100);
                t.Notes = Trunc(string.Join(" · ", new[] { Clean(r.Comments), t.WorkOrderId is null && Clean(r.WONo) is { } wn ? $"WO {wn}" : null, r.Transfer is not null and not 0 && Clean(r.ToSubStoreCode) is { } to ? $"to {to}" : null }.Where(x => x != null)), 1000) is { Length: > 0 } nn ? nn : null;
                t.CreatedByName = Trunc(Clean(r.CreatedByEmpNo), 200) ?? t.CreatedByName;
            });
            await b.KeepAsync(Made());
        }
        foreach (var r in m.Returns)
        {
            await b.RoomForAsync(2);
            Post($"ret:{r.ReturnID}", r.StockNo, StockTransactionType.Return, Num(r.Qty), Num(r.RetPrice, 4), r.Date, r.SubStoreCode, r.SiteCode, t =>
            {
                t.WorkOrderId = Wo(r.WONo); t.Reference = Trunc(Clean(r.IWTNo), 100); t.BatchNumber = Trunc(Clean(r.BatchNo), 100); t.Notes = Trunc(Clean(r.Comment), 1000);
                t.CreatedByName = Trunc(Clean(r.Person), 200) ?? t.CreatedByName;
            });
            await b.KeepAsync(Made());
        }
        foreach (var r in m.Adjustments)
        {
            await b.RoomForAsync(2);
            Post($"adj:{r.AdjustmentID}", r.StockNo, StockTransactionType.Adjustment, Math.Round(r.QtyAdj ?? 0, 3), Num(r.Price4, 4), r.Date, r.SubStoreCode, r.SiteCode, t =>
            {
                t.BatchNumber = Trunc(Clean(r.BatchNo), 100); t.Notes = Trunc(Clean(r.Comment) ?? "Adjustment", 1000); t.CreatedByName = Trunc(Clean(r.Person), 200) ?? t.CreatedByName;
            });
            await b.KeepAsync(Made());
        }
        // Parts with a legacy balance but no history (purged ledgers) get an opening balance so stock on hand matches 4CSQL.
        var withHistory = pending.Select(t => t.PartId).Concat(await db.StockTransactions.IgnoreQueryFilters().Where(t => t.TenantId == tenantId).Select(t => t.PartId).Distinct().ToListAsync(ct)).ToHashSet();
        // A mirror sync keeps each part's balance where 4CSQL's rows put it (the open: rule). A part 4CSQL's ledger moves gets its balance from
        // those rows: an opening balance it has stays as it is (it holds the history before them). A part it does not move holds 4CSQL's stored
        // balance: its opening balance takes it (or goes, at nothing on hand), and one is added when it has none, after the Remove stage took
        // its other rows when it has some (R15: a held stage takes nothing and adds nothing). Rows made in CMX are left alone, as an import leaves them.
        // When a ledger table could not be read, which parts 4CSQL moves is unknown: every opening balance stays as it is (the held stage takes
        // and adds nothing either).
        var ledgerRead = !new[] { "receive", "issue", "return", "adjustment" }.Any(m.Skipped.Contains);
        var moved = new HashSet<Guid>();
        var cmxOwn = new HashSet<Guid>();
        var staged = new Dictionary<Guid, decimal>(); // opening balances waiting for the Remove stage, by part
        if (book.Mirror)
        {
            void Moves(string? stockNo, decimal qty) { if (qty != 0 && !string.IsNullOrWhiteSpace(stockNo) && parts.TryGetValue(K(stockNo), out var p)) moved.Add(p.Id); }
            foreach (var r in m.Receipts) Moves(r.Stockcode, Num(r.QtyRec));
            foreach (var r in m.Issues) Moves(r.StockNo, Num(r.QtyIssue));
            foreach (var r in m.Returns) Moves(r.StockNo, Num(r.Qty));
            foreach (var r in m.Adjustments) Moves(r.StockNo, Math.Round(r.QtyAdj ?? 0, 3));
            cmxOwn = (await db.StockTransactions.IgnoreQueryFilters().Where(t => t.TenantId == tenantId && t.LegacyRef == null).Select(t => t.PartId).Distinct().ToListAsync(ct)).ToHashSet();
        }
        foreach (var s in m.Parts.Where(s => !string.IsNullOrWhiteSpace(s.StockNo) && (book.Mirror || Num(s.StockBalance) != 0)))
        {
            var key = $"open:{K(s.StockNo)}";
            var balance = Num(s.StockBalance);
            var part = parts[Trunc(K(s.StockNo), 100)!];
            if (ledger is null)
            {
                book.Seen("Stock movement", key);
                if (withHistory.Contains(part.Id)) continue;
            }
            else
            {
                var have = ledger.GetValueOrDefault(key);
                var kept = !ledgerRead || moved.Contains(part.Id);
                if (balance != 0 || (have is not null && kept)) book.Seen("Stock movement", key);
                if (kept || balance == 0) continue;
                if (have is not null)
                {
                    if (have.Quantity != balance) changed[have.Id] = (balance, have.UnitCost, have.Date);
                    continue;
                }
                if (cmxOwn.Contains(part.Id)) continue;
            }
            await b.RoomForAsync(2);
            var store = levels.Values.FirstOrDefault(l => l.PartId == part.Id) is { } l ? stores.Values.First(x => x.Id == l.StoreId) : StoreFor(null, s.SiteCode);
            if (ledger is not null && withHistory.Contains(part.Id))
            {
                var t = NewRow(key, part, StockTransactionType.Adjustment, balance, part.AverageCost, DateTime.UtcNow, store.Code, s.SiteCode, x => x.Notes = "Opening balance from 4CSQL");
                staged[part.Id] = balance;
                book.Pending("Stock movement", 1, async () =>
                {
                    db.StockTransactions.Add(t);
                    report.Created("Stock movement");
                    await b.ReleaseAsync(t);
                });
            }
            else Post(key, s.StockNo, StockTransactionType.Adjustment, balance, part.AverageCost, DateTime.UtcNow, store.Code, s.SiteCode, t => t.Notes = "Opening balance from 4CSQL");
            await b.KeepAsync(Made());
        }
        await b.FlushAsync(); // the stores and levels the ledger needs, before its rows
        run.Expect(pending.Count); // the stage's rows: the ledger rows to save
        foreach (var t in pending.OrderBy(t => t.Date).ThenBy(t => t.CreatedAt))
        {
            db.StockTransactions.Add(t);
            run.Advance();
            await b.ReleaseAsync(t);
        }
        await b.FlushAsync();
        foreach (var page in changed.Keys.Chunk(MirrorPage)) // a mirror sync's changed rows, each tracked again only to be changed
            foreach (var t in await db.StockTransactions.IgnoreQueryFilters().Where(t => page.Contains(t.Id)).ToListAsync(ct))
            {
                (t.Quantity, t.UnitCost, t.Date) = changed[t.Id];
                report.Updated("Stock movement");
                await b.ReleaseAsync(t);
            }
        await b.FlushAsync();

        // ---------- Balances and costs ----------
        await RecomputeBalancesAsync(db, tenantId, b.Size, ct);
        var lastPrice = await db.StockTransactions.IgnoreQueryFilters().Where(t => t.TenantId == tenantId && t.Type == StockTransactionType.Receipt && t.UnitCost > 0)
            .GroupBy(t => t.PartId).Select(g => new { g.Key, Price = g.OrderByDescending(t => t.Date).ThenByDescending(t => t.CreatedAt).Select(t => t.UnitCost).First() }).ToListAsync(ct);
        foreach (var lp in lastPrice)
            if (parts.Values.FirstOrDefault(p => p.Id == lp.Key) is { } p && p.LastPurchasePrice != lp.Price)
            {
                p.LastPurchasePrice = lp.Price;
                await b.KeepAsync();
            }
        await b.EndAsync();
        // Each part's ledger total against 4CSQL's balance. A mirror sync counts what its Remove stage leaves: without the rows it did not see,
        // with the opening balances it staged.
        var totals = (await db.StockTransactions.IgnoreQueryFilters().Where(t => t.TenantId == tenantId).GroupBy(t => t.PartId).Select(g => new { g.Key, Qty = g.Sum(t => t.Quantity) }).ToListAsync(ct))
            .ToDictionary(x => x.Key, x => x.Qty);
        if (ledger is not null)
        {
            var seen = book.SeenOf("Stock movement");
            foreach (var t in ledger.Values.Where(t => !seen.Contains(t.Ref))) totals[t.PartId] = totals.GetValueOrDefault(t.PartId) - t.Quantity;
            foreach (var (partId, qty) in staged) totals[partId] = totals.GetValueOrDefault(partId) + qty;
        }
        var mismatched = m.Parts.Where(s => !string.IsNullOrWhiteSpace(s.StockNo)).Select(s => (s.StockNo, Legacy: Num(s.StockBalance), Now: totals.GetValueOrDefault(parts[Trunc(K(s.StockNo), 100)!].Id)))
            .Where(x => Math.Abs(x.Legacy - x.Now) > 0.001m).ToList();
        foreach (var x in mismatched.Take(20)) report.Warn($"Part {x.StockNo}: 4CSQL balance {x.Legacy:0.###} but its transactions add up to {x.Now:0.###}.");
        if (mismatched.Count > 20) report.Warn($"… {mismatched.Count - 20} more parts whose 4CSQL balance differs from their transaction history.");
    }

    /// <summary>A purchase order line's values as the database keeps them (its scales), to tell whether a mirror sync changed it.</summary>
    private static (int, Guid?, string, string?, decimal, decimal, decimal, decimal, Guid?, Guid?) LineState(PurchaseOrderLine l) =>
        (l.LineNumber, l.PartId, l.Description, l.UnitOfMeasure, Math.Round(l.Quantity, 3, MidpointRounding.AwayFromZero), Math.Round(l.UnitPrice, 4, MidpointRounding.AwayFromZero),
            Math.Round(l.DiscountPercent, 3, MidpointRounding.AwayFromZero), Math.Round(l.QuantityReceived, 3, MidpointRounding.AwayFromZero), l.StoreId, l.WorkOrderId);
}
