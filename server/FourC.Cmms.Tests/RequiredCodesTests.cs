using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;
using static FourC.Cmms.Tests.Pm12;

namespace FourC.Cmms.Tests;

/// <summary>Required codes on completion (0.31.0): the old flag, the new setting, the phone, and clearing a symptom.</summary>
public class RequiredCodesTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<Guid> CodeAsync(HttpClient c, string path, string code) =>
        Id(await Ok(await c.PostAsJsonAsync(path, new { code, name = $"{code} name", isActive = true })));

    private static async Task<Guid> WorkAsync(Loop.Org org, string type = "Corrective", Guid? assignee = null) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Fix", siteId = org.Site, priority = "High", type, assigneeIds = assignee is { } a ? new[] { a } : null })));

    private static Task<HttpResponseMessage> CompleteAsync(Loop.Org org, Guid wo, object? extra = null)
    {
        var body = new Dictionary<string, object?> { ["status"] = "Completed", ["completionNotes"] = "Done" };
        if (extra is not null) foreach (var p in extra.GetType().GetProperties()) body[p.Name] = p.GetValue(extra);
        return org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/status", body);
    }

    private Task<WorkOrder> LoadAsync(Guid id) => DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().SingleAsync(w => w.Id == id));

    [SkippableFact]
    public async Task Old_flag_means_cause_on_breakdowns()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, x => x["requireFailureCodeForBreakdowns"] = true);
        var breakdown = await WorkAsync(org, "Breakdown");
        var body = JsonDocument.Parse(await Bad(await CompleteAsync(org, breakdown))).RootElement;
        Assert.Equal("Choose a cause for breakdown work.", body.GetProperty("errors").GetProperty("failureCodeId")[0].GetString());
        await Ok(await CompleteAsync(org, await WorkAsync(org)));
    }

    [SkippableFact]
    public async Task Symptom_and_remedy_required_for_corrective()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, x => x["requiredCodes"] = new System.Text.Json.Nodes.JsonObject
        {
            ["symptom"] = true, ["cause"] = false, ["remedy"] = true, ["whenAssetWasDown"] = false,
            ["workTypes"] = new System.Text.Json.Nodes.JsonArray("Corrective"),
        });
        var wo = await WorkAsync(org);
        var errors = JsonDocument.Parse(await Bad(await CompleteAsync(org, wo))).RootElement.GetProperty("errors");
        Assert.Equal("Choose a symptom for this work.", errors.GetProperty("symptomId")[0].GetString());
        Assert.Equal("Choose a remedy for this work.", errors.GetProperty("remedyId")[0].GetString());
        Assert.False(errors.TryGetProperty("failureCodeId", out _));
        var (symptom, remedy) = (await CodeAsync(org.Admin, "/api/symptoms", "SY1"), await CodeAsync(org.Admin, "/api/remedies", "RM1"));
        await Ok(await CompleteAsync(org, wo, new { symptomId = symptom, remedyId = remedy }));
    }

    [SkippableFact]
    public async Task Saving_new_setting_keeps_old_flag_in_step()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        async Task<bool> OldFlag() => (await Ok(await org.Admin.GetAsync("/api/settings"))).GetProperty("settings").GetProperty("requireFailureCodeForBreakdowns").GetBoolean();
        Task Save(bool cause, params string[] types) => TestSettings.SetSettingsAsync(org.Admin, x => x["requiredCodes"] = new System.Text.Json.Nodes.JsonObject
        {
            ["symptom"] = false, ["cause"] = cause, ["remedy"] = false, ["whenAssetWasDown"] = false,
            ["workTypes"] = new System.Text.Json.Nodes.JsonArray(types.Select(t => (System.Text.Json.Nodes.JsonNode)t).ToArray()),
        });
        await Save(true, "Breakdown", "Breakdown");
        Assert.True(await OldFlag());
        await Save(true, "Corrective");
        Assert.False(await OldFlag());
        await Save(false, "Breakdown");
        Assert.False(await OldFlag());
        var bad = await TestSettings.TrySetSettingsAsync(org.Admin, x => x["requiredCodes"] = new System.Text.Json.Nodes.JsonObject
        {
            ["symptom"] = false, ["cause"] = true, ["remedy"] = false, ["whenAssetWasDown"] = false, ["workTypes"] = new System.Text.Json.Nodes.JsonArray(98),
        });
        Assert.Equal(400, (int)bad.StatusCode);
    }

    [SkippableFact]
    public async Task Phone_completion_follows_the_rule()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, x => x["requireFailureCodeForBreakdowns"] = true);
        var me = (await EmployeeAsync(org.Admin, $"ME{Guid.NewGuid():N}"[..8], userId: org.AdminId)).Id;
        var wo = await WorkAsync(org, "Breakdown", me);
        var answer = await ActAsync(org.Admin, "status.change", new { status = "Completed", completionNotes = "Done" }, wo);
        Assert.Equal("rejected", Status(answer));
        Assert.Contains("Choose a cause for breakdown work.", Message(answer));
    }

    [SkippableFact]
    public async Task Cleared_symptom_is_saved()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var symptom = await CodeAsync(org.Admin, "/api/symptoms", "SY1");
        var wo = await WorkAsync(org);
        await DbAsync(fx, async db =>
        {
            (await db.WorkOrders.IgnoreQueryFilters().SingleAsync(x => x.Id == wo)).SymptomId = symptom;
            return await db.SaveChangesAsync();
        });
        await Ok(await CompleteAsync(org, wo, new { clearSymptom = true, symptomId = symptom }));
        Assert.Null((await LoadAsync(wo)).SymptomId);
    }
}
