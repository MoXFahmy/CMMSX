using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.31.0: a supervisor confirms or corrects the codes of finished work, and finds flagged work in the list.</summary>
public class CodeCheckReviewTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<Guid> CodeAsync(HttpClient c, string path, string code, bool active = true) =>
        Id(await Ok(await c.PostAsJsonAsync(path, new { code, name = code, isActive = active })));

    private static async Task<Guid> BreakdownAsync(HttpClient c, Guid site, Guid? cause = null, bool complete = true)
    {
        var wo = Id(await Ok(await c.PostAsJsonAsync("/api/work-orders", new { title = "Job", siteId = site, priority = "High", type = "Breakdown" })));
        if (complete) await Ok(await c.PostAsJsonAsync($"/api/work-orders/{wo}/status", new { status = "Completed", completionNotes = "Reset and tested", failureCodeId = cause }));
        return wo;
    }

    private static Task<HttpResponseMessage> CodesAsync(HttpClient c, Guid wo, Guid? symptom = null, Guid? cause = null, Guid? remedy = null) =>
        c.PutAsJsonAsync($"/api/work-orders/{wo}/codes", new { symptomId = symptom, causeId = cause, remedyId = remedy });

    private static async Task<JsonElement> DetailAsync(HttpClient c, Guid wo) => await Ok(await c.GetAsync($"/api/work-orders/{wo}"));

    private async Task<WorkOrderCodeCheck?> RowAsync(Guid wo) =>
        await DbAsync(fx, db => db.WorkOrderCodeChecks.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.WorkOrderId == wo));

    private static async Task<List<Guid>> ListedAsync(HttpClient c, string filter) =>
        (await Ok(await c.GetAsync($"/api/work-orders?codeCheck={filter}&pageSize=200"))).GetProperty("items").EnumerateArray().Select(Id).ToList();

    [SkippableFact]
    public async Task Technician_cannot_review()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await BreakdownAsync(org.Admin, org.Site);
        var tech = await UserAsync(fx, org.Admin, "Technician");
        Assert.Equal(HttpStatusCode.Forbidden, (await CodesAsync(tech.Client, wo)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.PostAsync($"/api/work-orders/{wo}/code-check/confirm", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.PostAsJsonAsync("/api/work-orders/code-check/confirm", new { ids = new[] { wo } })).StatusCode);
    }

    [SkippableFact]
    public async Task Only_completed_or_closed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var open = await BreakdownAsync(org.Admin, org.Site, complete: false);
        var r = await CodesAsync(org.Admin, open);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains("Only completed or closed work can have its codes corrected here.", await r.Content.ReadAsStringAsync());
    }

    [SkippableFact]
    public async Task Correction_changes_only_codes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await BreakdownAsync(org.Admin, org.Site);
        var cause = await CodeAsync(org.Admin, "/api/failure-codes", "BRG");
        var before = await DetailAsync(org.Admin, wo);

        var after = await Ok(await CodesAsync(org.Admin, wo, cause: cause));
        Assert.Equal(cause, after.GetProperty("causeId").GetGuid());
        var now = await DetailAsync(org.Admin, wo);
        Assert.Equal(cause, now.GetProperty("failureCodeId").GetGuid());
        foreach (var field in new[] { "status", "completedAt", "closedAt", "completionNotes", "causeNotes", "title", "priority" })
            Assert.Equal(before.GetProperty(field).ToString(), now.GetProperty(field).ToString());
        Assert.Equal(before.GetProperty("totals").ToString(), now.GetProperty("totals").ToString());
        Assert.Equal("Changed", now.GetProperty("codeCheck").GetProperty("status").GetString());
        Assert.Equal("Admin", now.GetProperty("codeCheck").GetProperty("reviewedByName").GetString());

        var logged = (await ActivityLogTests.RowsAsync(org.Admin, "entityType=WorkOrder"))
            .Where(r => r.GetProperty("entityId").GetGuid() == wo && (r.GetProperty("changes").GetString() ?? "").Contains("FailureCodeId"));
        Assert.NotEmpty(logged);
    }

    [SkippableFact]
    public async Task Closed_work_corrected_without_reopening()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await BreakdownAsync(org.Admin, org.Site);
        await Ok(await org.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/status", new { status = "Closed" }));
        var cause = await CodeAsync(org.Admin, "/api/failure-codes", "BRG");
        await Ok(await CodesAsync(org.Admin, wo, cause: cause));
        var now = await DetailAsync(org.Admin, wo);
        Assert.Equal(("Closed", cause), (now.GetProperty("status").GetString(), now.GetProperty("failureCodeId").GetGuid()));
    }

    [SkippableFact]
    public async Task Correcting_unflagged_work_creates_a_manual_row()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var cause = await CodeAsync(org.Admin, "/api/failure-codes", "BRG");
        var wo = await BreakdownAsync(org.Admin, org.Site, cause);
        Assert.Null(await RowAsync(wo));
        var symptom = await CodeAsync(org.Admin, "/api/symptoms", "NOISE");
        await Ok(await CodesAsync(org.Admin, wo, symptom, cause));
        var row = await RowAsync(wo);
        Assert.NotNull(row);
        Assert.Equal((CodeCheckStatus.Changed, CodeCheckSource.Manual, symptom, cause, (Guid?)null), (row.Status, row.Source, row.SymptomId, row.CauseId, row.RemedyId));
        Assert.NotNull(row.ReviewedAt);
        Assert.Equal(org.AdminId, row.ReviewedById);
    }

    [SkippableFact]
    public async Task Correction_rejects_other_inactive_codes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var retired = await CodeAsync(org.Admin, "/api/failure-codes", "OLD");
        var wo = await BreakdownAsync(org.Admin, org.Site, retired);
        var other = await CodeAsync(org.Admin, "/api/failure-codes", "OLD2");
        foreach (var (id, code) in new[] { (retired, "OLD"), (other, "OLD2") })
            await Ok(await org.Admin.PutAsJsonAsync($"/api/failure-codes/{id}", new { code, name = code, isActive = false }));
        // The code the work has may stay even though it is inactive; another inactive code is refused.
        await Ok(await CodesAsync(org.Admin, wo, cause: retired));
        var r = await CodesAsync(org.Admin, wo, cause: other);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.True(JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("errors").TryGetProperty("failureCodeId", out _));
        Assert.Equal(retired, (await DetailAsync(org.Admin, wo)).GetProperty("failureCodeId").GetGuid());
    }

    [SkippableFact]
    public async Task Confirm_and_bulk_confirm()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var single = await BreakdownAsync(org.Admin, org.Site);
        var a = await BreakdownAsync(org.Admin, org.Site);
        var b = await BreakdownAsync(org.Admin, org.Site);
        var cause = await CodeAsync(org.Admin, "/api/failure-codes", "BRG");
        var clean = await BreakdownAsync(org.Admin, org.Site, cause);

        var confirmed = await Ok(await org.Admin.PostAsync($"/api/work-orders/{single}/code-check/confirm", null));
        Assert.Equal("Confirmed", confirmed.GetProperty("codeCheck").GetProperty("status").GetString());
        var again = await org.Admin.PostAsync($"/api/work-orders/{single}/code-check/confirm", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("There is nothing to confirm on this work order.", await again.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await org.Admin.PostAsync($"/api/work-orders/{clean}/code-check/confirm", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PostAsync($"/api/work-orders/{Guid.NewGuid()}/code-check/confirm", null)).StatusCode);

        // Another site's work is invisible to a site-limited supervisor: skipped, not confirmed.
        var siteB = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Other site", isActive = true })));
        var theirs = await BreakdownAsync(org.Admin, siteB);
        var supervisor = await UserAsync(fx, org.Admin, "Administrator", [org.Site]);
        var missing = Guid.NewGuid();
        var result = await Ok(await supervisor.Client.PostAsJsonAsync("/api/work-orders/code-check/confirm", new { ids = new[] { a, b, single, clean, theirs, missing } }));
        Assert.Equal(2, result.GetProperty("confirmed").GetInt32());
        var skipped = result.GetProperty("skipped").EnumerateArray().Select(s => s.GetProperty("id").GetGuid()).ToHashSet();
        Assert.Equal(new HashSet<Guid> { single, clean, theirs, missing }, skipped);
        Assert.Equal(CodeCheckStatus.Confirmed, (await RowAsync(a))!.Status);
        Assert.Equal(CodeCheckStatus.Flagged, (await RowAsync(theirs))!.Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.PostAsJsonAsync("/api/work-orders/code-check/confirm", new { ids = Array.Empty<Guid>() })).StatusCode);
    }

    [SkippableFact]
    public async Task List_filter_values()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var flagged = await BreakdownAsync(org.Admin, org.Site);
        var confirmed = await BreakdownAsync(org.Admin, org.Site);
        var changed = await BreakdownAsync(org.Admin, org.Site);
        var cause = await CodeAsync(org.Admin, "/api/failure-codes", "BRG");
        var clean = await BreakdownAsync(org.Admin, org.Site, cause);
        await Ok(await org.Admin.PostAsync($"/api/work-orders/{confirmed}/code-check/confirm", null));
        await Ok(await CodesAsync(org.Admin, changed, cause: cause));

        Assert.Equal([flagged], await ListedAsync(org.Admin, "flagged"));
        Assert.Equal(new HashSet<Guid> { confirmed, changed }, (await ListedAsync(org.Admin, "reviewed")).ToHashSet());
        Assert.Equal(new HashSet<Guid> { flagged, confirmed, changed }, (await ListedAsync(org.Admin, "any")).ToHashSet());
        var item = (await Ok(await org.Admin.GetAsync("/api/work-orders?codeCheck=flagged"))).GetProperty("items")[0];
        Assert.Equal("Flagged", item.GetProperty("codeCheckStatus").GetString());
        Assert.Equal("Missing", item.GetProperty("codeCheckReasons")[0].GetString());
        Assert.DoesNotContain(clean, await ListedAsync(org.Admin, "any"));
    }

    [SkippableFact]
    public async Task Unknown_filter_value_lists_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await BreakdownAsync(org.Admin, org.Site);
        Assert.Empty(await ListedAsync(org.Admin, "nonsense"));
    }

    [SkippableFact]
    public async Task Cancelled_work_is_off_the_list_and_skipped_by_bulk_confirm()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var kept = await BreakdownAsync(org.Admin, org.Site);
        var cancelled = await BreakdownAsync(org.Admin, org.Site); // reopened and then cancelled: its Flagged row stays
        await DbAsync(fx, async db =>
        {
            (await db.WorkOrders.IgnoreQueryFilters().SingleAsync(w => w.Id == cancelled)).Status = WorkOrderStatus.Cancelled;
            return await db.SaveChangesAsync();
        });
        foreach (var value in new[] { "flagged", "any" }) Assert.Equal([kept], await ListedAsync(org.Admin, value));
        var result = await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders/code-check/confirm", new { ids = new[] { kept, cancelled } }));
        Assert.Equal(1, result.GetProperty("confirmed").GetInt32());
        Assert.Equal([cancelled], result.GetProperty("skipped").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()));
        Assert.Equal(CodeCheckStatus.Flagged, (await RowAsync(cancelled))!.Status);
    }

    [SkippableFact]
    public async Task List_is_empty_when_switched_off()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await BreakdownAsync(org.Admin, org.Site);
        Assert.Equal([wo], await ListedAsync(org.Admin, "any"));
        await TestSettings.SetSettingsAsync(org.Admin, s => s["codeCheckEnabled"] = false);
        foreach (var value in new[] { "flagged", "reviewed", "any" }) Assert.Empty(await ListedAsync(org.Admin, value));
        Assert.Equal(JsonValueKind.Null, (await DetailAsync(org.Admin, wo)).GetProperty("codeCheck").ValueKind);
        var all = (await Ok(await org.Admin.GetAsync("/api/work-orders?pageSize=200"))).GetProperty("items").EnumerateArray().Single(i => Id(i) == wo);
        Assert.Equal(JsonValueKind.Null, all.GetProperty("codeCheckStatus").ValueKind);
    }

    [SkippableFact]
    public async Task Detail_carries_code_check()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var cause = await CodeAsync(org.Admin, "/api/failure-codes", "BRG");
        var clean = await BreakdownAsync(org.Admin, org.Site, cause);
        Assert.Equal(JsonValueKind.Null, (await DetailAsync(org.Admin, clean)).GetProperty("codeCheck").ValueKind);

        var wo = await BreakdownAsync(org.Admin, org.Site);
        var flagged = (await DetailAsync(org.Admin, wo)).GetProperty("codeCheck");
        Assert.Equal(("Flagged", "Completion", "Missing"), (flagged.GetProperty("status").GetString(), flagged.GetProperty("source").GetString(), flagged.GetProperty("reasons")[0].GetString()));
        Assert.Equal(JsonValueKind.Null, flagged.GetProperty("reviewedAt").ValueKind);

        await Ok(await org.Admin.PostAsync($"/api/work-orders/{wo}/code-check/confirm", null));
        var reviewed = (await DetailAsync(org.Admin, wo)).GetProperty("codeCheck");
        Assert.Equal(("Confirmed", "Admin"), (reviewed.GetProperty("status").GetString(), reviewed.GetProperty("reviewedByName").GetString()));
    }
}
