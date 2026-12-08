using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Api.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;

namespace FourC.Cmms.Tests;

/// <summary>
/// A CWorks support visit and the client's own rules (0.30.1, spec §6.4, §6.6): the client's allowed networks never refuse support (CWorks' own
/// list applies), support can change things while the client is being set up (but not while a 4CSQL import runs), read-only stays read-only, and
/// saving the client's networks in a visit needs a tick.
/// </summary>
public class SupportRulesTests(OrgNetworkFixture fx) : IClassFixture<OrgNetworkFixture>
{
    private const string Header = "CloudFront-Viewer-Address";
    private const string Inside = "203.0.113.20";
    private const string Outside = "198.51.100.77";
    private const string Office = "203.0.113.0/24";
    private const string Tick = "Confirm that this list includes the client's office networks.";

    private static object Asset(Guid site, string name = "Pump") => new { name, siteId = site, status = "Active", criticality = "High", warrantyType = "None" };

    private static HttpClient From(HttpClient client, string? address)
    {
        client.DefaultRequestHeaders.Remove(Header);
        if (address is not null) client.DefaultRequestHeaders.Add(Header, $"{address}:41234");
        return client;
    }

    private async Task<HttpClient> VisitAsync(Guid client)
    {
        var c = await SignedInAsync(fx, await OperatorAsync(fx, OperatorRole.Owner));
        await Ok(await c.PostAsJsonAsync($"/api/operator/clients/{client}/open", new { reason = (string?)null }));
        return c;
    }

    private async Task MoveAsync(Guid tenant, Action<FourC.Cmms.Core.Tenancy.Tenant> change)
    {
        await DbAsync(fx, async db =>
        {
            var t = await db.Tenants.FirstAsync(x => x.Id == tenant);
            change(t);
            await db.SaveChangesAsync();
            return 0;
        });
        SubscriptionGate.Invalidate(fx.Factory!.Services.GetRequiredService<IMemoryCache>(), tenant);
    }

    private Task AddJobAsync(Guid tenant, LegacyJobKind kind, LegacyJobStatus status) => DbAsync(fx, async db =>
    {
        db.LegacyImportJobs.Add(new LegacyImportJob { TenantId = tenant, BackupId = Guid.NewGuid(), Kind = kind, Status = status, StartedBy = "Someone", CreatedAt = DateTimeOffset.UtcNow, StartedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        return 0;
    });

    private Task FinishJobsAsync(Guid tenant) => DbAsync(fx, db => db.LegacyImportJobs.IgnoreQueryFilters().Where(j => j.TenantId == tenant)
        .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, LegacyJobStatus.Done)));

