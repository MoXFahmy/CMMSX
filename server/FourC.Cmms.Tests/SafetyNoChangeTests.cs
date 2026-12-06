using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Ck13;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;
using static FourC.Cmms.Tests.Pm12;

namespace FourC.Cmms.Tests;

/// <summary>0.40.0 spec §8.1: without safety plans every status path answers as in 0.39.0 and the new tables stay empty.</summary>
public class SafetyNoChangeTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly object[] Steps = [new { description = "Lock out", type = "Check", beforeStart = true }, new { description = "Clean", type = "Check", followUp = "None" }];

    private static async Task<Guid> WorkAsync(Loop.Org org, Guid? template = null) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Service", siteId = org.Site, assetId = await AssetAsync(org.Admin, org.Site, "Press"), priority = "Medium", type = "Preventive", templateId = template,
        })));

    private static Task<HttpResponseMessage> MoveAsync(HttpClient c, Guid wo, object body) => c.PostAsJsonAsync($"/api/work-orders/{wo}/status", body);

    private static async Task<JsonElement> DetailAsync(HttpClient c, Guid wo) => await Ok(await c.GetAsync($"/api/work-orders/{wo}"));

    private static async Task<string> StatusAsync(HttpClient c, Guid wo) => (await DetailAsync(c, wo)).GetProperty("status").GetString()!;

    [SkippableFact]
    public async Task Without_plans_every_status_path_behaves_as_before()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var stepped = await WorkAsync(org, await TypedTemplateAsync(org.Admin, "NC1", Steps));

        // The 0.13.0 step block, and nothing else, exactly as before.
        var refused = JsonDocument.Parse(await Bad(await MoveAsync(org.Admin, stepped, new { status = "InProgress" }))).RootElement.GetProperty("errors");
        Assert.Equal(["tasks"], refused.EnumerateObject().Select(p => p.Name));
        Assert.Equal(["Answer the safety steps first: #1 Lock out."], refused.GetProperty("tasks").EnumerateArray().Select(m => m.GetString()));
        var step = await DbAsync(fx, db => db.WorkOrderTasks.IgnoreQueryFilters().Where(t => t.WorkOrderId == stepped && t.BeforeStart).Select(t => t.Id).SingleAsync());
        await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{stepped}/tasks/{step}", new { answer = "Ok" }));

        // Start, hold, resume, complete, reopen (In progress, not On hold), complete.
        await Ok(await MoveAsync(org.Admin, stepped, new { status = "InProgress" }));
        Assert.Equal("InProgress", await StatusAsync(org.Admin, stepped));
        await Ok(await MoveAsync(org.Admin, stepped, new { status = "OnHold", holdReason = "WaitingForParts" }));
        Assert.Equal("WaitingForParts", (await DetailAsync(org.Admin, stepped)).GetProperty("holdReason").GetString());
        await Ok(await MoveAsync(org.Admin, stepped, new { status = "InProgress" }));
        await Ok(await MoveAsync(org.Admin, stepped, new { status = "Completed", completionNotes = "Done" }));
        Assert.Equal("Completed", await StatusAsync(org.Admin, stepped));
        var reopened = await Ok(await MoveAsync(org.Admin, stepped, new { status = "InProgress" }));
        Assert.Equal("InProgress", reopened.GetProperty("status").GetString());
        var detail = await DetailAsync(org.Admin, stepped);
        Assert.Equal(("InProgress", JsonValueKind.Null), (detail.GetProperty("status").GetString(), detail.GetProperty("completedAt").ValueKind));
        await Ok(await MoveAsync(org.Admin, stepped, new { status = "Completed", completionNotes = "Done again" }));
        Assert.Equal("Completed", await StatusAsync(org.Admin, stepped));

        // A phone start queued 10 minutes ago keeps its time.
        var plain = await WorkAsync(org);
        var at = DateTimeOffset.UtcNow.AddMinutes(-10);
        at = new DateTimeOffset(at.Ticks - at.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var phone = await ActAsync(org.Admin, "status.change", new { status = "InProgress" }, plain, at: at);
        Assert.Equal("done", Status(phone));
        Assert.Equal(at, (await DetailAsync(org.Admin, plain)).GetProperty("startedAt").GetDateTimeOffset());

        // Bulk start: updated, nothing skipped or held.
        var bulked = await WorkAsync(org);
        var bulk = await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders/bulk", new { ids = new[] { bulked }, status = new { status = "InProgress" } }));
        Assert.Equal(1, bulk.GetProperty("updated").GetInt32());
        Assert.Empty(bulk.GetProperty("skipped").EnumerateArray());
        Assert.Empty(bulk.GetProperty("held").EnumerateArray());

        // Cancel one, delete another.
        var cancelled = await WorkAsync(org);
        await Ok(await MoveAsync(org.Admin, cancelled, new { status = "Cancelled", cancelReasonId = await AnyCancelReasonAsync(org.Admin) }));
        Assert.Equal("Cancelled", await StatusAsync(org.Admin, cancelled));
        var deleted = await WorkAsync(org);
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/work-orders/{deleted}")).StatusCode);

        Assert.True(await SafetyRig.WorkTablesEmptyAsync(fx, org.Tenant));
    }

    /// <summary>Final wave (core M5): a start or completion of work that requires no permit doesn't read the permits at all; cancel still does.</summary>
    [SkippableFact]
    public async Task Start_and_complete_without_required_permits_never_read_the_permits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var wo = await WorkAsync(org);
        var cancelled = await WorkAsync(org);
        var recorder = new CommandRecorder("[Permits]");
        var c = await FlakyOnce.HostAsync(fx, recorder, org.AdminEmail, "Passw0rd!x");

        await Ok(await MoveAsync(c, wo, new { status = "InProgress" }));
        await Ok(await MoveAsync(c, wo, new { status = "Completed", completionNotes = "Done" }));
        Assert.Empty(recorder.Seen);

        // Cancel, delete and site checks read every permit of the work order, required or not.
        await Ok(await MoveAsync(c, cancelled, new { status = "Cancelled", cancelReasonId = await AnyCancelReasonAsync(c) }));
        Assert.NotEmpty(recorder.Seen);
    }

    [SkippableFact]
    public async Task Pm_generation_without_plans_makes_the_same_work_orders()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var asset = await AssetAsync(org.Admin, org.Site, "Pump");
        var template = await TypedTemplateAsync(org.Admin, "NC2", Steps);
        var pm = Id(await SaveScheduleAsync(org.Admin, Schedule(org.Site, template, Today, asset)));
        var wo = (await GenerateAsync(org.Admin, Today, pm)).EnumerateArray().Single().GetProperty("workOrderId").GetGuid();

        Assert.Equal("Open", await StatusAsync(org.Admin, wo));
        var steps = await DbAsync(fx, db => db.WorkOrderTasks.IgnoreQueryFilters().Where(t => t.WorkOrderId == wo).OrderBy(t => t.Sequence).ToListAsync());
        Assert.Equal(["Lock out", "Clean"], steps.Select(t => t.Description));
        Assert.Equal([true, false], steps.Select(t => t.BeforeStart));
        Assert.All(steps, t => Assert.Null(t.HazardId));
        Assert.True(await SafetyRig.WorkTablesEmptyAsync(fx, org.Tenant));
    }
}
