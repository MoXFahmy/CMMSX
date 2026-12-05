using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Safety;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.BilingualEditTests;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.SafetyRig;

namespace FourC.Cmms.Tests;

/// <summary>0.40.0 Task 10: the permit board (spec §1 Board): live permits by site and area, lock counts, time left and conflicts.</summary>
public class PermitBoardTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<Guid> WorkAsync(HttpClient admin, Guid site, Guid? location = null) =>
        Id(await Ok(await admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Weld the rail", siteId = site, locationId = location, priority = "Medium", type = "Corrective", assigneeIds = Array.Empty<Guid>(),
        })));

    private static async Task<Guid> LocationAsync(HttpClient admin, Guid site, string code, string name, Guid? parent = null) =>
        Id(await Ok(await admin.PostAsJsonAsync("/api/locations", new { siteId = site, parentId = parent, code, name, type = parent is null ? "Building" : "Room", criticality = "Medium", isActive = true })));

    private static List<JsonElement> Permits(JsonElement board) =>
        board.GetProperty("sites").EnumerateArray().SelectMany(s => s.GetProperty("areas").EnumerateArray()).SelectMany(a => a.GetProperty("permits").EnumerateArray()).ToList();

    private static JsonElement PermitOf(JsonElement board, Guid id) => Permits(board).Single(p => p.GetProperty("id").GetGuid() == id);

    [SkippableFact]
    public async Task The_board_groups_live_permits_by_site_and_area()
    {
        Skip.IfNot(fx.Enabled);
        var org = await OrgAsync(fx, emailOn: false);
        var bay = await LocationAsync(org.Admin, org.Site, "B1", "Bay", org.Location); // under "Hall" (the organization's first location)
        var yard = await LocationAsync(org.Admin, org.Site, "Y1", "Yard");
        var now = DateTimeOffset.UtcNow;
        var inBay = await WorkAsync(org.Admin, org.Site, bay);
        var inYard = await WorkAsync(org.Admin, org.Site, yard);
        var nowhere = await WorkAsync(org.Admin, org.Site);
        var finished = await WorkAsync(org.Admin, org.Site, yard);
        var ending = await PermitAsync(fx, inBay, "HOT", PermitStatus.Issued, now.AddMinutes(-10), now.AddMinutes(80));
        var waiting = await PermitAsync(fx, inYard, "ELEC", PermitStatus.Requested);
        var lapsed = await PermitAsync(fx, nowhere, "HGT", PermitStatus.Issued, now.AddHours(-3), now.AddMinutes(-1));
        var closed = await PermitAsync(fx, finished, "HOT", PermitStatus.Closed, now.AddHours(-5), now.AddHours(-1));
        await IsolationAsync(fx, inBay, "BRK-1", applied: now.AddMinutes(-20), verified: now.AddMinutes(-15));
        await IsolationAsync(fx, inBay, "BRK-2");

        var board = await Ok(await org.Admin.GetAsync("/api/permits/board"));
        var sites = board.GetProperty("sites").EnumerateArray().ToList();
        var site = Assert.Single(sites);
        Assert.Equal(org.Site, site.GetProperty("siteId").GetGuid());
        Assert.Equal("Site", site.GetProperty("siteName").GetString());
        var areas = site.GetProperty("areas").EnumerateArray().ToList();
        Assert.Equal(["Hall", "Yard", "No area"], areas.Select(a => a.GetProperty("name").GetString()).ToList()); // "No area" last
        Assert.Equal(org.Location, areas[0].GetProperty("locationId").GetGuid()); // the bay's area is its top-level location
        Assert.Equal(yard, areas[1].GetProperty("locationId").GetGuid());
        Assert.Equal(JsonValueKind.Null, areas[2].GetProperty("locationId").ValueKind);
        Assert.DoesNotContain(Permits(board), p => p.GetProperty("id").GetGuid() == closed);
        Assert.Equal(3, Permits(board).Count);

        var hot = PermitOf(board, ending);
        Assert.Equal("Issued", hot.GetProperty("status").GetString());
        Assert.False(hot.GetProperty("expired").GetBoolean());
        Assert.Equal(80, hot.GetProperty("endsInMinutes").GetInt32());
        Assert.Equal((1, 2), (hot.GetProperty("locksOn").GetInt32(), hot.GetProperty("locksTotal").GetInt32()));
        Assert.Equal(inBay, hot.GetProperty("workOrderId").GetGuid());
        Assert.StartsWith("Hot work", hot.GetProperty("typeName").GetString());
        Assert.True(hot.TryGetProperty("holderName", out _));

        var wait = PermitOf(board, waiting);
        Assert.Equal("Requested", wait.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, wait.GetProperty("endsInMinutes").ValueKind);
        Assert.Equal((0, 0), (wait.GetProperty("locksOn").GetInt32(), wait.GetProperty("locksTotal").GetInt32()));

        var late = PermitOf(board, lapsed); // Issued past ValidTo shows "Expired" until the sweep suspends it
        Assert.Equal("Issued", late.GetProperty("status").GetString());
        Assert.True(late.GetProperty("expired").GetBoolean());

        var arabic = await GetAsync(org.Admin, "/api/permits/board", "ar");
        Assert.Equal("بدون منطقة", arabic.GetProperty("sites")[0].GetProperty("areas").EnumerateArray().Last().GetProperty("name").GetString());
    }

    [SkippableFact]
    public async Task Conflicts_name_the_other_permit_and_the_point()
    {
        Skip.IfNot(fx.Enabled);
        var org = await OrgAsync(fx, emailOn: false);
        var first = await WorkAsync(org.Admin, org.Site);
        var second = await WorkAsync(org.Admin, org.Site);
        var third = await WorkAsync(org.Admin, org.Site);
        var alone = await WorkAsync(org.Admin, org.Site);
        var p1 = await PermitAsync(fx, first, "HOT", PermitStatus.Requested, number: "PTW-00101");
        var p2 = await PermitAsync(fx, second, "ELEC", PermitStatus.Requested, number: "PTW-00102");
        var p3 = await PermitAsync(fx, third, "HGT", PermitStatus.Requested, number: "PTW-00103");
        var p4 = await PermitAsync(fx, alone, "EXC", PermitStatus.Requested, number: "PTW-00104");
        await IsolationAsync(fx, first, "BRK-1");
        var shared = await IsolationAsync(fx, second, "BRK-1");
        await IsolationAsync(fx, third, "BRK-1");
        await IsolationAsync(fx, alone, "VLV-9");

        var board = await Ok(await org.Admin.GetAsync("/api/permits/board"));
        string[] Others(Guid id) => PermitOf(board, id).GetProperty("conflicts").EnumerateArray()
            .Select(c => $"{c.GetProperty("number").GetString()} {c.GetProperty("pointCode").GetString()}").ToArray();
        Assert.Equal(["PTW-00102 BRK-1", "PTW-00103 BRK-1"], Others(p1));
        Assert.Equal(["PTW-00101 BRK-1", "PTW-00103 BRK-1"], Others(p2));
        Assert.Equal(p2, PermitOf(board, p1).GetProperty("conflicts")[0].GetProperty("permitId").GetGuid());
        Assert.Empty(Others(p4)); // a point nobody else relies on

        // A lock that came off no longer holds the point back.
        await DbAsync(fx, async db =>
        {
            var row = await db.WorkOrderIsolations.IgnoreQueryFilters().SingleAsync(i => i.Id == shared);
            row.AppliedAt = DateTimeOffset.UtcNow.AddHours(-2);
            row.RemovedAt = DateTimeOffset.UtcNow.AddHours(-1);
            return await db.SaveChangesAsync();
        });
        board = await Ok(await org.Admin.GetAsync("/api/permits/board"));
        Assert.Equal(["PTW-00103 BRK-1"], Others(p1));
        Assert.Equal(["PTW-00101 BRK-1"], Others(p3));
        Assert.Empty(Others(p2)); // its own lock is off: it relies on nothing

        // A work order deleted after its permit was never issued leaves its rows behind: it is no one's conflict.
        await Ok(await org.Admin.DeleteAsync($"/api/work-orders/{third}"));
        board = await Ok(await org.Admin.GetAsync("/api/permits/board"));
        Assert.Empty(Others(p1));
        Assert.DoesNotContain(Permits(board), p => p.GetProperty("id").GetGuid() == p3);
        Assert.Equal(3, Permits(board).Count);
    }

    [SkippableFact]
    public async Task A_site_limited_person_sees_their_sites_only()
    {
        Skip.IfNot(fx.Enabled);
        var org = await OrgAsync(fx, emailOn: false);
        var other = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second site", isActive = true })));
        var here = await WorkAsync(org.Admin, org.Site);
        var there = await WorkAsync(org.Admin, other);
        var mine = await PermitAsync(fx, here, "HOT", PermitStatus.Requested);
        var theirs = await PermitAsync(fx, there, "ELEC", PermitStatus.Requested);
        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager", [org.Site]);

        var all = await Ok(await org.Admin.GetAsync("/api/permits/board"));
        Assert.Equal(["Second site", "Site"], all.GetProperty("sites").EnumerateArray().Select(s => s.GetProperty("siteName").GetString()).ToList());
        var limited = await Ok(await manager.Client.GetAsync("/api/permits/board"));
        Assert.Equal(["Site"], limited.GetProperty("sites").EnumerateArray().Select(s => s.GetProperty("siteName").GetString()).ToList());
        Assert.Equal([mine], Permits(limited).Select(p => p.GetProperty("id").GetGuid()).ToList());
        Assert.Empty((await Ok(await manager.Client.GetAsync($"/api/permits/board?siteId={other}"))).GetProperty("sites").EnumerateArray());
        var narrowed = await Ok(await org.Admin.GetAsync($"/api/permits/board?siteId={other}"));
        Assert.Equal([theirs], Permits(narrowed).Select(p => p.GetProperty("id").GetGuid()).ToList());
    }
}
