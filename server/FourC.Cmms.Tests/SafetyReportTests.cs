using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Safety;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.BilingualEditTests;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.SafetyRig;

namespace FourC.Cmms.Tests;

/// <summary>0.40.0 Task 10: the "Permit register" and the "Lock-out log" (spec §1 Reports).</summary>
public class SafetyReportTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static string Range => $"from={Iso(Today.AddDays(-3))}&to={Iso(Today.AddDays(1))}";

    private static async Task<Guid> WorkAsync(HttpClient admin, Guid site) =>
        Id(await Ok(await admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Weld the rail", siteId = site, priority = "Medium", type = "Corrective", assigneeIds = Array.Empty<Guid>(),
        })));

    private static Dictionary<string, JsonElement> Cells(JsonElement row) => row.EnumerateObject().ToDictionary(c => c.Name, c => c.Value);

    private static JsonElement RowOf(JsonElement report, string first) =>
        report.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty(report.GetProperty("columns")[0].GetProperty("key").GetString()!).GetString() == first);

    private static int Summary(JsonElement report, string label) =>
        report.GetProperty("summary").EnumerateArray().Single(k => k.GetProperty("label").GetString() == label).GetProperty("value").GetInt32();

    private static Task SetAsync(ApiFixture fx, Guid permit, Action<Permit> change) =>
        DbAsync(fx, async db =>
        {
            var p = await db.Permits.IgnoreQueryFilters().SingleAsync(x => x.Id == permit);
            change(p);
            return await db.SaveChangesAsync();
        });

    /// <summary>The offset the organization's zone has at <paramref name="at"/>, read back from a time the report returned.</summary>
    private static void InZone(JsonElement cell, TimeZoneInfo zone)
    {
        var shown = DateTimeOffset.Parse(cell.GetString()!);
        Assert.Equal(zone.GetUtcOffset(shown), shown.Offset);
        Assert.NotEqual(TimeSpan.Zero, shown.Offset);
    }

    [SkippableFact]
    public async Task The_register_and_log()
    {
        Skip.IfNot(fx.Enabled);
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = "Africa/Cairo");
        var cairo = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        var now = DateTimeOffset.UtcNow;
        var wo1 = await WorkAsync(org.Admin, org.Site);
        var wo2 = await WorkAsync(org.Admin, org.Site);
        var wo3 = await WorkAsync(org.Admin, org.Site);
        var other = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second site", isActive = true })));
        var wo4 = await WorkAsync(org.Admin, other);

        // Six permits asked for this week, and one asked for long ago.
        var pa = await PermitAsync(fx, wo1, "HOT", PermitStatus.Issued, now.AddHours(-3), now.AddHours(5), "PTW-00201");
        var pb = await PermitAsync(fx, wo2, "ELEC", PermitStatus.Closed, now.AddHours(-5), now.AddHours(3), "PTW-00202");
        var pc = await PermitAsync(fx, wo3, "HGT", PermitStatus.Requested, number: "PTW-00203");
        await PermitAsync(fx, wo3, "EXC", PermitStatus.Cancelled, number: "PTW-00204");
        var pe = await PermitAsync(fx, wo4, "HOT", PermitStatus.Issued, now.AddHours(-1), now.AddHours(2), "PTW-00205");
        await PermitAsync(fx, wo4, "ELEC", PermitStatus.Requested, number: "PTW-00206");
        var old = await PermitAsync(fx, wo1, "CSE", PermitStatus.Closed, now.AddDays(-40), now.AddDays(-39), "PTW-00207");
        await SetAsync(fx, pa, p => { p.TimesSuspended = 2; p.HolderName = "Ahmed Welder"; p.ApprovedAt = now.AddHours(-4); });
        await SetAsync(fx, pb, p => { p.TimesSuspended = 1; p.TimesExpired = 1; p.ClosedAt = now.AddHours(-2); p.ClosedByName = "Sara Issuer"; });
        await SetAsync(fx, old, p => p.RequestedAt = now.AddDays(-40));

        var register = await Ok(await org.Admin.GetAsync($"/api/reports/permit-register?{Range}"));
        Assert.Equal("permit-register", register.GetProperty("key").GetString());
        Assert.Equal(["number", "type", "status", "workOrder", "site", "area", "asset", "holder", "company", "requested", "approved", "issuedBy", "issuedAt", "validTo",
            "timesSuspended", "closedBy", "closedAt", "hours"], register.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString()).ToList());
        Assert.Equal(6, register.GetProperty("rows").GetArrayLength()); // the permit asked for 40 days ago is outside the range
        var a = Cells(RowOf(register, "PTW-00201"));
        Assert.Equal(("Hot work", "Issued", "Site", "Ahmed Welder"), (a["type"].GetString(), a["status"].GetString(), a["site"].GetString(), a["holder"].GetString()));
        Assert.StartsWith("Hot work", a["type"].GetString());
        Assert.Equal("No area", a["area"].GetString());
        Assert.Equal("No asset", a["asset"].GetString());
        Assert.Equal(2, a["timesSuspended"].GetInt32());
        Assert.Equal(3.0m, a["hours"].GetDecimal()); // first issued three hours ago, still open
        foreach (var time in new[] { "requested", "approved", "issuedAt", "validTo" }) InZone(a[time], cairo);
        Assert.Equal(JsonValueKind.Null, a["closedAt"].ValueKind);
        var b = Cells(RowOf(register, "PTW-00202"));
        Assert.Equal(("Closed", "Sara Issuer"), (b["status"].GetString(), b["closedBy"].GetString()));
        Assert.Equal(3.0m, b["hours"].GetDecimal()); // issued five hours ago, closed two hours ago
        InZone(b["closedAt"], cairo);
        Assert.Equal(JsonValueKind.Null, Cells(RowOf(register, "PTW-00203"))["hours"].ValueKind); // never issued
        Assert.Equal("Second site", Cells(RowOf(register, "PTW-00205"))["site"].GetString());
        Assert.Equal((3, 2, 1, 4), (Summary(register, "Issued"), Summary(register, "Suspended at least once"), Summary(register, "Expired"), Summary(register, "Live now")));

        var narrowed = await Ok(await org.Admin.GetAsync($"/api/reports/permit-register?{Range}&siteId={other}"));
        Assert.Equal(["PTW-00205", "PTW-00206"], narrowed.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("number").GetString()).ToList());
        var arabic = await GetAsync(org.Admin, $"/api/reports/permit-register?{Range}", "ar");
        Assert.Equal("سجل التصاريح", arabic.GetProperty("title").GetString());
        Assert.Equal("صادر", Cells(RowOf(arabic, "PTW-00201"))["status"].GetString());
        Assert.Equal("بدون منطقة", Cells(RowOf(arabic, "PTW-00201"))["area"].GetString());

        // The log: three locks put on this week; one never went on; one is long ago.
        var l1 = await IsolationAsync(fx, wo1, "BRK-1", applied: now.AddHours(-4), verified: now.AddMinutes(-230), removed: now.AddHours(-1), signedOff: now.AddMinutes(-30));
        await IsolationAsync(fx, wo1, "VLV-2", applied: now.AddHours(-2));
        await IsolationAsync(fx, wo2, "BRK-3");
        await IsolationAsync(fx, wo2, "BRK-4", applied: now.AddDays(-40), verified: now.AddDays(-40), removed: now.AddDays(-39), signedOff: now.AddDays(-39));
        await IsolationAsync(fx, wo4, "BRK-5", applied: now.AddMinutes(-90));
        await DbAsync(fx, async db =>
        {
            var row = await db.WorkOrderIsolations.IgnoreQueryFilters().SingleAsync(i => i.Id == l1);
            row.LockNumber = "L-17";
            row.EnergyType = EnergyType.Hydraulic;
            return await db.SaveChangesAsync();
        });

        var log = await Ok(await org.Admin.GetAsync($"/api/reports/lockout-log?{Range}"));
        Assert.Equal(["workOrder", "point", "energy", "lockNumber", "appliedBy", "appliedAt", "checkedBy", "checkedAt", "removedBy", "removedAt", "signedOffBy", "signedOffAt",
            "hours"], log.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString()).ToList());
        Assert.Equal(3, log.GetProperty("rows").GetArrayLength());
        var first = log.GetProperty("rows")[0]; // oldest lock first
        Assert.Equal("BRK-1 · Panel BRK-1", first.GetProperty("point").GetString());
        Assert.Equal(("Hydraulic", "L-17", "Rig", "Rig"), (first.GetProperty("energy").GetString(), first.GetProperty("lockNumber").GetString(),
            first.GetProperty("appliedBy").GetString(), first.GetProperty("signedOffBy").GetString()));
        Assert.Equal(3.0m, first.GetProperty("hours").GetDecimal()); // on four hours ago, off one hour ago
        foreach (var time in new[] { "appliedAt", "checkedAt", "removedAt", "signedOffAt" }) InZone(first.GetProperty(time), cairo);
        var still = log.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("point").GetString()!.StartsWith("VLV-2"));
        Assert.Equal(2.0m, still.GetProperty("hours").GetDecimal()); // still on
        Assert.Equal(JsonValueKind.Null, still.GetProperty("removedAt").ValueKind);
        Assert.Equal((3, 2, 1), (Summary(log, "Locks applied"), Summary(log, "Still on"), Summary(log, "Signed off")));
        var narrowedLog = await Ok(await org.Admin.GetAsync($"/api/reports/lockout-log?{Range}&siteId={other}"));
        Assert.Single(narrowedLog.GetProperty("rows").EnumerateArray());
        var arabicLog = await GetAsync(org.Admin, $"/api/reports/lockout-log?{Range}", "ar");
        Assert.Equal("سجل أقفال العزل", arabicLog.GetProperty("title").GetString());
        Assert.Equal("هيدروليكية", arabicLog.GetProperty("rows")[0].GetProperty("energy").GetString());
    }

    [SkippableFact]
    public async Task A_deleted_work_order_leaves_nothing_in_either_report()
    {
        Skip.IfNot(fx.Enabled);
        var org = await OrgAsync(fx, emailOn: false);
        var now = DateTimeOffset.UtcNow;
        var kept = await WorkAsync(org.Admin, org.Site);
        var gone = await WorkAsync(org.Admin, org.Site);
        await PermitAsync(fx, kept, "HOT", PermitStatus.Issued, now.AddHours(-1), now.AddHours(3), "PTW-00301");
        await PermitAsync(fx, gone, "ELEC", PermitStatus.Issued, now.AddHours(-1), now.AddHours(3), "PTW-00302");
        await IsolationAsync(fx, kept, "BRK-1", applied: now.AddHours(-1));
        await IsolationAsync(fx, gone, "BRK-2", applied: now.AddHours(-1));
        // The work order is deleted behind the API's back (the API refuses once a permit was issued or a lock applied); its rows stay.
        await DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == gone).ExecuteUpdateAsync(s => s.SetProperty(w => w.IsDeleted, true)));

        var register = await Ok(await org.Admin.GetAsync($"/api/reports/permit-register?{Range}"));
        Assert.Equal(["PTW-00301"], register.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("number").GetString()).ToList());
        Assert.Equal(1, Summary(register, "Live now"));
        var log = await Ok(await org.Admin.GetAsync($"/api/reports/lockout-log?{Range}"));
        Assert.Equal(["BRK-1 · Panel BRK-1"], log.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("point").GetString()).ToList());
        Assert.Equal(1, Summary(log, "Locks applied"));
        var board = await Ok(await org.Admin.GetAsync("/api/permits/board"));
        Assert.Equal(1, board.GetProperty("sites").EnumerateArray().SelectMany(s => s.GetProperty("areas").EnumerateArray()).SelectMany(a => a.GetProperty("permits").EnumerateArray()).Count());

        // A work order deleted through the API while nothing was issued or locked: its never-applied lock is no one's.
        var plain = await WorkAsync(org.Admin, org.Site);
        await PermitAsync(fx, plain, "HGT", PermitStatus.Requested, number: "PTW-00303");
        await IsolationAsync(fx, plain, "BRK-1");
        await Ok(await org.Admin.DeleteAsync($"/api/work-orders/{plain}"));
        register = await Ok(await org.Admin.GetAsync($"/api/reports/permit-register?{Range}"));
        Assert.DoesNotContain(register.GetProperty("rows").EnumerateArray(), r => r.GetProperty("number").GetString() == "PTW-00303");
        board = await Ok(await org.Admin.GetAsync("/api/permits/board"));
        Assert.DoesNotContain(board.GetProperty("sites").EnumerateArray().SelectMany(s => s.GetProperty("areas").EnumerateArray()).SelectMany(a => a.GetProperty("permits").EnumerateArray()),
            p => p.GetProperty("number").GetString() == "PTW-00303");
    }

    [SkippableFact]
    public async Task A_suspended_permit_stops_counting_when_it_was_suspended()
    {
        Skip.IfNot(fx.Enabled);
        var org = await OrgAsync(fx, emailOn: false);
        var now = DateTimeOffset.UtcNow;
        var wo = await WorkAsync(org.Admin, org.Site);
        var permit = await PermitAsync(fx, wo, "HOT", PermitStatus.Suspended, now.AddHours(-5), now.AddHours(3), "PTW-00401");
        await SetAsync(fx, permit, p => { p.SuspendedAt = now.AddHours(-3); p.TimesSuspended = 1; });

        var register = await Ok(await org.Admin.GetAsync($"/api/reports/permit-register?{Range}"));
        Assert.Equal(2.0m, Cells(RowOf(register, "PTW-00401"))["hours"].GetDecimal()); // issued five hours ago, suspended three hours ago
    }
}
