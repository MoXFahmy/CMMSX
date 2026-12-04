using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FourC.Cmms.Api.Features.Dashboards;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Purchasing;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.ApiKeyTests;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.ServiceAccountTests;

namespace FourC.Cmms.Tests;

/// <summary>
/// The BI feed (0.36.0): flat, read-only datasets for Power BI and similar tools, over the normal site filters and permissions.
/// One organization with two sites is seeded once for the class: five work orders (three at site A, two at site B, two of A's with the
/// same created time), their labour and planned parts, assets, PM schedules, stock, a purchase order at each site, and a key limited to site A.
/// </summary>
public class FeedTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    // One literal per dataset. From release on, columns may be added but never renamed or removed: change a list here only by adding at its end
    // (and in docs/API.md).
    private static readonly Dictionary<string, string[]> Pinned = new()
    {
        ["work-orders"] = ["id", "number", "title", "type", "priority", "status", "siteId", "site", "locationId", "location", "assetId", "assetNumber", "asset", "tradeId", "trade",
            "teamId", "team", "pmScheduleId", "failureCode", "requestedBy", "assetWasDown", "estimatedHours", "downtimeHours", "plannedStart", "dueAt", "startedAt", "completedAt",
            "closedAt", "createdAt", "updatedAt"],
        ["work-order-labour"] = ["id", "workOrderId", "workOrderNumber", "siteId", "site", "employeeId", "employee", "workDate", "hours", "overtimeHours", "rate", "overtimeRate",
            "notes", "createdAt", "updatedAt"],
        ["work-order-parts"] = ["id", "workOrderId", "workOrderNumber", "siteId", "site", "partId", "partNumber", "part", "unit", "storeId", "store", "quantity", "stagedQuantity",
            "notes", "createdAt", "updatedAt"],
        ["assets"] = ["id", "assetNumber", "name", "status", "criticality", "siteId", "site", "locationId", "location", "categoryId", "category", "parentAssetId", "manufacturer",
            "model", "serialNumber", "commissionedOn", "disposedOn", "purchasePrice", "currentValue", "warrantyType", "warrantyExpiresOn", "costCentreId", "createdAt", "updatedAt"],
        ["pm-schedules"] = ["id", "code", "name", "active", "siteId", "site", "assetId", "assetNumber", "asset", "tradeId", "trade", "priority", "type", "basis", "frequency", "unit",
            "workPeriodDays", "leadDays", "startDate", "nextDueDate", "lastDueDate", "lastGeneratedAt", "generationCount", "createdAt", "updatedAt"],
        ["stock-levels"] = ["id", "partId", "partNumber", "part", "unit", "storeId", "store", "siteId", "site", "bin", "minLevel", "reorderLevel", "maxLevel", "quantityOnHand",
            "reserved", "available", "averageCost", "value"],
        ["stock-transactions"] = ["id", "type", "partId", "partNumber", "part", "storeId", "store", "siteId", "site", "quantity", "unitCost", "date", "workOrderId",
            "purchaseOrderId", "supplierId", "costCentreId", "reference", "batchNumber", "expiryDate", "createdBy", "createdAt"],
        ["purchase-orders"] = ["id", "number", "status", "siteId", "site", "supplierId", "supplier", "orderDate", "expectedDate", "currency", "exchangeRate", "lineCount", "subtotal",
            "tax", "shippingCost", "total", "totalInBase", "createdAt", "updatedAt"],
        ["kpis-monthly"] = ["month", "key", "name", "unit", "value"],
    };

    private static readonly string[] WithoutChangeTime = ["stock-levels", "kpis-monthly"];

    private sealed record Seed(Guid Tenant, Guid SiteA, Guid SiteB, HttpClient Admin, Guid[] WorkOrders, Guid[] WorkOrdersA, Guid[] WorkOrdersB, Guid PressAsset, Guid KilnAsset,
        Guid StoreA, Guid StoreB, string KeyA, string KeyAdminReadOnly, DateTimeOffset Recent);

    private static Task<Seed>? seeded;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private async Task<Seed> SeedAsync()
    {
        await Gate.WaitAsync();
        try { return await (seeded ??= BuildAsync()); }
        finally { Gate.Release(); }
    }

    private async Task<Seed> BuildAsync()
    {
        var org = await OrgAsync(fx, emailOn: false);
        var admin = org.Admin;
        var siteA = org.Site;
        var siteB = Id(await Ok(await admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Site B", isActive = true })));
        var press = Id(await Ok(await admin.PostAsJsonAsync("/api/assets", new { name = "Press", siteId = siteA, status = "Active", criticality = "High", warrantyType = "None" })));
        var kiln = Id(await Ok(await admin.PostAsJsonAsync("/api/assets", new { name = "Kiln", siteId = siteB, status = "Active", criticality = "Low", warrantyType = "None" })));
        var task = Id(await Ok(await admin.PostAsJsonAsync("/api/pm-tasks", new { code = "FD1", name = "Check", steps = new[] { "Look" } })));
        foreach (var (site, asset, name) in new[] { (siteA, press, "Press check"), (siteB, kiln, "Kiln check") })
            await Ok(await admin.PostAsJsonAsync("/api/pm-schedules", new
            {
                name, siteId = site, assetId = asset, priority = "Medium", pmTaskId = task, type = "FixedInterval", basis = "Scheduled", frequency = 1, unit = "Month",
                workPeriodDays = 1, wholeMonth = false, leadDays = 0, startDate = Iso(Today.AddYears(1)), timeBased = false, extraTasks = Array.Empty<object>(), assigneeIds = Array.Empty<Guid>(),
            }));
        var (employee, _) = await EmployeeAsync(admin, "F1");

        var t0 = DateTimeOffset.UtcNow.AddDays(-10);
        var recent = DateTimeOffset.UtcNow.AddDays(-1);
        var ids = new Guid[5];
        Guid storeA = default, storeB = default;
        await DbAsync(fx, async db =>
        {
            WorkOrder W(int n, Guid site, Guid asset, DateTimeOffset created, string? title = null) => new()
            {
                TenantId = org.Tenant, Number = $"F-{n}", Title = title ?? $"Job {n}", SiteId = site, AssetId = asset, CreatedAt = created,
            };
            // Work orders 1 and 2 share their created time, so a page that ends between them needs the Id to carry on.
            var w = new[]
            {
                W(1, siteA, press, t0, "Pump, \"main\" check"), W(2, siteA, press, t0), W(3, siteA, press, t0.AddSeconds(1)),
                W(4, siteB, kiln, t0.AddSeconds(2)), W(5, siteB, kiln, t0.AddSeconds(3)),
            };
            w[4].UpdatedAt = recent; // the only one changed lately
            db.WorkOrders.AddRange(w);
            for (var i = 0; i < 5; i++) ids[i] = w[i].Id;

            var sa = new Store { TenantId = org.Tenant, Code = "SA", Name = "Store A", SiteId = siteA };
            var sb = new Store { TenantId = org.Tenant, Code = "SB", Name = "Store B", SiteId = siteB };
            var part = new Part { TenantId = org.Tenant, PartNumber = "P-1", Name = "Bearing", UnitOfMeasure = "each", AverageCost = 2.5m };
            var supplier = new Supplier { TenantId = org.Tenant, Code = "SUP", Name = "Acme" };
            db.AddRange(sa, sb, part, supplier);
            storeA = sa.Id;
            storeB = sb.Id;
            db.StockLevels.AddRange(new StockLevel { TenantId = org.Tenant, PartId = part.Id, StoreId = sa.Id, QuantityOnHand = 10, ReorderLevel = 4 },
                new StockLevel { TenantId = org.Tenant, PartId = part.Id, StoreId = sb.Id, QuantityOnHand = 5 });
            db.StockTransactions.AddRange(
                new StockTransaction { TenantId = org.Tenant, Type = StockTransactionType.Receipt, PartId = part.Id, StoreId = sa.Id, Quantity = 10, UnitCost = 2.5m, Date = Today, CreatedAt = t0, CreatedByName = "Admin" },
                new StockTransaction { TenantId = org.Tenant, Type = StockTransactionType.Receipt, PartId = part.Id, StoreId = sb.Id, Quantity = 5, UnitCost = 2.5m, Date = Today, CreatedAt = t0 });
            db.WorkOrderParts.AddRange(new WorkOrderPart { TenantId = org.Tenant, WorkOrderId = w[0].Id, PartId = part.Id, StoreId = sa.Id, Quantity = 3 },
                new WorkOrderPart { TenantId = org.Tenant, WorkOrderId = w[3].Id, PartId = part.Id, StoreId = sb.Id, Quantity = 1 });
            db.WorkOrderLabor.AddRange(new WorkOrderLabor { TenantId = org.Tenant, WorkOrderId = w[0].Id, EmployeeId = employee, WorkDate = Today, Hours = 2, Rate = 10, OvertimeRate = 15 },
                new WorkOrderLabor { TenantId = org.Tenant, WorkOrderId = w[3].Id, EmployeeId = employee, WorkDate = Today, Hours = 4, OvertimeHours = 1, Rate = 10, OvertimeRate = 15 });
            foreach (var (n, site) in new[] { ("PO-A", siteA), ("PO-B", siteB) })
                db.PurchaseOrders.Add(new PurchaseOrder
                {
                    TenantId = org.Tenant, Number = n, SiteId = site, SupplierId = supplier.Id, OrderDate = Today, TaxPercent = 10, ShippingCost = 5,
                    Lines = [new PurchaseOrderLine { LineNumber = 1, PartId = part.Id, Description = "Bearing", Quantity = 4, UnitPrice = 2.5m, StoreId = n == "PO-A" ? sa.Id : sb.Id }],
                });
            await db.SaveChangesAsync();
            return true;
        });

        var account = await ServiceAccountAsync(admin, "BI site A", "Viewer", [siteA]);
        var keyA = (await KeyAsync(admin, account, readOnly: true, name: "Site A")).Key;
        var all = await ServiceAccountAsync(admin, "BI everything", "Administrator");
        var keyAll = (await KeyAsync(admin, all, readOnly: true, name: "Everything")).Key;
        return new Seed(org.Tenant, siteA, siteB, admin, ids, ids[..3], ids[3..], press, kiln, storeA, storeB, keyA, keyAll, recent);
    }

    private static List<Guid> IdsOf(JsonElement page) => page.GetProperty("rows").EnumerateArray().Select(Id).ToList();

    private static async Task<JsonElement> RowsAsync(HttpClient c, string dataset, string query = "") => await Ok(await c.GetAsync($"/api/feed/{dataset}{(query.Length == 0 ? "" : "?" + query)}"));

    /// <summary>A CSV text as rows of fields (RFC 4180: quoted fields, doubled quotes, CRLF).</summary>
    private static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else field.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') { row.Add(field.ToString()); field.Clear(); rows.Add(row); row = []; i++; }
            else field.Append(ch);
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }

    [Fact]
    public void Dataset_columns_are_pinned()
    {
        Assert.Equal(Pinned.Keys.Order(), FeedDatasets.Columns.Keys.Order());
        foreach (var (key, columns) in Pinned) Assert.True(columns.SequenceEqual(FeedDatasets.Columns[key]), $"{key}: {string.Join(",", FeedDatasets.Columns[key])}");
        // Which datasets carry a change time is part of the shape too.
        Assert.Equal(WithoutChangeTime.Order(), FeedDatasets.All.Where(d => !d.Modifiable).Select(d => d.Key).Order());
    }

    [SkippableFact]
    public async Task Every_dataset_answers_its_pinned_columns_in_json_and_csv()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        var list = (await Ok(await s.Admin.GetAsync("/api/feed"))).EnumerateArray().ToList();
        Assert.Equal(Pinned.Keys.Order(), list.Select(d => d.GetProperty("key").GetString()!).Order());
        foreach (var d in list)
        {
            var key = d.GetProperty("key").GetString()!;
            Assert.Equal(Pinned[key], d.GetProperty("columns").EnumerateArray().Select(c => c.GetString()!));
            Assert.Equal(!WithoutChangeTime.Contains(key), d.GetProperty("modifiedSince").GetBoolean());
            var page = await RowsAsync(s.Admin, key);
            var rows = page.GetProperty("rows").EnumerateArray().ToList();
            Assert.NotEmpty(rows);
            foreach (var row in rows) Assert.Equal(Pinned[key], row.EnumerateObject().Select(p => p.Name));
            var csv = ParseCsv(await (await s.Admin.GetAsync($"/api/feed/{key}?format=csv")).Content.ReadAsStringAsync());
            Assert.Equal(Pinned[key], csv[0]);
            Assert.Equal(rows.Count + 1, csv.Count);
            Assert.All(csv.Skip(1), r => Assert.Equal(Pinned[key].Length, r.Count));
        }
        // Dates are ISO 8601 in UTC with a Z, day-only dates are plain days, and numbers are numbers.
        var wo = (await RowsAsync(s.Admin, "work-orders")).GetProperty("rows").EnumerateArray().First();
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?Z$", wo.GetProperty("createdAt").GetString());
        Assert.Equal(JsonValueKind.Null, wo.GetProperty("completedAt").ValueKind);
        var labour = (await RowsAsync(s.Admin, "work-order-labour")).GetProperty("rows").EnumerateArray().First();
        Assert.Matches(@"^\d{4}-\d\d-\d\d$", labour.GetProperty("workDate").GetString());
        Assert.Equal(JsonValueKind.Number, labour.GetProperty("hours").ValueKind);
        // The names are the readable ones.
        Assert.Equal(("Site", "Press"), (wo.GetProperty("site").GetString(), wo.GetProperty("asset").GetString()));
    }

    [SkippableFact]
    public async Task Paging_walks_all_rows_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        foreach (var limit in new[] { 2, 1 })
        {
            var seen = new List<Guid>();
            string? after = null;
            var pages = 0;
            do
            {
                var page = await RowsAsync(s.Admin, "work-orders", $"limit={limit}" + (after is null ? "" : $"&after={after}"));
                var rows = IdsOf(page);
                Assert.InRange(rows.Count, 1, limit);
                seen.AddRange(rows);
                after = page.GetProperty("next").ValueKind == JsonValueKind.Null ? null : page.GetProperty("next").GetString();
                pages++;
            } while (after is not null && pages < 10);
            Assert.Equal((int)Math.Ceiling(5.0 / limit), pages);
            Assert.Equal(5, seen.Count);
            Assert.Equal(s.WorkOrders.Order(), seen.Order());
            Assert.Equal(seen.Count, seen.Distinct().Count());
        }
        // One page holds them all, in created order (the two that share a time come first, in the database's order of Ids), with no next page.
        var whole = await RowsAsync(s.Admin, "work-orders");
        Assert.Equal(JsonValueKind.Null, whole.GetProperty("next").ValueKind);
        var created = whole.GetProperty("rows").EnumerateArray().Select(r => DateTimeOffset.Parse(r.GetProperty("createdAt").GetString()!, CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(created.Order(), created);
        Assert.Equal(new[] { s.WorkOrders[0], s.WorkOrders[1] }.Order(), IdsOf(whole).Take(2).Order());
    }

    [SkippableFact]
    public async Task Csv_has_header_and_next_cursor_header()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        var first = await s.Admin.GetAsync("/api/feed/work-orders?format=csv&limit=2");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("text/csv", first.Content.Headers.ContentType!.MediaType);
        Assert.Equal("utf-8", first.Content.Headers.ContentType.CharSet);
        var cursor = Assert.Single(first.Headers.GetValues("X-Next-Cursor"));
        Assert.False(string.IsNullOrEmpty(cursor));
        var text = await first.Content.ReadAsStringAsync();
        Assert.StartsWith(string.Join(",", Pinned["work-orders"]) + "\r\n", text);
        var rows = ParseCsv(text);
        Assert.Equal(3, rows.Count); // the header and two rows
        // A title with a comma and quotes comes back as it was written.
        var number = Pinned["work-orders"].ToList().IndexOf("number");
        var title = Pinned["work-orders"].ToList().IndexOf("title");
        var all = ParseCsv(await (await s.Admin.GetAsync("/api/feed/work-orders?format=csv")).Content.ReadAsStringAsync());
        Assert.Equal("Pump, \"main\" check", all.Single(r => r[number] == "F-1")[title]);
        // The cursor walks on; the last page carries none.
        var second = await s.Admin.GetAsync($"/api/feed/work-orders?format=csv&limit=2&after={cursor}");
        var third = await s.Admin.GetAsync($"/api/feed/work-orders?format=csv&limit=2&after={Assert.Single(second.Headers.GetValues("X-Next-Cursor"))}");
        Assert.Equal(2, ParseCsv(await second.Content.ReadAsStringAsync()).Count - 1);
        Assert.Equal(1, ParseCsv(await third.Content.ReadAsStringAsync()).Count - 1);
        Assert.True(!third.Headers.TryGetValues("X-Next-Cursor", out var none) || none.All(string.IsNullOrEmpty));
        // JSON takes the same cursor.
        Assert.Equal(2, IdsOf(await RowsAsync(s.Admin, "work-orders", $"limit=2&after={cursor}")).Count);
    }

    [SkippableFact]
    public async Task Modified_since_filters_where_supported_and_400_where_not()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        var since = Uri.EscapeDataString(s.Recent.AddHours(-1).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        Assert.Equal([s.WorkOrders[4]], IdsOf(await RowsAsync(s.Admin, "work-orders", $"modifiedSince={since}")));
        var future = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(1).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        Assert.Empty(IdsOf(await RowsAsync(s.Admin, "assets", $"modifiedSince={future}")));
        Assert.Equal(2, IdsOf(await RowsAsync(s.Admin, "assets", "modifiedSince=2000-01-01T00:00:00Z")).Count);
        foreach (var key in FeedDatasets.All.Where(d => d.Modifiable).Select(d => d.Key)) await Ok(await s.Admin.GetAsync($"/api/feed/{key}?modifiedSince={since}"));
        foreach (var key in WithoutChangeTime)
        {
            var body = await Bad(await s.Admin.GetAsync($"/api/feed/{key}?modifiedSince={since}"));
            Assert.Contains("This dataset has no change time.", body);
        }
        Assert.Contains("modifiedSince", await Bad(await s.Admin.GetAsync("/api/feed/work-orders?modifiedSince=yesterday")));
        // Stock moves (made ten days ago) are filtered by the time they were made.
        Assert.Empty(IdsOf(await RowsAsync(s.Admin, "stock-transactions", $"modifiedSince={since}")));
        var before = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-11).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        Assert.Equal(2, IdsOf(await RowsAsync(s.Admin, "stock-transactions", $"modifiedSince={before}")).Count);
    }

    [SkippableFact]
    public async Task Modified_since_takes_iso_8601_only_and_is_inclusive()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        // A culture-shaped date is refused, not read as 12 January.
        Assert.Contains("modifiedSince", await Bad(await s.Admin.GetAsync("/api/feed/work-orders?modifiedSince=01/12/2026")));
        Assert.Contains("modifiedSince", await Bad(await s.Admin.GetAsync("/api/feed/work-orders?modifiedSince=12%20January%202026")));

        // At exactly a row's own time (the oldest two share one) the row is included: the watermark is "from here on", not "after".
        var page = await RowsAsync(s.Admin, "work-orders");
        var first = page.GetProperty("rows").EnumerateArray().Single(r => Id(r) == s.WorkOrders[0]);
        var at = first.GetProperty("createdAt").GetString()!;
        Assert.Contains(s.WorkOrders[0], IdsOf(await RowsAsync(s.Admin, "work-orders", $"modifiedSince={Uri.EscapeDataString(at)}")));
        // The short forms: a day, minutes, no offset (UTC), whole seconds with fractions.
        Assert.Equal(5, IdsOf(await RowsAsync(s.Admin, "work-orders", "modifiedSince=2000-01-01")).Count);
        Assert.Equal(5, IdsOf(await RowsAsync(s.Admin, "work-orders", "modifiedSince=2000-01-01T00:00")).Count);
        Assert.Equal(5, IdsOf(await RowsAsync(s.Admin, "work-orders", "modifiedSince=2000-01-01T00:00:00")).Count);
        Assert.Equal(5, IdsOf(await RowsAsync(s.Admin, "work-orders", "modifiedSince=2000-01-01T00:00:00.1234567Z")).Count);

        // A "+02:00" offset sent unencoded (the plus arrives as a space) still means two hours ahead of UTC.
        var local = s.Recent.AddHours(-1).ToOffset(TimeSpan.FromHours(2)).ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture);
        Assert.EndsWith("+02:00", local);
        Assert.Equal([s.WorkOrders[4]], IdsOf(await RowsAsync(s.Admin, "work-orders", $"modifiedSince={local}")));
    }

    [SkippableFact]
    public async Task Bad_inputs_are_refused_with_a_clear_message_in_both_languages()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        async Task<string> Ask(string query, string? language = null)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "/api/feed/work-orders?" + query);
            if (language is not null) req.Headers.Add("Accept-Language", language);
            return await Bad(await s.Admin.SendAsync(req));
        }
        Assert.Contains("The cursor isn't valid", await Ask("after=not-a-cursor"));
        Assert.Contains("المؤشر غير صالح", await Ask("after=not-a-cursor", "ar"));
        // A cursor that decodes but is not ticks:guid.
        Assert.Contains("The cursor isn't valid", await Ask("after=" + Convert.ToBase64String(Encoding.UTF8.GetBytes("12:xyz")).TrimEnd('=').Replace('+', '-').Replace('/', '_')));
        Assert.Contains("Choose json or csv.", await Ask("format=xml"));
        Assert.Contains("This dataset has no change time.", await Bad(await s.Admin.GetAsync("/api/feed/stock-levels?modifiedSince=2026-01-01")));
        using var arabic = new HttpRequestMessage(HttpMethod.Get, "/api/feed/stock-levels?modifiedSince=2026-01-01");
        arabic.Headers.Add("Accept-Language", "ar");
        Assert.Contains("لا يحمل هذا الجدول وقت تغيير", await Bad(await s.Admin.SendAsync(arabic)));
        Assert.Equal(HttpStatusCode.NotFound, (await s.Admin.GetAsync("/api/feed/nothing-here")).StatusCode);
    }

    [SkippableFact]
    public async Task Limit_outside_1_to_5000_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        foreach (var limit in new[] { "0", "-1", "5001", "100000" }) Assert.Contains("Choose a limit from 1 to 5000.", await Bad(await s.Admin.GetAsync($"/api/feed/work-orders?limit={limit}")));
        // Not a number: the feed's own message, in English and in Arabic (not the framework's bare 400).
        foreach (var limit in new[] { "abc", "1.5", "1e3", "%2B5", "%205" })
        {
            Assert.Contains("Choose a limit from 1 to 5000.", await Bad(await s.Admin.GetAsync($"/api/feed/work-orders?limit={limit}")));
            using var arabic = new HttpRequestMessage(HttpMethod.Get, $"/api/feed/work-orders?limit={limit}");
            arabic.Headers.Add("Accept-Language", "ar");
            Assert.Contains("اختر حدًا من 1 إلى 5000.", await Bad(await s.Admin.SendAsync(arabic)));
        }
        Assert.Equal(5, IdsOf(await RowsAsync(s.Admin, "work-orders", "limit=5000")).Count);
        Assert.Single(IdsOf(await RowsAsync(s.Admin, "work-orders", "limit=1")));
        Assert.Equal(5, IdsOf(await RowsAsync(s.Admin, "work-orders")).Count); // the default holds everything here
    }

    [SkippableFact]
    public async Task Site_limited_key_reads_only_its_site()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        var c = KeyClient(fx, s.KeyA);
        Assert.Equal(s.WorkOrdersA.Order(), IdsOf(await RowsAsync(c, "work-orders")).Order());
        Assert.Equal(s.WorkOrders.Order(), IdsOf(await RowsAsync(s.Admin, "work-orders")).Order());
        foreach (var key in new[] { "work-orders", "work-order-labour", "work-order-parts", "assets", "pm-schedules", "stock-levels", "stock-transactions", "purchase-orders" })
        {
            var admin = (await RowsAsync(s.Admin, key)).GetProperty("rows").EnumerateArray().ToList();
            var mine = (await RowsAsync(c, key)).GetProperty("rows").EnumerateArray().ToList();
            Assert.True(admin.Count > mine.Count, $"{key}: the administrator sees {admin.Count}, the key {mine.Count}.");
            Assert.NotEmpty(mine);
            // Every row of the key says site A (or, with no site column, belongs to a store at A).
            foreach (var row in mine) Assert.Equal(s.SiteA, row.GetProperty("siteId").GetGuid());
        }
        var stock = (await RowsAsync(c, "stock-levels")).GetProperty("rows").EnumerateArray().Single();
        Assert.Equal((s.StoreA, 10m, 3m, 7m), (stock.GetProperty("storeId").GetGuid(), stock.GetProperty("quantityOnHand").GetDecimal(), stock.GetProperty("reserved").GetDecimal(),
            stock.GetProperty("available").GetDecimal()));
        Assert.Equal(25m, stock.GetProperty("value").GetDecimal());
        // The purchase order: 4 × 2.50 = 10.00, tax 10 % = 1.00, shipping 5.00.
        var po = (await RowsAsync(c, "purchase-orders")).GetProperty("rows").EnumerateArray().Single();
        Assert.Equal(("PO-A", 1, 10m, 1m, 5m, 16m), (po.GetProperty("number").GetString(), po.GetProperty("lineCount").GetInt32(), po.GetProperty("subtotal").GetDecimal(),
            po.GetProperty("tax").GetDecimal(), po.GetProperty("shippingCost").GetDecimal(), po.GetProperty("total").GetDecimal()));
        await Ok(await c.GetAsync("/api/feed/kpis-monthly"));
    }

    [SkippableFact]
    public async Task Read_only_key_can_read_feed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        var c = KeyClient(fx, s.KeyAdminReadOnly);
        Assert.Equal(Pinned.Count, (await Ok(await c.GetAsync("/api/feed"))).GetArrayLength());
        Assert.Equal(5, IdsOf(await RowsAsync(c, "work-orders")).Count);
        // It can only read.
        var write = await c.PostAsJsonAsync("/api/feed/work-orders", new { });
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Contains("This key is read-only.", await write.Content.ReadAsStringAsync());
        // The key's own limit applies: 120 requests a minute.
        var org = await OrgAsync(fx, emailOn: false);
        var account = await ServiceAccountAsync(org.Admin, "BI busy", "Viewer");
        var busy = KeyClient(fx, (await KeyAsync(org.Admin, account, readOnly: true, name: "Busy")).Key);
        HttpResponseMessage last = null!;
        for (var i = 0; i < 121; i++) last = await busy.GetAsync("/api/feed");
        Assert.Equal(HttpStatusCode.TooManyRequests, last.StatusCode);
    }

    [SkippableFact]
    public async Task Dataset_without_permission_forbidden()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        // No reports.view: nothing.
        var technician = await UserAsync(fx, s.Admin, "Technician");
        Assert.Equal(HttpStatusCode.Forbidden, (await technician.Client.GetAsync("/api/feed")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await technician.Client.GetAsync("/api/feed/work-orders")).StatusCode);
        // Reports plus work orders: the work order datasets (and KPIs of reports it may see), not the stock, assets, PMs or purchase orders.
        await Ok(await s.Admin.PostAsJsonAsync("/api/roles", new { name = "Work order reader", description = "", permissions = new[] { "reports.view", "workorders.view" } }));
        var reader = await UserAsync(fx, s.Admin, "Work order reader");
        var listed = (await Ok(await reader.Client.GetAsync("/api/feed"))).EnumerateArray().Select(d => d.GetProperty("key").GetString()!).ToList();
        Assert.Equal(new[] { "kpis-monthly", "work-order-labour", "work-order-parts", "work-orders" }, listed.Order());
        await Ok(await reader.Client.GetAsync("/api/feed/work-orders"));
        foreach (var key in new[] { "assets", "pm-schedules", "stock-levels", "stock-transactions", "purchase-orders" })
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.Client.GetAsync($"/api/feed/{key}")).StatusCode);
        // Work orders without reports.view: refused too.
        await Ok(await s.Admin.PostAsJsonAsync("/api/roles", new { name = "Assets only", description = "", permissions = new[] { "reports.view", "assets.view" } }));
        var assets = await UserAsync(fx, s.Admin, "Assets only");
        Assert.Equal(HttpStatusCode.Forbidden, (await assets.Client.GetAsync("/api/feed/work-orders")).StatusCode);
        await Ok(await assets.Client.GetAsync("/api/feed/assets"));
    }

    private static List<(string Month, string Key, decimal? Value)> MonthlyRows(JsonElement page) => page.GetProperty("rows").EnumerateArray()
        .Select(r => (r.GetProperty("month").GetString()!, r.GetProperty("key").GetString()!, r.GetProperty("value").ValueKind == JsonValueKind.Null ? (decimal?)null : r.GetProperty("value").GetDecimal())).ToList();

    [SkippableFact]
    public async Task Kpis_monthly_matches_trend_service()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var s = await SeedAsync();
        var keys = string.Join(",", KpiCatalog.All.Select(k => k.Key));
        foreach (var (who, client) in new[] { ("administrator", s.Admin), ("site A key", KeyClient(fx, s.KeyA)) })
        {
            // The same figures the trend endpoint gives (both go through KpiService.TrendAsync), one row per month and KPI, oldest month first.
            var trend = await Ok(await client.GetAsync($"/api/kpis/trend?keys={keys}&months=24"));
            var months = trend.GetProperty("months").EnumerateArray().Select(m => m.GetString()!).ToList();
            var expected = new List<(string, string, decimal?)>();
            var series = trend.GetProperty("series").EnumerateArray().ToList();
            for (var i = 0; i < months.Count; i++)
                foreach (var one in series)
                {
                    var v = one.GetProperty("values")[i];
                    expected.Add((months[i], one.GetProperty("key").GetString()!, v.ValueKind == JsonValueKind.Null ? null : v.GetDecimal()));
                }
            Assert.Equal(24 * KpiCatalog.All.Count, expected.Count);
            var feed = MonthlyRows(await RowsAsync(client, "kpis-monthly"));
            Assert.True(expected.SequenceEqual(feed), $"{who}: the feed differs from the trend.");
            Assert.Contains(feed, r => r.Value > 0);
            // Paged by hand it is the same rows, once each.
            var walked = new List<(string, string, decimal?)>();
            string? after = null;
            do
            {
                var page = await RowsAsync(client, "kpis-monthly", "limit=100" + (after is null ? "" : $"&after={after}"));
                walked.AddRange(MonthlyRows(page));
                after = page.GetProperty("next").ValueKind == JsonValueKind.Null ? null : page.GetProperty("next").GetString();
            } while (after is not null);
            Assert.True(expected.SequenceEqual(walked), $"{who}: paging changed the rows.");
        }
        // The names are the English ones whatever the language.
        using var arabic = new HttpRequestMessage(HttpMethod.Get, "/api/feed/kpis-monthly?limit=1");
        arabic.Headers.Add("Accept-Language", "ar");
        Assert.Equal("Work orders raised", (await Ok(await s.Admin.SendAsync(arabic))).GetProperty("rows")[0].GetProperty("name").GetString());
    }
}