    private static async Task<JsonElement> Problem(HttpResponseMessage r, HttpStatusCode status, string code)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode}: {body}");
        var json = JsonDocument.Parse(body).RootElement.Clone();
        Assert.Equal(code, json.GetProperty("code").GetString());
        return json;
    }

    [SkippableFact]
    public async Task Client_rules_do_not_block_the_visit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        From(org.Admin, Inside);
        await Ok(await org.Admin.PutAsJsonAsync("/api/settings/security/networks", new { ranges = new[] { Office }, coverApiKeys = true }));
        await Ok(await org.Admin.PutAsJsonAsync("/api/settings/security/two-step", new { requireFor = new[] { "everyone" } }));
        await Ok(await org.Admin.PutAsJsonAsync("/api/settings/security/sessions", new { idleMinutes = 15, maxSessionHours = (int?)null }));
        await Ok(await org.Admin.PutAsJsonAsync("/api/settings/security", new { passwordMinLength = 8, passwordExpiryDays = 0, passwordHistory = 0, oneSessionPerUser = true, activityRetentionMonths = (int?)null }));

        var c = await VisitAsync(org.Tenant);
        From(c, Outside); // CWorks' own list (none set here) applies; the client's list does not

        await Ok(await c.GetAsync("/api/work-orders"));
        await Ok(await c.PostAsJsonAsync("/api/assets", Asset(org.Site, "Pump in a visit")));
        // An ordinary administrator of the organization is still refused by networks.
        var refused = await From(org.Admin, Outside).GetAsync("/api/assets");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.True(refused.Headers.Contains("X-Network-Refused"));
    }

    [SkippableFact]
    public async Task Setup_stage_allows_support_changes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await MoveAsync(org.Tenant, t => t.SetupSince = DateTimeOffset.UtcNow);
        var c = await VisitAsync(org.Tenant);

        await Ok(await c.PostAsJsonAsync("/api/assets", Asset(org.Site, "Pump in setup")));

        await Problem(await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site)), (HttpStatusCode)423, "organization-setup");
    }

    [SkippableFact]
    public async Task Shadow_blocks_support_changes_to_work_data()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await MoveAsync(org.Tenant, t => { t.ShadowSince = DateTimeOffset.UtcNow; t.SetupSince = DateTimeOffset.UtcNow; });
        var c = await VisitAsync(org.Tenant);

        var refused = await c.PostAsJsonAsync("/api/work-orders", new { title = "Leak", siteId = org.Site, type = "Corrective", priority = "Medium" });

        var json = await Problem(refused, (HttpStatusCode)423, "organization-shadow");
        Assert.Equal("shadow", refused.Headers.GetValues("X-Subscription").Single());
        Assert.Equal("This client's data comes from 4CSQL until switch day, so work data can't be changed here. Add it in 4CSQL.", json.GetProperty("title").GetString());
        // The client's own people get the first text; support can still manage people.
        Assert.Equal("Changes open in CMX on switch day. Keep working in 4CSQL for now.",
            (await Problem(await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site)), (HttpStatusCode)423, "organization-shadow")).GetProperty("title").GetString());
        var role = (await Ok(await c.GetAsync("/api/roles"))).EnumerateArray().First(r => r.GetProperty("name").GetString() == "Technician").GetProperty("id").GetGuid();
        var created = await c.PostAsJsonAsync("/api/users", new { fullName = "By support", email = $"{Guid.NewGuid():N}@test.local", isActive = true, roleIds = new[] { role }, password = "Passw0rd!u" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/work-orders")).StatusCode);
    }

    [SkippableTheory]
    [InlineData(LegacyJobStatus.Starting)]
    [InlineData(LegacyJobStatus.Running)]
    [InlineData(LegacyJobStatus.Stopping)]
    public async Task Import_running_is_look_only(LegacyJobStatus running)
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await MoveAsync(org.Tenant, t => t.SetupSince = DateTimeOffset.UtcNow);
        var c = await VisitAsync(org.Tenant);
        // One open job at a time: a check, then an import waiting for the night window, neither blocks.
        await AddJobAsync(org.Tenant, LegacyJobKind.Check, LegacyJobStatus.Running);
        await Ok(await c.PostAsJsonAsync("/api/assets", Asset(org.Site, "A check does not block")));
        await FinishJobsAsync(org.Tenant);
        await AddJobAsync(org.Tenant, LegacyJobKind.Import, LegacyJobStatus.Waiting);
        await Ok(await c.PostAsJsonAsync("/api/assets", Asset(org.Site, "A waiting import does not block")));
        await FinishJobsAsync(org.Tenant);

        await AddJobAsync(org.Tenant, LegacyJobKind.Import, running);

        var json = await Problem(await c.PostAsJsonAsync("/api/assets", Asset(org.Site, "Blocked")), (HttpStatusCode)423, "support-import-running");
        Assert.Equal("A 4CSQL import is running into this organization. Changes open when it ends.", json.GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/assets")).StatusCode);
    }

    [SkippableFact]
    public async Task No_test_email_in_a_visit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var c = await VisitAsync(org.Tenant);
        var before = await DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().CountAsync(e => e.TenantId == org.Tenant));

        var refused = await c.PostAsync("/api/email/test", null);
        var body = await refused.Content.ReadAsStringAsync();
        Assert.True(refused.StatusCode == HttpStatusCode.BadRequest, $"expected 400, got {(int)refused.StatusCode}: {body}");
        var json = JsonDocument.Parse(body).RootElement;
        Assert.Equal("CWorks support has no e-mail address to send a test to. Ask one of the organization's administrators to send it.", json.GetProperty("title").GetString());
        Assert.Equal(before, await DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().CountAsync(e => e.TenantId == org.Tenant)));

        // An ordinary administrator still can.
        await Ok(await org.Admin.PostAsync("/api/email/test", null));
    }

    [SkippableFact]
    public async Task Read_only_stays_read_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await VisitAsync(org.Tenant);
        await MoveAsync(org.Tenant, t => t.State = FourC.Cmms.Core.Tenancy.SubscriptionState.ReadOnly);

        await Problem(await c.PostAsJsonAsync("/api/assets", Asset(org.Site)), (HttpStatusCode)423, "subscription-read-only");

        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/assets")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/auth/me")).StatusCode);
    }

    [SkippableFact]
    public async Task Networks_save_needs_the_tick()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var c = await VisitAsync(org.Tenant);
        From(c, Outside); // not in the list: the own-address rule would refuse a person, not CWorks

        var noTick = await c.PutAsJsonAsync("/api/settings/security/networks", new { ranges = new[] { Office }, coverApiKeys = false });
        Assert.Equal(HttpStatusCode.BadRequest, noTick.StatusCode);
        var errors = JsonDocument.Parse(await noTick.Content.ReadAsStringAsync()).RootElement.GetProperty("errors");
        Assert.Equal(Tick, errors.GetProperty("confirmClientNetworks")[0].GetString());

        var saved = await Ok(await c.PutAsJsonAsync("/api/settings/security/networks", new { ranges = new[] { Office }, coverApiKeys = false, confirmClientNetworks = true }));
        Assert.Equal(Office, saved.GetProperty("ranges")[0].GetString());
        var entry = (await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == org.Tenant && a.Action == "SettingsChanged").ToListAsync())).Single();
        Assert.Equal("CWorks (Owner Person)", entry.UserName);

        // Clearing the list needs no tick.
        await Ok(await c.PutAsJsonAsync("/api/settings/security/networks", new { ranges = Array.Empty<string>(), coverApiKeys = false }));

        // Outside a visit the own-address rule is unchanged.
        var own = await From(org.Admin, Outside).PutAsJsonAsync("/api/settings/security/networks", new { ranges = new[] { Office }, coverApiKeys = false });
        Assert.Equal(HttpStatusCode.BadRequest, own.StatusCode);
        Assert.Contains("Your own address isn't in this list", await own.Content.ReadAsStringAsync());
    }
}
