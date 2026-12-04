using System.Net.Http.Json;
using FourC.Cmms.Api.Features;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.Phone;

namespace FourC.Cmms.Tests;

/// <summary>0.34.0: marking a job's parts ready tells its technicians on their phones, once each, in their language, and never the person who marked it.</summary>
public class PartsReadyPushTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private PushSenderService Sender => fx.Factory!.Services.GetRequiredService<PushSenderService>();

    private sealed record Ws(Loop.Org O, Guid Store, Guid Part);

    private async Task<Ws> SetupAsync(string? stagingBin = "STAGE-1")
    {
        var o = await OrgAsync(fx, emailOn: false);
        var store = await StoreAsync(o.Admin, o.Site, "MAIN");
        await Ok(await o.Admin.PutAsJsonAsync($"/api/stores/{store}", new { code = "MAIN", name = "Store MAIN", siteId = o.Site, stagingBin }));
        var part = await PartAsync(o.Admin, store, "P-1");
        await ReceiveAsync(o.Admin, part, store, 20);
        return new Ws(o, store, part);
    }

    /// <summary>A technician login in <paramref name="language"/> with an employee record and a phone that registered <paramref name="token"/>.</summary>
    private async Task<(Loop.User User, Guid Employee)> TechAsync(Ws w, string language, string token)
    {
        var user = await UserAsync(fx, w.O.Admin, "Technician");
        await Ok(await user.Client.PutAsJsonAsync("/api/auth/me/language", new { language }));
        var emp = Id(await Ok(await w.O.Admin.PostAsJsonAsync("/api/employees", new { code = $"T{Guid.NewGuid():N}"[..8], fullName = "Tech", userId = user.Id, isContractor = false })));
        await Ok(await user.Client.PostAsJsonAsync("/api/tech/push-token", new { token }));
        return (user, emp);
    }

    private static async Task<(Guid Id, string Number)> JobAsync(Ws w, Guid[] assignees, Guid? team = null)
    {
        var id = Id(await Ok(await w.O.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Replace pump", siteId = w.O.Site, locationId = w.O.Location, priority = "Low", type = "Corrective", assigneeIds = assignees, teamId = team, plannedStart = Iso(Today),
        })));
        return (id, (await Ok(await w.O.Admin.GetAsync($"/api/work-orders/{id}"))).GetProperty("number").GetString()!);
    }

    private static async Task<Guid> PlanAndStageAsync(Ws w, Guid wo, Guid part, decimal planned, decimal staged)
    {
        var line = Id(await Ok(await w.O.Admin.PostAsJsonAsync($"/api/work-orders/{wo}/planned-parts", new { partId = part, storeId = w.Store, quantity = planned })));
        if (staged > 0) await Ok(await w.O.Admin.PostAsJsonAsync("/api/inventory/pick-list/stage", new { lineId = line, quantity = staged }));
        return line;
    }

    private async Task<List<(string Token, string Title, string Body, string? Link)>> ReadyPushesAsync(string token)
    {
        await Sender.RunOnceAsync(CancellationToken.None);
        return fx.Pushes.To(token).Where(p => p.Title.StartsWith("Parts ready") || p.Title.StartsWith("القطع جاهزة")).ToList();
    }

    [SkippableFact]
    public async Task Mark_ready_pushes_each_technician_once_in_their_language_and_not_the_marker()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        string Token() => $"tok-{Guid.NewGuid():N}";
        var (tEn, tAr, tMarker, tOutsider) = (Token(), Token(), Token(), Token());
        var en = await TechAsync(w, "en", tEn);
        var ar = await TechAsync(w, "ar", tAr);
        var marker = await TechAsync(w, "en", tMarker);
        await TechAsync(w, "en", tOutsider);
        // en is both assigned and in the team; ar is only in the team; the marker is assigned and in the team too.
        var team = Id(await Ok(await w.O.Admin.PostAsJsonAsync("/api/teams", new { code = "T1", name = "Pumps", siteId = w.O.Site, memberIds = new[] { en.Employee, ar.Employee, marker.Employee } })));
        var (wo, number) = await JobAsync(w, [en.Employee, marker.Employee], team);
        await PlanAndStageAsync(w, wo, w.Part, 3, 3);

        var done = await Ok(await marker.User.Client.PostAsJsonAsync("/api/inventory/pick-list/ready", new { storeId = w.Store, workOrderIds = new[] { wo } }));
        Assert.Single(done.EnumerateArray());

        var english = Assert.Single(await ReadyPushesAsync(tEn));
        Assert.Equal($"Parts ready: {number}", english.Title);
        Assert.Equal($"Parts for {number} are ready at Store MAIN, bin STAGE-1", english.Body);
        Assert.Equal($"/tech/jobs/{wo}", english.Link);
        var arabic = Assert.Single(await ReadyPushesAsync(tAr));
        Assert.Equal($"القطع جاهزة: {number}", arabic.Title);
        Assert.Equal($"قطع {number} جاهزة في Store MAIN، الرف STAGE-1", arabic.Body);
        Assert.Empty(await ReadyPushesAsync(tMarker));   // the person who marked it
        Assert.Empty(await ReadyPushesAsync(tOutsider)); // not on the job
        var job = await Ok(await w.O.Admin.GetAsync($"/api/work-orders/{wo}"));
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, job.GetProperty("partsReadyAt").ValueKind);
        var line = Assert.Single(job.GetProperty("plannedParts").EnumerateArray());
        Assert.Equal(3m, line.GetProperty("staged").GetDecimal());

        // Marking it again tells them again: the keeper decides when to say it.
        await Ok(await marker.User.Client.PostAsJsonAsync("/api/inventory/pick-list/ready", new { storeId = w.Store, workOrderIds = new[] { wo } }));
        Assert.Equal(2, (await ReadyPushesAsync(tEn)).Count);
    }

    [SkippableFact]
    public async Task Partial_ready_says_some_parts()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync();
        var token = $"tok-{Guid.NewGuid():N}";
        var tech = await TechAsync(w, "en", token);
        var other = await PartAsync(w.O.Admin, w.Store, "P-2");
        await ReceiveAsync(w.O.Admin, other, w.Store, 5);
        var (wo, number) = await JobAsync(w, [tech.Employee]);
        await PlanAndStageAsync(w, wo, w.Part, 3, 3);
        await PlanAndStageAsync(w, wo, other, 4, 1);   // only 1 of 4 is in the staging bin

        await Ok(await w.O.Admin.PostAsJsonAsync("/api/inventory/pick-list/ready", new { storeId = w.Store, workOrderIds = new[] { wo } }));

        var push = Assert.Single(await ReadyPushesAsync(token));
        Assert.Equal($"Some parts for {number} are ready at Store MAIN, bin STAGE-1", push.Body);
    }

    [SkippableFact]
    public async Task Without_a_staging_bin_the_text_leaves_the_bin_out()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SetupAsync(stagingBin: null);
        var (token, arToken) = ($"tok-{Guid.NewGuid():N}", $"tok-{Guid.NewGuid():N}");
        var tech = await TechAsync(w, "en", token);
        var ar = await TechAsync(w, "ar", arToken);
        var (full, fullNumber) = await JobAsync(w, [tech.Employee, ar.Employee]);
        await PlanAndStageAsync(w, full, w.Part, 2, 2);
        var (some, someNumber) = await JobAsync(w, [tech.Employee]);
        await PlanAndStageAsync(w, some, w.Part, 2, 1);

        await Ok(await w.O.Admin.PostAsJsonAsync("/api/inventory/pick-list/ready", new { storeId = w.Store, workOrderIds = new[] { full, some } }));

        var pushes = await ReadyPushesAsync(token);
        Assert.Equal(2, pushes.Count);
        Assert.Equal($"Parts for {fullNumber} are ready at Store MAIN", pushes.Single(p => p.Title.EndsWith(fullNumber)).Body);
        Assert.Equal($"Some parts for {someNumber} are ready at Store MAIN", pushes.Single(p => p.Title.EndsWith(someNumber)).Body);
        Assert.Equal($"قطع {fullNumber} جاهزة في Store MAIN", Assert.Single(await ReadyPushesAsync(arToken)).Body);
    }
}
