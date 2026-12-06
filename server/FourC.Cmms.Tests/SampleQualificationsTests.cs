using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.41.0 Task 17: the sample organization carries a small qualification catalogue, three electricians in three states, an electrical crew,
/// a PM that adds the team, and an insulation tester with one returned and one overdue checkout, so the new screens have something to show.
/// </summary>
public class SampleQualificationsTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<JsonElement> StateOfAsync(HttpClient c, Guid employee, Guid qualification)
    {
        var rows = (await Ok(await c.GetAsync($"/api/employees/{employee}/qualifications"))).EnumerateArray().Where(r => r.GetProperty("qualificationId").GetGuid() == qualification).ToList();
        return Assert.Single(rows).GetProperty("state");
    }

    [SkippableFact]
    public async Task Sample_data_shows_the_card()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));

        var (elic, ended, closedJob) = await DbAsync(fx, async db =>
        {
            // The catalogue.
            var q = await db.Qualifications.IgnoreQueryFilters().Where(x => x.TenantId == o.Tenant).OrderBy(x => x.Code).ToListAsync();
            Assert.Equal(["CSE-T", "ELIC", "FA", "FORK"], q.Select(x => x.Code).ToList());
            var byCode = q.ToDictionary(x => x.Code);
            Assert.Equal(("Electrical licence", "رخصة كهربائية", QualificationKindOf("Licence"), 36), (byCode["ELIC"].Name, byCode["ELIC"].NameAr, byCode["ELIC"].Kind, byCode["ELIC"].ValidityMonths));
            Assert.Equal(("Forklift licence", "رخصة رافعة شوكية", QualificationKindOf("Licence"), null), (byCode["FORK"].Name, byCode["FORK"].NameAr, byCode["FORK"].Kind, byCode["FORK"].ValidityMonths));
            Assert.Equal(("Confined space training", "تدريب الأماكن المحصورة", QualificationKindOf("Training"), 24), (byCode["CSE-T"].Name, byCode["CSE-T"].NameAr, byCode["CSE-T"].Kind, byCode["CSE-T"].ValidityMonths));
            Assert.Equal(("First aid certificate", "شهادة الإسعافات الأولية", QualificationKindOf("Certificate"), 24), (byCode["FA"].Name, byCode["FA"].NameAr, byCode["FA"].Kind, byCode["FA"].ValidityMonths));

            // The permit types that need them.
            var types = await db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == o.Tenant && (t.Code == "ELEC" || t.Code == "CSE")).ToDictionaryAsync(t => t.Code);
            Assert.Equal([byCode["ELIC"].Id], types["ELEC"].QualificationIds);
            Assert.Equal([byCode["CSE-T"].Id], types["CSE"].QualificationIds);

            // Three electricians, three states.
            var records = await db.EmployeeQualifications.IgnoreQueryFilters().Where(r => r.TenantId == o.Tenant).ToListAsync();
            Assert.Equal(3, records.Count);
            Assert.All(records, r => Assert.Equal(byCode["ELIC"].Id, r.QualificationId));
            Assert.Equal(3, records.Select(r => r.EmployeeId).Distinct().Count());

            // The crew type, the team and its lead.
            var crew = await db.CrewTypes.IgnoreQueryFilters().SingleAsync(c => c.TenantId == o.Tenant);
            Assert.Equal(("Electrical crew", "طاقم كهربائي"), (crew.Name, crew.NameAr));
            Assert.Equal([byCode["ELIC"].Id], crew.QualificationIds);
            var team = await db.Teams.IgnoreQueryFilters().SingleAsync(t => t.TenantId == o.Tenant && t.CrewTypeId == crew.Id);
            Assert.NotNull(team.LeadEmployeeId);
            Assert.Contains(team.LeadEmployeeId!.Value, team.MemberIds);
            Assert.Equal(records.Select(r => r.EmployeeId).Order(), team.MemberIds.Order());

            // One PM that adds the team's members.
            var pm = await db.PmSchedules.IgnoreQueryFilters().Where(s => s.TenantId == o.Tenant && s.AddTeamMembers).ToListAsync();
            Assert.Equal(team.Id, Assert.Single(pm).TeamId);

            // The insulation tester: a tool at 15 an hour with two units in the sample store.
            var part = await db.Parts.IgnoreQueryFilters().SingleAsync(p => p.TenantId == o.Tenant && p.IsTool);
            Assert.Equal(("Insulation tester", "جهاز قياس العزل", true, 15m), (part.Name, part.NameAr, part.IsSerialTracked, part.ToolRate));
            var units = await db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == o.Tenant && a.PartId == part.Id).ToListAsync();
            Assert.Equal(2, units.Count);
            Assert.Single(units.Select(u => u.StoreId).Distinct());
            Assert.All(units, u => Assert.Equal(AssetStatus.InStorage, u.Status));
            var level = await db.StockLevels.IgnoreQueryFilters().SingleAsync(l => l.TenantId == o.Tenant && l.PartId == part.Id);
            Assert.Equal(2m, level.QuantityOnHand); // the ledger equals the units

            // One returned from a closed job with 2.5 h charged, one out and overdue.
            var checkouts = await db.ToolCheckouts.IgnoreQueryFilters().Where(c => c.TenantId == o.Tenant).ToListAsync();
            Assert.Equal(2, checkouts.Count);
            var back = checkouts.Single(c => c.ReturnedAt != null);
            Assert.Equal((2.5m, 15m), (back.Hours, back.Rate));
            var job = await db.WorkOrders.IgnoreQueryFilters().SingleAsync(w => w.Id == back.WorkOrderId);
            Assert.Equal(WorkOrderStatus.Closed, job.Status);
            var cost = await db.WorkOrderCosts.IgnoreQueryFilters().SingleAsync(c => c.ToolCheckoutId == back.Id);
            Assert.Equal((2.5m, 15m, back.ReturnedAt), (cost.Quantity, cost.UnitCost, cost.CreatedAt));
            var open = checkouts.Single(c => c.ReturnedAt == null);
            Assert.NotNull(open.EmployeeId);
            Assert.True(open.DueBackAt < DateTimeOffset.UtcNow && open.DueBackAt > DateTimeOffset.UtcNow.AddDays(-2));
            var openJob = await db.WorkOrders.IgnoreQueryFilters().SingleAsync(w => w.Id == open.WorkOrderId);
            Assert.Contains(openJob.Status, new[] { WorkOrderStatus.Open, WorkOrderStatus.InProgress });

            var ended = records.OrderBy(r => r.ExpiresOn).First().EmployeeId;
            return (byCode["ELIC"].Id, (ended, records.Single(r => r.EmployeeId == ended).ExpiresOn!.Value), back.WorkOrderId!.Value);
        });

        // States: valid, ending in 10 days, ended.
        var people = await DbAsync(fx, db => db.EmployeeQualifications.IgnoreQueryFilters().Where(r => r.TenantId == o.Tenant).Select(r => r.EmployeeId).ToListAsync());
        var states = new List<(string Status, int? Days)>();
        foreach (var p in people)
        {
            var s = await StateOfAsync(o.Admin, p, elic);
            states.Add((s.GetProperty("status").GetString()!, s.GetProperty("daysLeft").ValueKind == JsonValueKind.Number ? s.GetProperty("daysLeft").GetInt32() : null));
        }
        Assert.Equal(["Ended", "Ending", "Valid"], states.Select(s => s.Status).Order().ToList());
        Assert.Equal(10, states.Single(s => s.Status == "Ending").Days);

        // The bell: two qualifications ending or just ended, one tool overdue.
        var bell = await Ok(await o.Admin.GetAsync("/api/alerts"));
        Assert.Equal((2, 1), (bell.GetProperty("qualificationsEnding").GetInt32(), bell.GetProperty("toolsOverdue").GetInt32()));

        // The closed work order shows the charge: 2.5 h at 15.
        var work = await Ok(await o.Admin.GetAsync($"/api/work-orders/{closedJob}"));
        Assert.Equal(37.5m, work.GetProperty("totals").GetProperty("otherCost").GetDecimal());

        // The ended electrician can't be put on electrical work: the sample pump's plan needs the ELEC permit.
        var pump = await DbAsync(fx, async db =>
        {
            var elecType = await db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == o.Tenant && t.Code == "ELEC").Select(t => t.Id).SingleAsync();
            var assetId = await db.AssetSafetyItems.IgnoreQueryFilters().Where(i => i.TenantId == o.Tenant && i.PermitTypeId == elecType).Select(i => i.AssetId).FirstAsync();
            return await db.Assets.IgnoreQueryFilters().Where(a => a.Id == assetId).Select(a => new { a.Id, a.SiteId }).SingleAsync();
        });
        var refused = await o.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Check the motor", siteId = pump.SiteId, assetId = pump.Id, assigneeIds = new[] { ended.ended }, priority = "Medium", type = "Corrective",
        });
        var errors = JsonDocument.Parse(await Bad(refused)).RootElement.GetProperty("errors").GetProperty("assigneeIds").EnumerateArray().Select(m => m.GetString()!).ToList();
        var name = await DbAsync(fx, db => db.Employees.IgnoreQueryFilters().Where(e => e.Id == ended.ended).Select(e => e.FullName).SingleAsync());
        var date = ended.Item2.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        Assert.Equal($"{name} can't be put on this job. Electrical work needs a valid Electrical licence: ended on {date}.", Assert.Single(errors));
    }

    private static FourC.Cmms.Core.People.QualificationKind QualificationKindOf(string name) => Enum.Parse<FourC.Cmms.Core.People.QualificationKind>(name);

    [SkippableFact]
    public async Task Loading_twice_adds_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));
        async Task<int[]> CountsAsync() => await DbAsync(fx, async db => new[]
        {
            await db.Qualifications.IgnoreQueryFilters().CountAsync(x => x.TenantId == o.Tenant),
            await db.EmployeeQualifications.IgnoreQueryFilters().CountAsync(x => x.TenantId == o.Tenant),
            await db.CrewTypes.IgnoreQueryFilters().CountAsync(x => x.TenantId == o.Tenant),
            await db.Teams.IgnoreQueryFilters().CountAsync(x => x.TenantId == o.Tenant),
            await db.Employees.IgnoreQueryFilters().CountAsync(x => x.TenantId == o.Tenant),
            await db.Parts.IgnoreQueryFilters().CountAsync(x => x.TenantId == o.Tenant),
            await db.Assets.IgnoreQueryFilters().CountAsync(x => x.TenantId == o.Tenant),
            await db.StockTransactions.IgnoreQueryFilters().CountAsync(x => x.TenantId == o.Tenant),
            await db.ToolCheckouts.IgnoreQueryFilters().CountAsync(x => x.TenantId == o.Tenant),
            await db.WorkOrderCosts.IgnoreQueryFilters().CountAsync(x => x.TenantId == o.Tenant),
        });
        var first = await CountsAsync();
        Assert.Equal(4, first[0]);
        Assert.Equal(3, first[1]);
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));
        Assert.Equal(first, await CountsAsync());

        // The sample's qualifications deleted: a third load still makes nothing (no second crew type, team or tool over the live ones).
        await DbAsync(fx, db => db.Qualifications.IgnoreQueryFilters().Where(x => x.TenantId == o.Tenant).ExecuteUpdateAsync(x => x.SetProperty(q => q.IsDeleted, true)));
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));
        Assert.Equal(first, await CountsAsync());
    }

    /// <summary>The sample charge reads as a real tool return writes it: "Tool: {part} ({unit's asset number})", with the asset number as reference.</summary>
    [SkippableFact]
    public async Task The_sample_charge_is_written_as_a_real_return()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));
        var (cost, unitNumber) = await DbAsync(fx, async db =>
        {
            var back = await db.ToolCheckouts.IgnoreQueryFilters().SingleAsync(c => c.TenantId == o.Tenant && c.ReturnedAt != null);
            var charge = await db.WorkOrderCosts.IgnoreQueryFilters().SingleAsync(c => c.ToolCheckoutId == back.Id);
            return (charge, await db.Assets.IgnoreQueryFilters().Where(a => a.Id == back.UnitId).Select(a => a.AssetNumber).SingleAsync());
        });
        Assert.Equal(($"Tool: Insulation tester ({unitNumber})", unitNumber), (cost.Description, cost.Reference));
    }
}
