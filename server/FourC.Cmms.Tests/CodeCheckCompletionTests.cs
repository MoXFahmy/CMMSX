using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;

namespace FourC.Cmms.Tests;

/// <summary>0.31.0: the code check at completion (web, phone, edits), its switch, and the catch-all tick on the code lists.</summary>
public class CodeCheckCompletionTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<Guid> CodeAsync(HttpClient c, string path, string code, bool catchAll = false) =>
        Id(await Ok(await c.PostAsJsonAsync(path, new { code, name = code, isActive = true, isCatchAll = catchAll })));

    private static async Task<Guid> WorkAsync(HttpClient c, Guid site, string type, Guid? location = null, Guid? asset = null, Guid[]? assignees = null) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/work-orders", new { title = "Job", siteId = site, locationId = location, assetId = asset, priority = "High", type, assigneeIds = assignees })));

    private static async Task CompleteAsync(HttpClient c, Guid wo, Guid? cause = null) =>
        await Ok(await c.PostAsJsonAsync($"/api/work-orders/{wo}/status", new { status = "Completed", completionNotes = "Reset and tested", failureCodeId = cause }));

    private static async Task ReopenAsync(HttpClient c, Guid wo) =>
        await Ok(await c.PostAsJsonAsync($"/api/work-orders/{wo}/status", new { status = "InProgress" }));

    private Task<List<WorkOrderCodeCheck>> ChecksAsync(Guid wo) =>
        DbAsync(fx, db => db.WorkOrderCodeChecks.IgnoreQueryFilters().AsNoTracking().Where(x => x.WorkOrderId == wo).ToListAsync());

    private async Task<WorkOrderCodeCheck> OneAsync(Guid wo) => Assert.Single(await ChecksAsync(wo));

    [SkippableFact]
    public async Task Breakdown_without_cause_is_flagged()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await WorkAsync(org.Admin, org.Site, "Breakdown");
        await CompleteAsync(org.Admin, wo);

        var row = await OneAsync(wo);
        Assert.Equal((org.Tenant, CodeCheckStatus.Flagged, CodeCheckSource.Completion), (row.TenantId, row.Status, row.Source));
        Assert.Equal([CodeCheckReason.Missing], row.Reasons);
        Assert.Null(row.CauseId);
        Assert.True(row.FlaggedAt > DateTimeOffset.UtcNow.AddMinutes(-5));
    }

    [SkippableFact]
    public async Task Clean_completion_writes_no_row()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var cause = await CodeAsync(org.Admin, "/api/failure-codes", "BRG");
        var breakdown = await WorkAsync(org.Admin, org.Site, "Breakdown");
        await CompleteAsync(org.Admin, breakdown, cause);
        var other = await CodeAsync(org.Admin, "/api/failure-codes", "OTH", catchAll: true);
        var preventive = await WorkAsync(org.Admin, org.Site, "Preventive");
        await CompleteAsync(org.Admin, preventive, other);
        Assert.Empty(await ChecksAsync(breakdown));
        Assert.Empty(await ChecksAsync(preventive)); // not checked work: a catch-all cause, but no flag
    }

    [SkippableFact]
    public async Task Phone_completion_is_checked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var me = (await EmployeeAsync(org.Admin, $"ME{Guid.NewGuid():N}"[..8], userId: org.AdminId)).Id;
        var wo = await WorkAsync(org.Admin, org.Site, "Breakdown", assignees: [me]);
        Assert.Equal("done", Status(await ActAsync(org.Admin, "status.change", new { status = "Completed", completionNotes = "Done" }, wo)));

        var row = await OneAsync(wo);
        Assert.Equal((CodeCheckStatus.Flagged, CodeCheckSource.Completion), (row.Status, row.Source));
        Assert.Equal([CodeCheckReason.Missing], row.Reasons);
    }

    [SkippableFact]
    public async Task Flags_ignore_the_completers_limits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        async Task<Guid> BuildingAsync(string code) => Id(await Ok(await org.Admin.PostAsJsonAsync("/api/locations",
            new { siteId = org.Site, parentId = (Guid?)null, code, name = code, type = "Building", criticality = "Medium", isActive = true })));
        var (b1, b2) = (await BuildingAsync("B1"), await BuildingAsync("B2"));
        var category = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/asset-categories", new { code = "PMP", name = "Pumps", isActive = true })));
        async Task<Guid> PumpAsync(string name, Guid location) => Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new
        {
            name, siteId = org.Site, locationId = location, categoryId = category, manufacturer = "Grundfos", model = "CR5", status = "Active", criticality = "High", warrantyType = "None",
        })));
        var (mine, theirs) = (await PumpAsync("Pump in B1", b1), await PumpAsync("Pump in B2", b2));
        var s1 = await CodeAsync(org.Admin, "/api/symptoms", "LEAK");
        var (usual, chosen) = (await CodeAsync(org.Admin, "/api/failure-codes", "SEAL"), await CodeAsync(org.Admin, "/api/failure-codes", "IMP"));
        var r1 = await CodeAsync(org.Admin, "/api/remedies", "RPL");

        // Ten finished jobs on the same model at the same site, all in the other building: outside the completer's branch.
        var history = await DbAsync(fx, async db =>
        {
            var ids = new List<Guid>();
            for (var n = 0; n < 10; n++)
            {
                var w = new WorkOrder
                {
                    TenantId = org.Tenant, Number = $"H-{Guid.NewGuid():N}"[..20], Title = "Past leak", SiteId = org.Site, LocationId = b2, AssetId = theirs, Type = WorkType.Corrective,
                    Status = WorkOrderStatus.Completed, CompletedAt = DateTimeOffset.UtcNow.AddDays(-20 - n), SymptomId = s1, FailureCodeId = usual, RemedyId = r1,
                };
                db.WorkOrders.Add(w);
                ids.Add(w.Id);
            }
            await db.SaveChangesAsync();
            return ids;
        });

        var (limited, _) = await SiteAccessTests.UserAsync(fx, org.Admin, "Maintenance Manager", locationIds: [b1]);
        Assert.Equal(HttpStatusCode.NotFound, (await limited.GetAsync($"/api/work-orders/{history[0]}")).StatusCode); // the history is out of their sight
        var wo = await WorkAsync(org.Admin, org.Site, "Corrective", b1, mine);
        var codes = new { status = "Completed", completionNotes = "Changed the impeller", symptomId = s1, failureCodeId = chosen, remedyId = r1 };

        await Ok(await limited.PostAsJsonAsync($"/api/work-orders/{wo}/status", codes));
        var byLimited = await OneAsync(wo);
        await ReopenAsync(org.Admin, wo);
        await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/status", codes));
        var byAdmin = await OneAsync(wo);

        Assert.Equal([CodeCheckReason.UnusualPair, CodeCheckReason.PassedOver], byAdmin.Reasons);
        Assert.Equal(byAdmin.Reasons, byLimited.Reasons);
        Assert.Equal(usual, byAdmin.SuggestedCauseId);
        Assert.Equal((byAdmin.SuggestedSymptomId, byAdmin.SuggestedCauseId, byAdmin.SuggestedRemedyId),
            (byLimited.SuggestedSymptomId, byLimited.SuggestedCauseId, byLimited.SuggestedRemedyId));
        Assert.Equal((byAdmin.SuggestedSymptomConfidence, byAdmin.SuggestedCauseConfidence, byAdmin.SuggestedRemedyConfidence),
            (byLimited.SuggestedSymptomConfidence, byLimited.SuggestedCauseConfidence, byLimited.SuggestedRemedyConfidence));
    }

    [SkippableFact]
    public async Task Recompleting_follows_the_final_codes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var bearing = await CodeAsync(org.Admin, "/api/failure-codes", "BRG");
        var other = await CodeAsync(org.Admin, "/api/failure-codes", "OTH", catchAll: true);
        var unknown = await CodeAsync(org.Admin, "/api/failure-codes", "ZUNK", catchAll: true);
        var wo = await WorkAsync(org.Admin, org.Site, "Breakdown");

        await CompleteAsync(org.Admin, wo);
        Assert.Equal(CodeCheckStatus.Flagged, (await OneAsync(wo)).Status);

        // Fixed on recompletion: the flag is cleared.
        await ReopenAsync(org.Admin, wo);
        await CompleteAsync(org.Admin, wo, bearing);
        Assert.Equal(CodeCheckStatus.Cleared, (await OneAsync(wo)).Status);

        // A catch-all cause flags it again (the same row), and a supervisor confirms it.
        await ReopenAsync(org.Admin, wo);
        await CompleteAsync(org.Admin, wo, other);
        var flagged = await OneAsync(wo);
        Assert.Equal((CodeCheckStatus.Flagged, other), (flagged.Status, flagged.CauseId!.Value));
        Assert.Equal([CodeCheckReason.CatchAll], flagged.Reasons);
        var reviewedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await DbAsync(fx, async db =>
        {
            var row = await db.WorkOrderCodeChecks.IgnoreQueryFilters().SingleAsync(x => x.WorkOrderId == wo);
            (row.Status, row.ReviewedAt, row.ReviewedById, row.ReviewedByName) = (CodeCheckStatus.Confirmed, reviewedAt, org.AdminId, "Admin");
            return await db.SaveChangesAsync();
        });

        // Recompleted with the same codes: the review stands, though a rule still fires.
        await ReopenAsync(org.Admin, wo);
        await CompleteAsync(org.Admin, wo);
        var kept = await OneAsync(wo);
        Assert.Equal((CodeCheckStatus.Confirmed, other), (kept.Status, kept.CauseId!.Value));
        Assert.NotNull(kept.ReviewedAt);

        // Recompleted with other codes that fire a rule: flagged again, the review gone.
        await ReopenAsync(org.Admin, wo);
        await CompleteAsync(org.Admin, wo, unknown);
        var again = await OneAsync(wo);
        Assert.Equal((CodeCheckStatus.Flagged, unknown), (again.Status, again.CauseId!.Value));
        Assert.Equal([CodeCheckReason.CatchAll], again.Reasons);
        Assert.Null(again.ReviewedAt);
        Assert.Null(again.ReviewedById);
    }

    [SkippableFact]
    public async Task Switch_off_writes_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        Assert.True(JsonDocument.Parse(await org.Admin.GetStringAsync("/api/settings")).RootElement.GetProperty("settings").GetProperty("codeCheckEnabled").GetBoolean());
        await TestSettings.SetSettingsAsync(org.Admin, s => s["codeCheckEnabled"] = false);
        var wo = await WorkAsync(org.Admin, org.Site, "Breakdown");
        await CompleteAsync(org.Admin, wo);
        Assert.Empty(await ChecksAsync(wo));
    }

    [SkippableFact]
    public async Task Editing_codes_on_completed_work_rechecks()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var cause = await CodeAsync(org.Admin, "/api/failure-codes", "BRG");
        var symptom = await CodeAsync(org.Admin, "/api/symptoms", "NOISE");
        var wo = await WorkAsync(org.Admin, org.Site, "Breakdown");
        await CompleteAsync(org.Admin, wo, cause);
        Assert.Empty(await ChecksAsync(wo));

        Task<HttpResponseMessage> EditAsync(Guid? symptomId) => org.Admin.PutAsJsonAsync($"/api/work-orders/{wo}",
            new { title = "Job", siteId = org.Site, priority = "High", type = "Breakdown", symptomId, managesSymptom = true });

        // A symptom added afterwards, with no remedy, on a breakdown: missing.
        await Ok(await EditAsync(symptom));
        var row = await OneAsync(wo);
        Assert.Equal((CodeCheckStatus.Flagged, symptom), (row.Status, row.SymptomId!.Value));
        Assert.Equal([CodeCheckReason.Missing], row.Reasons);

        // Taken off again: cleared.
        await Ok(await EditAsync(null));
        Assert.Equal(CodeCheckStatus.Cleared, (await OneAsync(wo)).Status);
    }

    [SkippableFact]
    public async Task Catch_all_tick_round_trips()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        foreach (var path in new[] { "/api/failure-codes", "/api/symptoms", "/api/remedies" })
        {
            async Task<bool> TickAsync(Guid id) => (await Ok(await org.Admin.GetAsync(path))).EnumerateArray()
                .Single(x => x.GetProperty("id").GetGuid() == id).GetProperty("isCatchAll").GetBoolean();

            var plain = Id(await Ok(await org.Admin.PostAsJsonAsync(path, new { code = "PLN", name = "Plain", isActive = true })));
            Assert.False(await TickAsync(plain));

            var other = await CodeAsync(org.Admin, path, "OTH", catchAll: true);
            Assert.True(await TickAsync(other));
            await Ok(await org.Admin.PutAsJsonAsync($"{path}/{other}", new { code = "OTH", name = "Other (renamed)", isActive = true })); // left out: kept
            Assert.True(await TickAsync(other));
            await Ok(await org.Admin.PutAsJsonAsync($"{path}/{other}", new { code = "OTH", name = "Other", isActive = true, isCatchAll = false }));
            Assert.False(await TickAsync(other));
        }
    }
}
