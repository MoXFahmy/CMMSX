using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: defining kits and what protects the definitions.</summary>
public class KitDefinitionTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<Guid> PartAsync(HttpClient c, string no, bool shelf = false, Guid? store = null) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/parts", new
        {
            partNumber = no, name = $"Part {no}", unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = shelf, allowNegativeStock = false,
            levels = store is { } s ? new[] { new { storeId = s, bin = "A1", minLevel = 0, reorderLevel = 0, maxLevel = 0, reorderQuantity = 0 } } : [],
        })));

    private static Task<HttpResponseMessage> Define(HttpClient c, Guid kit, bool isKit, params (Guid Part, decimal Qty)[] lines) =>
        c.PutAsJsonAsync($"/api/inventory/parts/{kit}/kit", new { isKit, components = lines.Select(l => new { partId = l.Part, quantityPerKit = l.Qty }) });

    private static async Task Refused(HttpResponseMessage r, string message)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.BadRequest, $"{(int)r.StatusCode}: {body}");
        Assert.Contains(message, body);
    }

    [SkippableFact]
    public async Task Making_a_kit_needs_inventory_manage()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var kit = await PartAsync(o.Admin, "K-1");
        var a = await PartAsync(o.Admin, "A-1");
        var role = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/roles", new { name = "Viewer only", description = (string?)null, permissions = new[] { "inventory.view" } })));
        var email = Addr("viewer");
        await Ok(await o.Admin.PostAsJsonAsync("/api/users", new { fullName = "Viewer", email, isActive = true, roleIds = new[] { role }, password = Password }));
        var viewer = fx.Client();
        await Ok(await viewer.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false }));
        Assert.Equal(HttpStatusCode.Forbidden, (await Define(viewer, kit, true, (a, 1))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"/api/inventory/parts/{kit}/kit")).StatusCode);
        await Ok(await Define(o.Admin, kit, true, (a, 1)));
    }

    [SkippableFact]
    public async Task Kit_list_saves_and_reads_back_with_used_in()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var kit = await PartAsync(o.Admin, "K-1");
        var kit2 = await PartAsync(o.Admin, "K-2");
        var a = await PartAsync(o.Admin, "A-1");
        var b = await PartAsync(o.Admin, "B-1");
        var c = await PartAsync(o.Admin, "C-1");

        await Ok(await Define(o.Admin, kit, true, (a, 2), (b, 1.5m)));
        await Ok(await Define(o.Admin, kit2, true, (a, 1)));
        var read = await Ok(await o.Admin.GetAsync($"/api/inventory/parts/{kit}/kit"));
        Assert.True(read.GetProperty("isKit").GetBoolean());
        var rows = read.GetProperty("components").EnumerateArray().ToList();
        Assert.Equal(["A-1", "B-1"], rows.Select(r => r.GetProperty("partNumber").GetString()));
        Assert.Equal([2m, 1.5m], rows.Select(r => r.GetProperty("quantityPerKit").GetDecimal()));
        Assert.Equal("EA", rows[0].GetProperty("unit").GetString());
        Assert.Equal(a, rows[0].GetProperty("partId").GetGuid());

        // A part's page says which kits it is inside.
        var usedIn = (await Ok(await o.Admin.GetAsync($"/api/inventory/parts/{a}/kit"))).GetProperty("usedIn").EnumerateArray().ToList();
        Assert.Equal(["K-1", "K-2"], usedIn.Select(r => r.GetProperty("partNumber").GetString()));
        Assert.False((await Ok(await o.Admin.GetAsync($"/api/inventory/parts/{a}/kit"))).GetProperty("isKit").GetBoolean());

        // Saving again replaces the list: B goes, C comes, A's quantity changes (A keeps its row).
        await Ok(await Define(o.Admin, kit, true, (a, 4), (c, 1)));
        rows = (await Ok(await o.Admin.GetAsync($"/api/inventory/parts/{kit}/kit"))).GetProperty("components").EnumerateArray().ToList();
        Assert.Equal(["A-1", "C-1"], rows.Select(r => r.GetProperty("partNumber").GetString()));
        Assert.Equal(4m, rows[0].GetProperty("quantityPerKit").GetDecimal());
        Assert.Empty((await Ok(await o.Admin.GetAsync($"/api/inventory/parts/{b}/kit"))).GetProperty("usedIn").EnumerateArray());

        // The rules answer with their message.
        await Refused(await Define(o.Admin, kit, true), "A kit needs at least one part inside it.");
        await Refused(await Define(o.Admin, kit, true, (kit, 1)), "A kit can't hold itself.");
        await Refused(await Define(o.Admin, kit, true, (a, 1), (a, 1)), "A-1 is listed twice.");
        await Refused(await Define(o.Admin, kit, true, (a, 0)), "Quantity per kit must be positive.");
        await Refused(await Define(o.Admin, kit, true, (kit2, 1)), "K-2 is a kit: a kit can't hold another kit.");

        // Not a kit any more: the list is cleared.
        await Ok(await Define(o.Admin, kit, false));
        read = await Ok(await o.Admin.GetAsync($"/api/inventory/parts/{kit}/kit"));
        Assert.False(read.GetProperty("isKit").GetBoolean());
        Assert.Empty(read.GetProperty("components").EnumerateArray());
        Assert.Equal(["K-2"], (await Ok(await o.Admin.GetAsync($"/api/inventory/parts/{a}/kit"))).GetProperty("usedIn").EnumerateArray().Select(r => r.GetProperty("partNumber").GetString()));
    }

    [SkippableFact]
    public async Task Component_cannot_switch_to_serial_or_shelf()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var kit = await PartAsync(o.Admin, "K-1");
        var a = await PartAsync(o.Admin, "A-1");
        await Ok(await Define(o.Admin, kit, true, (a, 1)));

        // Shelf-life through the part page.
        var put = await o.Admin.PutAsJsonAsync($"/api/parts/{a}", new
        {
            partNumber = "A-1", name = "Part A-1", unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = true, allowNegativeStock = false,
        });
        await Refused(put, "A-1 is inside kit K-1: take it out of the kit first.");
        // Serial tracking through its own switch.
        await Refused(await o.Admin.PostAsJsonAsync($"/api/parts/{a}/serial-tracking", new { on = true, stores = Array.Empty<object>() }), "A-1 is inside kit K-1: take it out of the kit first.");

        // Out of the kit, the same switch is fine.
        await Ok(await Define(o.Admin, kit, false));
        await Ok(await o.Admin.PutAsJsonAsync($"/api/parts/{a}", new
        {
            partNumber = "A-1", name = "Part A-1", unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = true, allowNegativeStock = false,
        }));
    }

    [SkippableFact]
    public async Task Kit_with_stock_cannot_stop_being_a_kit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var store = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/stores", new { code = "MAIN", name = "Main", siteId = o.Site })));
        var kit = await PartAsync(o.Admin, "K-1", store: store);
        var a = await PartAsync(o.Admin, "A-1");
        await Ok(await Define(o.Admin, kit, true, (a, 1)));
        await Ok(await o.Admin.PostAsJsonAsync("/api/inventory/receive", new { partId = kit, storeId = store, quantity = 2, unitCost = 5 }));

        await Refused(await Define(o.Admin, kit, false), "K-1 has assembled kits in stock: break them first.");
        Assert.True((await Ok(await o.Admin.GetAsync($"/api/inventory/parts/{kit}/kit"))).GetProperty("isKit").GetBoolean());

        await Ok(await o.Admin.PostAsJsonAsync("/api/inventory/adjust", new { partId = kit, storeId = store, quantity = -2, notes = "Counted" }));
        await Ok(await Define(o.Admin, kit, false));
    }

    [SkippableFact]
    public async Task Kit_part_cannot_be_made_serial()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var kit = await PartAsync(o.Admin, "K-1");
        var a = await PartAsync(o.Admin, "A-1");
        var shelf = await PartAsync(o.Admin, "SH-1", shelf: true);
        await Refused(await Define(o.Admin, kit, true, (shelf, 1)), "SH-1 is a shelf-life item: a kit can't hold it.");
        await Ok(await Define(o.Admin, kit, true, (a, 1)));

        await Refused(await o.Admin.PostAsJsonAsync($"/api/parts/{kit}/serial-tracking", new { on = true, stores = Array.Empty<object>() }), "A kit can't be serial-tracked or a shelf-life item.");
        await Refused(await o.Admin.PutAsJsonAsync($"/api/parts/{kit}", new
        {
            partNumber = "K-1", name = "Part K-1", unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = true, allowNegativeStock = false,
        }), "A kit can't be serial-tracked or a shelf-life item.");

        // A part that is already serial-tracked or shelf-life can't be made a kit.
        var serial = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/parts", new
        {
            partNumber = "SR-1", name = "Serial part", unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = false, allowNegativeStock = false,
            isSerialTracked = true, levels = Array.Empty<object>(),
        })));
        await Refused(await Define(o.Admin, serial, true, (a, 1)), "A kit can't be serial-tracked or a shelf-life item.");
        await Refused(await Define(o.Admin, shelf, true, (a, 1)), "A kit can't be serial-tracked or a shelf-life item.");
    }
}
