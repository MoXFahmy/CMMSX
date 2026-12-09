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
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static FourC.Cmms.Tests.ApiKeyTests;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;
using static FourC.Cmms.Tests.ServiceAccountTests;

namespace FourC.Cmms.Tests;

/// <summary>Builds beat every 20 ms here, so a heartbeat that fails shows up within any build.</summary>
public sealed class OrganizationExportFixture : ApiFixture
{
    protected override bool ExportWorker => true;
    protected override void Configure(IWebHostBuilder b) => b.UseSetting("Export:HeartbeatMilliseconds", "20");
}

/// <summary>
/// A full export of an organization (0.29.4): every record as JSON and every stored file in one zip, built in the background, downloadable
/// for 7 days, never with a secret in it; for client administrators (also while read-only) and CWorks owners (also while suspended).
/// </summary>
public class OrganizationExportTests(OrganizationExportFixture fx) : IClassFixture<OrganizationExportFixture>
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
        Assert.True(r.Headers.CacheControl?.NoStore, "a download must not be kept by a browser or proxy");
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
        var gone = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site, "Scrapped Pump"))));
        Assert.True((await org.Admin.DeleteAsync($"/api/assets/{gone}")).IsSuccessStatusCode);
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
        var otherGone = Id(await Ok(await other.Admin.PostAsJsonAsync("/api/assets", Asset(other.Site, "Someone Else's Scrapped Pump 5520"))));
        Assert.True((await other.Admin.DeleteAsync($"/api/assets/{otherGone}")).IsSuccessStatusCode);
        // An attachment record pointing into another organization's folder (never made by the app): its file stays out.
        var foreignKey = $"{other.Tenant:N}/workorder/{Guid.NewGuid():N}/{Guid.NewGuid():N}";
        await using (var file = new MemoryStream("not yours"u8.ToArray()))
            await fx.Factory!.Services.GetRequiredService<IFileStorage>().SaveAsync(foreignKey, file);
        await DbAsync(fx, db =>
        {
            db.Attachments.Add(new Attachment { TenantId = org.Tenant, EntityType = "WorkOrder", EntityId = wo, FileName = "x.bin", ContentType = "application/octet-stream", StorageKey = foreignKey });
            // 0.42.0: a technician's check-in (distance only) is a row of its own that the export and the deletion must carry.
            db.WorkOrderCheckIns.Add(new FourC.Cmms.Core.Work.WorkOrderCheckIn
            {
                TenantId = org.Tenant, WorkOrderId = wo, EmployeeId = Guid.NewGuid(), EmployeeName = "Check In Tech", At = DateTimeOffset.UtcNow, DistanceM = 80, AccuracyM = 12,
                Near = true, PointSource = FourC.Cmms.Core.Maps.MapPointSource.Asset, CreatedAt = DateTimeOffset.UtcNow,
            });
            return db.SaveChangesAsync();
        });
        var admin = await DbAsync(fx, db => db.Users.AsNoTracking().SingleAsync(u => u.Id == org.AdminId));
        // CWorks moved the client's data from 4CSQL (0.29.7): its backup and its check stay CWorks' own records.
        await DbAsync(fx, db =>
        {
            var backup = new LegacyBackup
            {
                TenantId = org.Tenant, StorageKey = $"{org.Tenant:N}/legacy/backup-qzkeep.bak", FileName = "Client-qzkeep.bak", Bytes = 1000, Status = LegacyBackupStatus.Ready,
                UploadedBy = "Owner Person", StartedAt = DateTimeOffset.UtcNow, ReadyAt = DateTimeOffset.UtcNow,
            };
            db.LegacyBackups.Add(backup);
            db.LegacyLinks.Add(new LegacyLink { TenantId = org.Tenant, SecretName = "cmms/legacy-link/qzsecretname", SavedBy = "Owner Person", SavedAt = DateTimeOffset.UtcNow });
            db.LegacyImportJobs.Add(new LegacyImportJob
            {
                TenantId = org.Tenant, BackupId = backup.Id, Kind = LegacyJobKind.Check, Status = LegacyJobStatus.Failed, StartedBy = "Owner Person", CreatedAt = DateTimeOffset.UtcNow,
                Error = "SQL Server said qzwhy", TaskArn = "arn:aws:ecs:eu-west-2:111122223333:task/cmms/qztask",
            });
            return db.SaveChangesAsync();
        });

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
        Assert.Equal(2, assets.GetArrayLength());
        var pump = assets.EnumerateArray().Single(a => Id(a) == asset);
        Assert.Equal(number, pump.GetProperty("assetNumber").GetString());
        Assert.False(pump.GetProperty("isDeleted").GetBoolean());
        // A full copy: deleted records too, marked as deleted.
        Assert.True(assets.EnumerateArray().Single(a => Id(a) == gone).GetProperty("isDeleted").GetBoolean());
        Assert.Equal("Active", pump.GetProperty("status").GetString());
        Assert.Equal(org.Tenant, pump.GetProperty("tenantId").GetGuid());
        Assert.Contains("Fix the export pump", Text(entries["data/WorkOrder.json"]));
        Assert.Contains(org.AdminEmail, Text(entries["data/AppUser.json"]));
        Assert.Contains("data/UserRole.json", entries.Keys); // a table without a TenantId, found through its people
        // The files themselves.
        Assert.Equal(bytes, entries[$"files/{key}"]);
        Assert.Equal(logo, entries[$"files/{org.Tenant:N}/tenant/logo"]);
        Assert.DoesNotContain($"files/{foreignKey}", entries.Keys);
        Assert.DoesNotContain(entries.Keys, k => k.StartsWith($"files/{other.Tenant:N}", StringComparison.Ordinal));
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
        Assert.DoesNotContain("data/LegacyImportJob.json", entries.Keys);
        Assert.DoesNotContain("data/LegacyBackup.json", entries.Keys);
        Assert.DoesNotContain("data/LegacyLink.json", entries.Keys);
        Assert.Contains("CWorks' own records of moving your data from 4CSQL", Text(entries["README.txt"]));
        foreach (var (name, content) in entries.Where(e => !e.Key.StartsWith("files/", StringComparison.Ordinal)))
        {
            var text = Text(content);
            // No such column, and the values nowhere (the activity log names a changed "PasswordHash" with its value masked, which is fine).
            Assert.False(text.Contains("passwordHash", StringComparison.Ordinal), $"{name} has a password hash column");
            Assert.False(text.Contains("securityStamp", StringComparison.Ordinal), $"{name} has a security stamp column");
            Assert.False(text.Contains(admin.PasswordHash!, StringComparison.Ordinal), $"{name} has the password hash's value");
            Assert.False(text.Contains(admin.SecurityStamp!, StringComparison.Ordinal), $"{name} has the security stamp's value");
            Assert.DoesNotContain("discount 7731", text);
            foreach (var cworks in new[] { "qzkeep", "qzwhy", "qztask", "qzsecretname" }) Assert.DoesNotContain(cworks, text);
            Assert.DoesNotContain("Someone Else's Pump 4419", text);
            Assert.DoesNotContain("Someone Else's Scrapped Pump 5520", text);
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
        Task<HttpResponseMessage> Request() => org.Admin.PostAsync(Exports, null);
        int Count(CmmsDbContext db) => db.OrganizationExports.IgnoreQueryFilters().Count(e => e.TenantId == org.Tenant);

        // Two requests at the same moment, none open yet: the organization's row is held while one looks, so they start one export.
        var first = await Task.WhenAll(Request(), Request());
        var id = Id(await Ok(first[0]));
        Assert.Equal(id, Id(await Ok(first[1])));
        Assert.Equal(1, await DbAsync(fx, db => Task.FromResult(Count(db))));
        await ReadyAsync(id);

        // One being built right now (by this or another server) is the answer too.
        var running = new OrganizationExport { TenantId = org.Tenant, RequestedAt = DateTimeOffset.UtcNow, RequestedBy = "Admin", Status = ExportStatus.Running, HeartbeatAt = DateTimeOffset.UtcNow };
        await DbAsync(fx, db => { db.OrganizationExports.Add(running); return db.SaveChangesAsync(); });
        foreach (var a in await Task.WhenAll(Request(), Request())) Assert.Equal(running.Id, Id(await Ok(a)));
        Assert.Equal(2, await DbAsync(fx, db => Task.FromResult(Count(db))));

        // Once it has finished, the next request starts a new one (the first copy is older than the 24 hours between copies).
        await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.RequestedAt, DateTimeOffset.UtcNow.AddHours(-25))));
        await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == running.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExportStatus.Failed).SetProperty(e => e.Error, "Stopped")));
        var next = Id(await Ok(await Request()));
        Assert.NotEqual(running.Id, next);
        await ReadyAsync(next);
    }

    /// <summary>The refusal both screens show: 409, the code, and the time the next copy can be prepared (English here).</summary>
    private static async Task AssertCooldownAsync(HttpResponseMessage r)
    {
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        var body = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("export-cooldown", body.GetProperty("code").GetString());
        Assert.Matches(@"^A copy was prepared in the last 24 hours\. You can prepare another one after \d{1,2} \w{3} \d{4} \d{2}:\d{2}\.$", body.GetProperty("title").GetString());
    }

    [SkippableFact]
    public async Task One_copy_every_24_hours_per_organization()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var owner = await SignedInAsync(fx, await OperatorAsync(fx, OperatorRole.Owner));
        var console = $"/api/operator/clients/{org.Tenant}/exports";
        Task Backdate(Guid id, int hours) => DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.RequestedAt, DateTimeOffset.UtcNow.AddHours(-hours))));

        var first = Id(await Ok(await org.Admin.PostAsync(Exports, null)));
        await ReadyAsync(first);

        // Within 24 hours of a copy that didn't fail: refused for the client and for CWorks, and nothing new is queued.
        await AssertCooldownAsync(await org.Admin.PostAsync(Exports, null));
        await AssertCooldownAsync(await owner.PostAsync(console, null));
        await Backdate(first, 23);
        await AssertCooldownAsync(await org.Admin.PostAsync(Exports, null));
        Assert.Equal(1, await DbAsync(fx, db => Task.FromResult(db.OrganizationExports.IgnoreQueryFilters().Count(e => e.TenantId == org.Tenant))));

        // Another organization is not held back by this one's copy.
        var other = await OrgAsync(fx, emailOn: false);
        await ReadyAsync(Id(await Ok(await other.Admin.PostAsync(Exports, null))));

        // After 24 hours: allowed.
        await Backdate(first, 25);
        var second = Id(await Ok(await org.Admin.PostAsync(Exports, null)));
        Assert.NotEqual(first, second);
        await ReadyAsync(second);

        // A copy that failed doesn't count, however recent; one that expired unused still does.
        await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == second)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExportStatus.Failed).SetProperty(e => e.Error, "Stopped")));
        var third = Id(await Ok(await org.Admin.PostAsync(Exports, null)));
        Assert.NotEqual(second, third);
        await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == third)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExportStatus.Expired)));
        await AssertCooldownAsync(await org.Admin.PostAsync(Exports, null));
    }

    [SkippableFact]
    public async Task A_request_run_again_after_a_dropped_connection_starts_one_export()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var admin = await UserAsync(fx, org.Admin, "Administrator");
        var flaky = new FlakyOnce();
        var c = await FlakyOnce.HostAsync(fx, flaky, admin.Email, Password);
        flaky.Arm("INSERT INTO [OrganizationExports]");

        var id = Id(await Ok(await c.PostAsync(Exports, null)));

        Assert.True(flaky.Fired);
        var rows = await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().AsNoTracking().Where(e => e.TenantId == org.Tenant).Select(e => e.Id).ToListAsync());
        Assert.Equal([id], rows);
        Assert.Equal(1, await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().CountAsync(a => a.TenantId == org.Tenant && a.Action == "ExportRequested")));
        await ReadyAsync(id);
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

    [SkippableFact]
    public async Task A_failed_heartbeat_doesnt_stop_the_build()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        // Claimed by this server a moment ago (to the second, so the database compares it exactly).
        var beat = new DateTimeOffset(DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
        var export = new OrganizationExport { TenantId = org.Tenant, RequestedAt = beat, RequestedBy = "Admin", Status = ExportStatus.Running, HeartbeatAt = beat };
        await DbAsync(fx, db => { db.OrganizationExports.Add(export); return db.SaveChangesAsync(); });
        var logs = new CountingLogs("a heartbeat failed");
        fx.Factory!.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);

        // Every heartbeat is refused by the database; everything else about the export can still change.
        await using (await FailureInjection.RefuseAsync(fx, "OrganizationExports", $"[TenantId] <> '{org.Tenant}' OR [HeartbeatAt] = '{beat:yyyy-MM-ddTHH:mm:ss}+00:00'"))
        {
            using var scope = fx.Factory.Services.CreateScope();
            await OrganizationExports.BuildAsync(scope.ServiceProvider, export.Id, CancellationToken.None);
        }

        Assert.True(logs.Count > 0, "no heartbeat was tried during the build");
        var done = await FinishedAsync(export.Id);
        Assert.Equal(ExportStatus.Ready, done.Status);
        Assert.Equal(beat, done.HeartbeatAt);
        await EntriesAsync(await org.Admin.GetAsync($"{Exports}/{export.Id}/download"));
    }

    [SkippableFact]
    public async Task A_failed_ending_leaves_the_export_failed_without_its_file()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        OrganizationExport done;
        // The zip is written and saved, but the database refuses to mark the export ready.
        await using (await FailureInjection.RefuseAsync(fx, "OrganizationExports", $"[TenantId] <> '{org.Tenant}' OR [Status] <> N'Ready'"))
            done = await FinishedAsync(Id(await Ok(await org.Admin.PostAsync(Exports, null))));

        Assert.Equal(ExportStatus.Failed, done.Status);
        Assert.Equal(OrganizationExports.BrokeText, done.Error);
        Assert.Null(done.StorageKey);
        Assert.Null(await fx.Factory!.Services.GetRequiredService<IFileStorage>().OpenReadAsync(OrganizationExports.KeyOf(org.Tenant, done.Id)));
        var refused = await org.Admin.GetAsync($"{Exports}/{done.Id}/download");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(OrganizationExports.BrokeText, await Title(refused));
    }

    [SkippableFact]
    public async Task Files_left_by_failed_exports_are_swept()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var storage = fx.Factory!.Services.GetRequiredService<IFileStorage>();
        async Task<OrganizationExport> LeftAsync(ExportStatus status, DateTimeOffset? heartbeat)
        {
            var e = new OrganizationExport { TenantId = org.Tenant, RequestedAt = DateTimeOffset.UtcNow, RequestedBy = "Admin", Status = status, HeartbeatAt = heartbeat };
            e.StorageKey = OrganizationExports.KeyOf(org.Tenant, e.Id);
            await using (var zip = new MemoryStream("half a zip"u8.ToArray())) await storage.SaveAsync(e.StorageKey, zip);
            await DbAsync(fx, db => { db.OrganizationExports.Add(e); return db.SaveChangesAsync(); });
            return e;
        }
        // A server stopped mid-build (after its file was saved), and a failed build whose file couldn't be removed at the time.
        var stopped = await LeftAsync(ExportStatus.Running, DateTimeOffset.UtcNow.AddMinutes(-10));
        var failed = await LeftAsync(ExportStatus.Failed, null);

        // The worker fails the stopped one and removes its file.
        var until = DateTime.UtcNow.AddMinutes(1);
        OrganizationExport now;
        while ((now = await FinishedAsync(stopped.Id)).StorageKey is not null)
        {
            Assert.True(DateTime.UtcNow < until, "the stopped export's file was not swept");
            await Task.Delay(100);
        }
        Assert.Equal((ExportStatus.Failed, OrganizationExports.RestartedText), (now.Status, now.Error));
        Assert.Null(await storage.OpenReadAsync(stopped.StorageKey!));

        // The daily jobs sweep any other failed export that still records a file.
        await fx.Factory.Services.GetRequiredService<PlatformJobs>().RunDailyAsync(DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Null((await FinishedAsync(failed.Id)).StorageKey);
        Assert.Null(await storage.OpenReadAsync(failed.StorageKey!));
    }

    [SkippableFact]
    public async Task Clean_up_never_removes_a_file_outside_the_organizations_exports_folder()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var storage = fx.Factory!.Services.GetRequiredService<IFileStorage>();
        // Two rows whose recorded file is someone else's (never made by the app): a failed one (swept) and a ready one past its date (expired).
        async Task<OrganizationExport> WithKeyAsync(ExportStatus status, DateTimeOffset? expires)
        {
            var key = $"{Guid.NewGuid():N}/exports/{Guid.NewGuid():N}.zip";
            await using (var zip = new MemoryStream("not yours"u8.ToArray())) await storage.SaveAsync(key, zip);
            var e = new OrganizationExport { TenantId = org.Tenant, RequestedAt = DateTimeOffset.UtcNow, RequestedBy = "Admin", Status = status, StorageKey = key, ExpiresAt = expires, ReadyAt = expires?.AddDays(-7) };
            await DbAsync(fx, db => { db.OrganizationExports.Add(e); return db.SaveChangesAsync(); });
            return e;
        }
        Assert.False(OrganizationExports.IsOwnFile(org.Tenant, $"{org.Tenant:N}/exports/../../x"));
        Assert.False(OrganizationExports.IsOwnFile(org.Tenant, $"{org.Tenant:N}/exports/..\\x"));
        Assert.True(OrganizationExports.IsOwnFile(org.Tenant, OrganizationExports.KeyOf(org.Tenant, Guid.NewGuid())));
        var failed = await WithKeyAsync(ExportStatus.Failed, null);
        var ready = await WithKeyAsync(ExportStatus.Ready, DateTimeOffset.UtcNow.AddDays(-1));
        var skipped = new CountingLogs("left alone");
        fx.Factory!.Services.GetRequiredService<ILoggerFactory>().AddProvider(skipped);

        await fx.Factory.Services.GetRequiredService<PlatformJobs>().RunDailyAsync(DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.NotNull(await storage.OpenReadAsync(failed.StorageKey!));
        Assert.NotNull(await storage.OpenReadAsync(ready.StorageKey!));
        Assert.Equal(failed.StorageKey, (await FinishedAsync(failed.Id)).StorageKey);
        var stillReady = await FinishedAsync(ready.Id);
        Assert.Equal((ExportStatus.Ready, ready.StorageKey), (stillReady.Status, stillReady.StorageKey));
        Assert.True(skipped.Count >= 2, "the skipped files were not logged");
    }

    /// <summary>Storage whose saves can run a step afterwards and whose removals can fail, to make a build end in a double fault.</summary>
    private sealed class BrokenStorage(IFileStorage inner, Func<Task> afterSave) : IFileStorage
    {
        public async Task SaveAsync(string key, Stream content, CancellationToken ct = default) { await inner.SaveAsync(key, content, ct); await afterSave(); }
        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default) => inner.OpenReadAsync(key, ct);
        public Task DeleteAsync(string key, CancellationToken ct = default) => throw new IOException("the disk said no", new UnauthorizedAccessException("denied for secret-name"));
    }

    /// <summary>The server's services, except for the file storage.</summary>
    private sealed class WithStorage(IServiceProvider inner, IFileStorage storage) : IServiceProvider
    {
        public object? GetService(Type t) => t == typeof(IFileStorage) ? storage : inner.GetService(t);
    }

    [SkippableFact]
    public async Task A_file_that_cant_be_removed_stays_recorded_even_when_the_export_failed_meanwhile()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var now = DateTimeOffset.UtcNow;
        var export = new OrganizationExport { TenantId = org.Tenant, RequestedAt = now, RequestedBy = "Admin", Status = ExportStatus.Running, HeartbeatAt = now };
        await DbAsync(fx, db => { db.OrganizationExports.Add(export); return db.SaveChangesAsync(); });
        var key = OrganizationExports.KeyOf(org.Tenant, export.Id);
        var log = new ListLogger();
        fx.Factory!.Services.GetRequiredService<ILoggerFactory>().AddProvider(new ListLoggerProvider(log));
        // A slow build: while its file is being saved the export is failed (its server looked stopped) and the sweep forgot the file's key.
        var storage = new BrokenStorage(fx.Factory.Services.GetRequiredService<IFileStorage>(), () => DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().Where(e => e.Id == export.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, ExportStatus.Failed).SetProperty(e => e.Error, "Stopped").SetProperty(e => e.StorageKey, (string?)null))));

        using var scope = fx.Factory.Services.CreateScope();
        await OrganizationExports.BuildAsync(new WithStorage(scope.ServiceProvider, storage), export.Id, CancellationToken.None);

        var done = await FinishedAsync(export.Id);
        Assert.Equal(ExportStatus.Failed, done.Status);
        Assert.Equal(key, done.StorageKey); // the sweep can still find the file and remove it later
        Assert.NotNull(await fx.Factory.Services.GetRequiredService<IFileStorage>().OpenReadAsync(key));
        // The log names the export and the real cause, never a message.
        Assert.Contains(log.Lines, l => l.Contains(export.Id.ToString()) && l.Contains("caused by UnauthorizedAccessException"));
        Assert.DoesNotContain(log.Lines, l => l.Contains("the disk said no") || l.Contains("secret-name"));
    }

    [SkippableFact]
    public async Task Api_keys_cant_export()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var id = Id(await Ok(await org.Admin.PostAsync(Exports, null)));
        await ReadyAsync(id);
        var (_, key) = await KeyAsync(org.Admin, await ServiceAccountAsync(org.Admin, "Backup robot", "Administrator")); // settings.manage
        var c = KeyClient(fx, key);

        foreach (var r in new[] { await c.PostAsync(Exports, null), await c.GetAsync(Exports), await c.GetAsync($"{Exports}/{id}/download") })
        {
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Contains("API keys can't do this.", await r.Content.ReadAsStringAsync());
        }
        Assert.Equal(1, await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().CountAsync(e => e.TenantId == org.Tenant)));
    }

    /// <summary>
    /// No database needed: a row of a table without a TenantId is found only through its links to a table with one. A table whose links are
    /// all optional could hold rows that belong to no organization, which an export (and a delete) would quietly miss.
    /// </summary>
    [Fact]
    public void Every_table_without_a_TenantId_hangs_off_one_by_a_required_link()
    {
        using var db = new CmmsDbContext(new DbContextOptionsBuilder<CmmsDbContext>().UseSqlServer("Server=none;Database=none").Options, new FixedTenantContext(null));
        var loose = OrganizationTables.Discover(db.Model).Where(t => !OrganizationTables.HasTenantId(t) && !OrganizationTables.Links(t).Any(fk => fk.IsRequired))
            .Select(t => t.DisplayName()).ToList();
        Assert.True(loose.Count == 0, "These tables have only optional links to a table with a TenantId: " + string.Join(", ", loose));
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
        // CWorks' own 4CSQL records (0.29.7): checks the client never sees, operator ids, the machine's task, raw errors, storage keys.
        foreach (var left in new[] { "PasswordHistory", "PasswordLink", "UserSession", "KnownDevice", "OrganizationExport", "IdentityUserToken", "LegacyImportJob", "LegacyBackup", "LegacyLink" })
            Assert.DoesNotContain(left, files);
        // R12 (0.30.0): sign-in credentials never leave CMX. The passkeys table would otherwise go out with its ids, its owned data (public key,
        // attestation) silently dropped.
        Assert.DoesNotContain("IdentityUserPasskey", files);
        Assert.DoesNotContain(plan, t => t.Type.ClrType == typeof(Microsoft.AspNetCore.Identity.IdentityUserPasskey<Guid>));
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

    /// <summary>Counts log lines whose text contains a marker, from any logger made after it is added.</summary>
    private sealed class CountingLogs(string marker) : ILoggerProvider
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public ILogger CreateLogger(string categoryName) => new Logger(this);
        public void Dispose() { }

        private void Saw(string text)
        {
            if (text.Contains(marker, StringComparison.Ordinal)) Interlocked.Increment(ref _count);
        }

        private sealed class Logger(CountingLogs owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                owner.Saw(formatter(state, exception));
        }
    }
}
