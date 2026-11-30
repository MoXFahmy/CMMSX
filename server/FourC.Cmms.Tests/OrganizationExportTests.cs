using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;

namespace FourC.Cmms.Tests;

/// <summary>
/// A full export of an organization (0.29.4): every record as JSON and every stored file in one zip, built in the background, downloadable
/// for 7 days, never with a secret in it; for client administrators (also while read-only) and CWorks owners (also while suspended).
/// </summary>
public class OrganizationExportTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Exports = "/api/organization-exports";

    private static object Asset(Guid site, string name) => new { name, siteId = site, status = "Active", criticality = "High", warrantyType = "None" };

    /// <summary>Waits for the background worker to finish an export (up to a minute); the row as it is then.</summary>
    private async Task<OrganizationExport> FinishedAsync(Guid id)
    {
        var until = DateTime.UtcNow.AddMinutes(1);
        while (true)
        {
            var e = await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().AsNoTracking().FirstAsync(x => x.Id == id));
            if (e.Status is not (ExportStatus.Queued or ExportStatus.Running)) return e;
            Assert.True(DateTime.UtcNow < until, $"export {id} is still {e.Status}");
            await Task.Delay(100);
        }
    }

    private async Task<OrganizationExport> ReadyAsync(Guid id)
    {
        var e = await FinishedAsync(id);
        Assert.True(e.Status == ExportStatus.Ready, $"export {id} is {e.Status}: {e.Error}");
        return e;
    }

    /// <summary>Every entry of a zip: its name and its bytes.</summary>
    private static async Task<Dictionary<string, byte[]>> EntriesAsync(HttpResponseMessage r)
    {
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("application/zip", r.Content.Headers.ContentType?.MediaType);
        using var zip = new ZipArchive(new MemoryStream(await r.Content.ReadAsByteArrayAsync()), ZipArchiveMode.Read);
        var entries = new Dictionary<string, byte[]>();
        foreach (var e in zip.Entries)
        {
            await using var s = e.Open();
            using var m = new MemoryStream();
            await s.CopyToAsync(m);
            entries[e.FullName] = m.ToArray();
        }
        return entries;
    }

    private static string Text(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    private static async Task<string> Title(HttpResponseMessage r) =>
        JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString()!;

    private Task<SubscriptionState> MoveAsync(Guid tenant, Action<Tenant> change) => DbAsync(fx, async db =>
    {
        var t = await db.Tenants.FirstAsync(x => x.Id == tenant);
        change(t);
        await db.SaveChangesAsync();
        using var scope = fx.Factory!.Services.CreateScope();
        return await Subscriptions.ApplyAsync(scope.ServiceProvider, tenant, DateTimeOffset.UtcNow, "CMX", null, CancellationToken.None);
    });

    private static async Task<Guid> AttachAsync(HttpClient c, string entityType, Guid entityId, byte[] bytes, string name)
    {
        using var form = new MultipartFormDataContent { { new StringContent(entityType), "entityType" }, { new StringContent(entityId.ToString()), "entityId" } };
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "files", name);
        return (await Ok(await c.PostAsync("/api/attachments", form)))[0].GetProperty("id").GetGuid();
    }

    [SkippableFact]
    public async Task Export_contains_data_and_files_but_no_secrets()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.PlanNotes, "CWorks only: discount 7731")));
        var asset = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site, "Export Pump"))));
        var number = (await Ok(await org.Admin.GetAsync($"/api/assets/{asset}"))).GetProperty("assetNumber").GetString()!;
        var wo = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Fix the export pump", siteId = org.Site, type = "Corrective", priority = "Low", assetId = asset })));
        var bytes = new byte[3000];
        new Random(42).NextBytes(bytes);
        var attachment = await AttachAsync(org.Admin, "WorkOrder", wo, bytes, "photo.bin");
        var key = await DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().Where(a => a.Id == attachment).Select(a => a.StorageKey).SingleAsync());
        byte[] logo = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Enumerable.Repeat((byte)7, 200)];
        var logoFile = new ByteArrayContent(logo);
        logoFile.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        await Ok(await org.Admin.PostAsync("/api/settings/logo", new MultipartFormDataContent { { logoFile, "file", "logo.png" } }));
        var other = await OrgAsync(fx, emailOn: false);
        await Ok(await other.Admin.PostAsJsonAsync("/api/assets", Asset(other.Site, "Someone Else's Pump 4419")));
        var admin = await DbAsync(fx, db => db.Users.AsNoTracking().SingleAsync(u => u.Id == org.AdminId));

        var requested = await Ok(await org.Admin.PostAsync(Exports, null));
        var id = Id(requested);
        Assert.Equal("Admin", requested.GetProperty("requestedBy").GetString());
        var export = await ReadyAsync(id);
        Assert.Equal($"{org.Tenant:N}/exports/{id:N}.zip", export.StorageKey);
        var entries = await EntriesAsync(await org.Admin.GetAsync($"{Exports}/{id}/download"));

        Assert.Contains("README.txt", entries.Keys);
        Assert.Contains("Loop Co", Text(entries["README.txt"]));
        // Every record, one file per kind, camelCase with enums as words.
        var assets = JsonDocument.Parse(entries["data/Asset.json"]).RootElement;
        var pump = Assert.Single(assets.EnumerateArray());
        Assert.Equal(number, pump.GetProperty("assetNumber").GetString());
        Assert.Equal("Active", pump.GetProperty("status").GetString());
        Assert.Equal(org.Tenant, pump.GetProperty("tenantId").GetGuid());
        Assert.Contains("Fix the export pump", Text(entries["data/WorkOrder.json"]));
        Assert.Contains(org.AdminEmail, Text(entries["data/AppUser.json"]));
        Assert.Contains("data/UserRole.json", entries.Keys); // a table without a TenantId, found through its people
        // The files themselves.
        Assert.Equal(bytes, entries[$"files/{key}"]);
        Assert.Equal(logo, entries[$"files/{org.Tenant:N}/tenant/logo"]);
        // The organization: name, short name, settings, plan kind and dates; never CWorks' notes.
        var organization = JsonDocument.Parse(entries["data/Organization.json"]).RootElement;
        Assert.Equal("Loop Co", organization.GetProperty("name").GetString());
        Assert.Equal("Paid", organization.GetProperty("kind").GetString());
        Assert.True(organization.TryGetProperty("settings", out _));
        Assert.True(organization.TryGetProperty("slug", out _));
        Assert.False(organization.TryGetProperty("planNotes", out _));
        // No secrets, no left-out tables, and nobody else's records.
        Assert.DoesNotContain("data/PasswordHistory.json", entries.Keys);
        Assert.DoesNotContain("data/PasswordLink.json", entries.Keys);
        Assert.DoesNotContain("data/UserSession.json", entries.Keys);
        Assert.DoesNotContain("data/OrganizationExport.json", entries.Keys);
        foreach (var (name, content) in entries.Where(e => !e.Key.StartsWith("files/", StringComparison.Ordinal)))
        {
            var text = Text(content);
            // No such column, and the values nowhere (the activity log names a changed "PasswordHash" with its value masked, which is fine).
            Assert.False(text.Contains("passwordHash", StringComparison.Ordinal), $"{name} has a password hash column");
            Assert.False(text.Contains("securityStamp", StringComparison.Ordinal), $"{name} has a security stamp column");
            Assert.False(text.Contains(admin.PasswordHash!, StringComparison.Ordinal), $"{name} has the password hash's value");
            Assert.False(text.Contains(admin.SecurityStamp!, StringComparison.Ordinal), $"{name} has the security stamp's value");
            Assert.DoesNotContain("discount 7731", text);
            Assert.DoesNotContain("Someone Else's Pump 4419", text);
            Assert.DoesNotContain(other.AdminEmail, text);
        }
        // Another organization's administrator can't download it.
        Assert.Equal(HttpStatusCode.NotFound, (await other.Admin.GetAsync($"{Exports}/{id}/download")).StatusCode);
        var listed = Assert.Single((await Ok(await org.Admin.GetAsync(Exports))).EnumerateArray());
        Assert.Equal(("Ready", id), (listed.GetProperty("status").GetString(), Id(listed)));
        Assert.Empty((await Ok(await other.Admin.GetAsync(Exports))).EnumerateArray());
    }

    [SkippableFact]
    public async Task One_export_at_a_time()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        // One being built right now (by this or another server).
        var running = new OrganizationExport { TenantId = org.Tenant, RequestedAt = DateTimeOffset.UtcNow, RequestedBy = "Admin", Status = ExportStatus.Running, HeartbeatAt = DateTimeOffset.UtcNow };
        await DbAsync(fx, db => { db.OrganizationExports.Add(running); return db.SaveChangesAsync(); });

        var answers = await Task.WhenAll(org.Admin.PostAsync(Exports, null), org.Admin.PostAsync(Exports, null));
        foreach (var a in answers) Assert.Equal(running.Id, Id(await Ok(a)));
        Assert.Equal(1, await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().CountAsync(e => e.TenantId == org.Tenant)));

        // Once it has finished, the next request starts a new one.
        await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == running.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExportStatus.Failed).SetProperty(e => e.Error, "Stopped")));
        var next = Id(await Ok(await org.Admin.PostAsync(Exports, null)));
        Assert.NotEqual(running.Id, next);
        await ReadyAsync(next);
    }

    [SkippableFact]
    public async Task Downloads_stop_after_7_days()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var id = Id(await Ok(await org.Admin.PostAsync(Exports, null)));
        var export = await ReadyAsync(id);
        Assert.Equal(export.ReadyAt + OrganizationExports.LinkLife, export.ExpiresAt);
        Assert.Equal(TimeSpan.FromDays(7), OrganizationExports.LinkLife);
        Assert.Null(export.DownloadedAt);

        await EntriesAsync(await org.Admin.GetAsync($"{Exports}/{id}/download"));
        Assert.NotNull((await FinishedAsync(id)).DownloadedAt);

        // Past its 7 days: refused at once, before the daily clean-up has run.
        await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        var gone = await org.Admin.GetAsync($"{Exports}/{id}/download");
        Assert.Equal(HttpStatusCode.Gone, gone.StatusCode);
        Assert.Equal(OrganizationExports.ExpiredText, await Title(gone));

        // The daily jobs delete its file and mark it expired.
        await fx.Factory!.Services.GetRequiredService<PlatformJobs>().RunDailyAsync(DateTimeOffset.UtcNow, CancellationToken.None);
        var expired = await FinishedAsync(id);
        Assert.Equal(ExportStatus.Expired, expired.Status);
        Assert.Null(expired.StorageKey);
        Assert.Null(await fx.Factory.Services.GetRequiredService<IFileStorage>().OpenReadAsync(export.StorageKey!));
        Assert.Equal(HttpStatusCode.Gone, (await org.Admin.GetAsync($"{Exports}/{id}/download")).StatusCode);
        Assert.Equal("Expired", Assert.Single((await Ok(await org.Admin.GetAsync(Exports))).EnumerateArray()).GetProperty("status").GetString());
    }

    [SkippableFact]
    public async Task Admins_can_export_while_read_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site, "Read-only Pump")));
        var viewer = await UserAsync(fx, org.Admin, "Viewer");
        var siteAdmin = await UserAsync(fx, org.Admin, "Administrator", siteIds: [org.Site]);
        Assert.Equal(SubscriptionState.ReadOnly, await MoveAsync(org.Tenant, t => t.EndsOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2)));
        Assert.Equal((HttpStatusCode)423, (await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site, "Refused"))).StatusCode);

        var id = Id(await Ok(await org.Admin.PostAsync(Exports, null)));
        await ReadyAsync(id);
        var entries = await EntriesAsync(await org.Admin.GetAsync($"{Exports}/{id}/download"));
        Assert.Contains("Read-only Pump", Text(entries["data/Asset.json"]));

        // Only people who may manage the organization's settings.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PostAsync(Exports, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync(Exports)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync($"{Exports}/{id}/download")).StatusCode);
        // An export holds every site: someone limited to some sites can't start or download one.
        var refused = await siteAdmin.Client.PostAsync(Exports, null);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(OrganizationExportEndpoints.OnlyEverySite, await Title(refused));
        Assert.Equal(HttpStatusCode.Forbidden, (await siteAdmin.Client.GetAsync($"{Exports}/{id}/download")).StatusCode);
    }

    [SkippableFact]
    public async Task Operators_can_export_and_download()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await SignedInAsync(fx, await OperatorAsync(fx, OperatorRole.Owner));
        var support = await SignedInAsync(fx, await OperatorAsync(fx, OperatorRole.Support));
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site, "Suspended Pump")));
        var url = $"/api/operator/clients/{org.Tenant}";
        await Ok(await owner.PostAsJsonAsync($"{url}/suspend", new { reason = "Contract ended" }));
        Assert.Equal(SubscriptionState.Suspended, (await DbAsync(fx, db => db.Tenants.AsNoTracking().FirstAsync(t => t.Id == org.Tenant))).State);

        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync($"{url}/exports", null)).StatusCode);
        var id = Id(await Ok(await owner.PostAsync($"{url}/exports", null)));
        Assert.Equal(id, Id(await Ok(await owner.PostAsync($"{url}/exports", null)))); // one at a time here too
        await ReadyAsync(id);

        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync($"{url}/exports/{id}/download")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await org.Admin.GetAsync($"{url}/exports/{id}/download")).StatusCode);
        var entries = await EntriesAsync(await owner.GetAsync($"{url}/exports/{id}/download"));
        Assert.Contains("Suspended Pump", Text(entries["data/Asset.json"]));
        Assert.NotNull((await FinishedAsync(id)).DownloadedAt);

        // Only through the client it belongs to.
        var elsewhere = await OrgAsync(fx, emailOn: false);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/operator/clients/{elsewhere.Tenant}/exports/{id}/download")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsync($"/api/operator/clients/{Guid.NewGuid()}/exports", null)).StatusCode);

        // The client's page lists it as before; the client sees CWorks asked for it; the operator log has both actions.
        var shown = (await Ok(await owner.GetAsync(url))).GetProperty("exports").EnumerateArray().Single(e => Id(e) == id);
        Assert.Equal(["id", "requestedAt", "requestedBy", "status", "size", "readyAt", "expiresAt", "downloadedAt"], shown.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(("Ready", "CWorks"), (shown.GetProperty("status").GetString(), shown.GetProperty("requestedBy").GetString()));
        var log = await DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == org.Tenant).OrderBy(e => e.At).Select(e => e.Action).ToListAsync());
        Assert.Equal(["ClientSuspended", "ExportRequested", "ExportDownloaded"], log.Where(a => a != "SubscriptionStateChanged").ToArray());
        var activity = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == org.Tenant && a.EntityType == "OrganizationExport")
            .OrderBy(a => a.Timestamp).Select(a => new { a.Action, a.UserName }).ToListAsync());
        Assert.Equal([("ExportRequested", "CWorks"), ("ExportDownloaded", "CWorks")], activity.Select(a => (a.Action, a.UserName)).ToArray());
    }

    [SkippableFact]
    public async Task Anonymising_the_person_who_asked_removes_their_name()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var sam = await UserAsync(fx, org.Admin, "Administrator", name: "Sam Export");
        var id = Id(await Ok(await sam.Client.PostAsync(Exports, null)));
        await ReadyAsync(id);
        await DbAsync(fx, db => db.Users.Where(u => u.Id == sam.Id).ExecuteUpdateAsync(x => x.SetProperty(u => u.IsActive, false)));
        var code = sam.Id.ToString("N")[..6];

        await Ok(await org.Admin.PostAsJsonAsync("/api/anonymise", new { userId = sam.Id, confirm = code }));

        Assert.Equal($"Former user {code}", (await FinishedAsync(id)).RequestedBy);
    }

    /// <summary>No database needed: what the model would put in an export, checked against the secrets and left-out tables.</summary>
    [Fact]
    public void Secrets_and_left_out_tables_never_reach_the_export()
    {
        using var db = new CmmsDbContext(new DbContextOptionsBuilder<CmmsDbContext>().UseSqlServer("Server=none;Database=none").Options, new FixedTenantContext(null));
        var plan = OrganizationExports.Plan(db.Model);
        var files = plan.Select(t => t.FileName).ToList();
        Assert.Equal(files.Count, files.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("Asset", files);
        Assert.Contains("IdentityUserClaim", files);
        foreach (var left in new[] { "PasswordHistory", "PasswordLink", "UserSession", "OrganizationExport", "IdentityUserToken" })
            Assert.DoesNotContain(left, files);
        var columns = plan.SelectMany(t => t.Columns.Select(c => $"{t.FileName}.{c.Property.Name}")).ToList();
        var secretLooking = plan.SelectMany(t => t.Columns.Where(c => c.Property.Name.EndsWith("Hash", StringComparison.Ordinal) || c.Property.Name.EndsWith("Hashes", StringComparison.Ordinal)
                || c.Property.Name.Contains("Secret", StringComparison.Ordinal) || c.Property.Name.Contains("Stamp", StringComparison.Ordinal)
                || (c.Property.ClrType == typeof(string) && (c.Property.Name.Contains("Token", StringComparison.Ordinal) || c.Property.Name.Contains("Password", StringComparison.Ordinal))))
            .Select(c => $"{t.FileName}.{c.Property.Name}")).ToList();
        Assert.Empty(secretLooking);
        // E-mail bodies can carry a live sign-in or feedback link; the rest of the e-mail log stays.
        Assert.DoesNotContain("OutboundEmail.HtmlBody", columns);
        Assert.DoesNotContain("OutboundEmail.TextBody", columns);
        Assert.Contains("OutboundEmail.Subject", columns);
        Assert.Contains("AppUser.Email", columns);
        Assert.Contains("AiCall.InputTokens", columns); // a count, not a secret
    }
}
