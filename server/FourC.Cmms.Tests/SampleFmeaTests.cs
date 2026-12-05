using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.39.0 Task 14: the sample organization carries an FMEA, so a demo shows failure modes, the report and the PM review.</summary>
public class SampleFmeaTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly string[] SampleTemplates = ["PM-AHU-M", "PM-COMP-Q", "PM-GEN-M", "PM-PUMP-Q", "PM-FIRE-M", "PM-LINE-M"];

    /// <summary>The category the sample FMEA is for: the one of the pump template's PMs' assets, else MECH (the sample's PMs may or may not include a pump).</summary>
    private async Task<Guid> ChosenCategoryAsync(Guid tenant) => await DbAsync(fx, async db =>
    {
        var ids = await db.PmSchedules.IgnoreQueryFilters().Where(s => s.TenantId == tenant && s.PmTask!.Code == "PM-PUMP-Q" && s.Asset!.CategoryId != null)
            .Select(s => s.Asset!.CategoryId!.Value).ToListAsync();
        if (ids.Count > 0) return ids.GroupBy(x => x).OrderByDescending(g => g.Count()).First().Key;
        return (await db.AssetCategories.IgnoreQueryFilters().SingleAsync(c => c.TenantId == tenant && c.Code == "MECH")).Id;
    });

    [SkippableFact]
    public async Task Sample_data_gives_the_fmea_something_to_show()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));
        var category = await ChosenCategoryAsync(o.Tenant);

        var rows = (await Ok(await o.Admin.GetAsync($"/api/failure-modes?categoryId={category}"))).GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(5, rows.Count);
        Assert.Equal("Bearing seizure", rows[0].GetProperty("name").GetString());
        Assert.Equal(200, rows[0].GetProperty("rpn").GetInt32());
        Assert.Equal("High", rows[0].GetProperty("band").GetString());
        Assert.Equal(["Bearing seizure", "Seal leak", "Impeller wear", "Motor overheating", "Coupling misalignment"], rows.Select(r => r.GetProperty("name").GetString()).ToList());
        Assert.Equal([200, 144, 120, 108, 80], rows.Select(r => r.GetProperty("rpn").GetInt32()).ToList());
        var motor = rows.Single(r => r.GetProperty("name").GetString() == "Motor overheating");
        Assert.True(motor.GetProperty("severe").GetBoolean());
        Assert.Equal(1, rows.Count(r => r.GetProperty("severe").GetBoolean()));

        await DbAsync(fx, async db =>
        {
            var modes = await db.FailureModes.IgnoreQueryFilters().Include(m => m.Tasks).Where(m => m.TenantId == o.Tenant).OrderBy(m => m.Sequence).ToListAsync();
            Assert.Equal([1, 2, 3, 4, 5], modes.Select(m => m.Sequence).ToList());
            Assert.All(modes, m => Assert.Equal(FailureModeSource.Manual, m.Source));
            Assert.Equal([1, 2], modes[0].Tasks.OrderBy(t => t.Sequence).Select(t => t.Sequence).ToList());
            Assert.Equal(3, FmeaSteps.Read(modes[0].Tasks.OrderBy(t => t.Sequence).First().StepsJson).Count);

            // Cause codes by code where the organization has them.
            var codes = await db.FailureModeCodes.IgnoreQueryFilters().Where(c => c.TenantId == o.Tenant).Join(db.FailureCodes.IgnoreQueryFilters(), c => c.FailureCodeId, f => f.Id,
                (c, f) => new { c.FailureModeId, f.Code }).ToListAsync();
            Assert.Equal(["LUBE", "WEAR"], codes.Where(c => c.FailureModeId == modes[0].Id).Select(c => c.Code).Order().ToList());
            Assert.Equal(["BLOCK", "WEAR"], codes.Where(c => c.FailureModeId == modes[2].Id).Select(c => c.Code).Order().ToList());

            // One task has a template: the sample's own pump template; the sample FMEA made no template and no PM.
            var linked = modes.SelectMany(m => m.Tasks).Where(t => t.PmTaskId != null).ToList();
            var task = Assert.Single(linked);
            Assert.Equal("Grease the bearings and check their temperature", task.Description);
            Assert.Equal("PM-PUMP-Q", (await db.PmTasks.IgnoreQueryFilters().FirstAsync(t => t.Id == task.PmTaskId)).Code);
            var templates = await db.PmTasks.IgnoreQueryFilters().Where(t => t.TenantId == o.Tenant).Select(t => t.Code).ToListAsync();
            Assert.Equal(SampleTemplates.Order().ToList(), templates.Order().ToList());
            return 0;
        });

        await Ok(await o.Admin.GetAsync("/api/pm-review"));
    }

    [SkippableFact]
    public async Task Loading_twice_adds_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));
        Assert.Equal(5, await DbAsync(fx, db => db.FailureModes.IgnoreQueryFilters().CountAsync(m => m.TenantId == o.Tenant)));
    }

    [SkippableFact]
    public async Task Without_the_pump_template_a_new_template_is_made_and_no_pm()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(o.Tenant));
        Assert.NotNull(await db.AssetCategories.SingleAsync(c => c.Code == "MECH")); // a new organization starts with the default categories

        Assert.Equal(5, await SampleFmea.SeedAsync(db));
        Assert.Equal(0, await SampleFmea.SeedAsync(db));

        var template = await db.PmTasks.Include(t => t.Steps).SingleAsync(t => t.Code == "MECH-11");
        Assert.Equal("Grease the bearings and check their temperature", template.Name);
        Assert.Equal(["Grease drive-end bearing", "Grease non-drive-end bearing", "Bearing temperature"], template.Steps.OrderBy(s => s.Sequence).Select(s => s.Description).ToList());
        Assert.Equal("°C", template.Steps.Single(s => s.Type == FourC.Cmms.Core.Pm.StepType.Number).Unit);
        Assert.Equal(template.Id, (await db.FailureModeTasks.SingleAsync(t => t.PmTaskId != null && db.FailureModes.Any(m => m.Id == t.FailureModeId))).PmTaskId); // tasks have no tenant of their own
        Assert.Equal(0, await db.PmSchedules.CountAsync());
        Assert.Equal(7, await db.FailureModeCodes.CountAsync()); // the default cause codes: LUBE, WEAR, LEAK, WEAR, BLOCK, ELEC, MISU
    }
}
