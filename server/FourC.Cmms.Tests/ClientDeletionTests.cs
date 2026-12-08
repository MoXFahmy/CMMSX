using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Notifications;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;

namespace FourC.Cmms.Tests;

/// <summary>The file storage of these tests: the usual local one, whose deletes can be made to fail for some keys.</summary>
public sealed class ClientDeletionFixture : ApiFixture
{
    protected override bool ExportWorker => true; // its tests wait for real export builds
    /// <summary>Deleting a key that contains this fails (null: every delete works).</summary>
    public string? FailDeletesContaining { get; set; }

    protected override void Configure(IWebHostBuilder b) => b.ConfigureTestServices(s =>
    {
        s.RemoveAll<IFileStorage>();
        s.AddSingleton<IFileStorage>(sp => new FlakyStorage(ActivatorUtilities.CreateInstance<LocalFileStorage>(sp), this));
    });

    private sealed class FlakyStorage(IFileStorage inner, ClientDeletionFixture owner) : IFileStorage
    {
        public Task SaveAsync(string key, Stream content, CancellationToken ct = default) => inner.SaveAsync(key, content, ct);
        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default) => inner.OpenReadAsync(key, ct);
        public Task DeleteAsync(string key, CancellationToken ct = default) =>
            owner.FailDeletesContaining is { } part && key.Contains(part, StringComparison.Ordinal) ? throw new IOException("The storage can't be reached.") : inner.DeleteAsync(key, ct);
    }
}

/// <summary>
/// Deleting a client (0.29.4): a CWorks Owner removes a suspended (or due-for-deletion) organization for good, with every row it had in
/// every table (deleted records included) and its stored files; a deletion record survives with counts and the dates its copies age out,
/// and the Ireland purge is marked done by hand. Nothing of any other organization is touched. Since 0.29.7 the request answers 202 and
/// <see cref="ClientDeletionWorker"/> does the removing (these tests run it after each 202; <see cref="ClientDeletionWorkerTests"/> covers the
/// background part itself).
/// </summary>
public class ClientDeletionTests(ClientDeletionFixture fx) : IClassFixture<ClientDeletionFixture>
{
    private const string Name = "Loop Co"; // what OrgAsync calls every organization

    private Task<HttpClient> OwnerAsync() => OperatorClientAsync(OperatorRole.Owner);
    private async Task<HttpClient> OperatorClientAsync(OperatorRole role) => await SignedInAsync(fx, await OperatorAsync(fx, role));

    private static Task<HttpResponseMessage> DeleteAsync(HttpClient c, Guid client, string? confirmName, string? reason = null) =>
        c.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/operator/clients/{client}") { Content = JsonContent.Create(new { confirmName, skipExportReason = reason }) });

    [Fact]
    public void Final_certificate_says_the_file_copies_in_Ireland_were_purged()
    {
        var at = new DateTimeOffset(2027, 3, 5, 9, 0, 0, TimeSpan.Zero);
        var day = new DateOnly(2027, 3, 5);
        var facts = new DeletionCertificates.Facts("ABCD-EFGH-JKLM-NPQR", true, "Gone Co", Guid.NewGuid(), at.AddYears(-1), at.AddDays(-30), "CWorks",
            JsonSerializer.Deserialize<JsonElement>("{}"), true, null, at.AddDays(-30), 0, day.AddDays(60), at, day.AddMonths(12), "UTC");

        var mail = EmailTemplates.DeletionCertificate(facts, "https://cmms.test/trust/verify?code=x");

        // Only the file copies are purged; Ireland's database snapshots expire by "Database backups gone by" (A4).
        Assert.Contains("The file copies kept in Ireland were purged on 5 Mar 2027.", mail.Text);
        Assert.Contains("File copies in Ireland purged: 5 Mar 2027", mail.Text);
        Assert.DoesNotContain("Ireland copies purged", mail.Text + mail.Html);
        Assert.DoesNotContain("The copies kept in Ireland", mail.Text + mail.Html);
    }

    /// <summary>The deletion a 202 started, once the background worker has finished it.</summary>
    private async Task<Guid> DeletedAsync(HttpResponseMessage r)
    {
        var id = await StartedAsync(r);
        Assert.Equal(1, await fx.Factory!.Services.GetRequiredService<ClientDeletionWorker>().RunOnceAsync(CancellationToken.None));
        return id;
    }

    /// <summary>The deletion a 202 started (the worker hasn't run).</summary>
    private static async Task<Guid> StartedAsync(HttpResponseMessage r)
    {
        Assert.True(r.StatusCode == HttpStatusCode.Accepted, $"expected 202, got {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return (await Ok(r)).GetProperty("deletionId").GetGuid();
    }

    private static async Task<string> Title(HttpResponseMessage r) =>
        JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString()!;

    private static async Task<string> BadTitle(HttpResponseMessage r)
    {
        Assert.True(r.StatusCode == HttpStatusCode.BadRequest, $"expected 400, got {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await Title(r);
    }

    private IFileStorage Storage => fx.Factory!.Services.GetRequiredService<IFileStorage>();

    private async Task<bool> FileExistsAsync(string key)
    {
        await using var s = await Storage.OpenReadAsync(key);
        return s is not null;
    }

    private async Task SaveFileAsync(string key, string text)
    {
        await using var m = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
        await Storage.SaveAsync(key, m);
    }

    private static object Asset(Guid site, string name) => new { name, siteId = site, status = "Active", criticality = "High", warrantyType = "None" };

    private static async Task<Guid> AttachAsync(HttpClient c, string entityType, Guid entityId, string name)
    {
        using var form = new MultipartFormDataContent { { new StringContent(entityType), "entityType" }, { new StringContent(entityId.ToString()), "entityId" } };
        var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes($"the file {name}"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "files", name);
        return (await Ok(await c.PostAsync("/api/attachments", form)))[0].GetProperty("id").GetGuid();
    }

    private Task<string> KeyOfAttachmentAsync(Guid attachment) =>
        DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().Where(a => a.Id == attachment).Select(a => a.StorageKey).SingleAsync());

    private async Task SuspendAsync(HttpClient owner, Guid client) =>
        await Ok(await owner.PostAsJsonAsync($"/api/operator/clients/{client}/suspend", new { reason = "Contract ended" }));

    /// <summary>Waits for the background worker to finish an export (up to a minute) and checks it is ready.</summary>
    private async Task<OrganizationExport> ReadyAsync(Guid id)
    {
        var until = DateTime.UtcNow.AddMinutes(1);
        while (true)
        {
            var e = await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().AsNoTracking().FirstAsync(x => x.Id == id));
            if (e.Status is not (ExportStatus.Queued or ExportStatus.Running))
            {
                Assert.True(e.Status == ExportStatus.Ready, $"export {id} is {e.Status}: {e.Error}");
                return e;
            }
            Assert.True(DateTime.UtcNow < until, $"export {id} is still {e.Status}");
            await Task.Delay(100);
        }
    }

    /// <summary>An export finished <paramref name="age"/> ago (and expired since, as they do after 7 days), written straight to the database.</summary>
    private Task<Guid> OldExportAsync(Guid tenant, TimeSpan age) => DbAsync(fx, async db =>
    {
        var readyAt = DateTimeOffset.UtcNow - age;
        var e = new OrganizationExport { TenantId = tenant, RequestedAt = readyAt.AddMinutes(-1), RequestedBy = "CWorks", Status = ExportStatus.Expired, ReadyAt = readyAt, ExpiresAt = readyAt + OrganizationExports.LinkLife };
        db.OrganizationExports.Add(e);
        await db.SaveChangesAsync();
        return e.Id;
    });

    /// <summary>
    /// How many rows carry <paramref name="tenantId"/> in each table that has a TenantId, read past every filter (deleted records included). The
    /// tables come from the model itself, so a table added later is checked without changing this test.
    /// </summary>
    private Task<Dictionary<string, int>> RowsOfAsync(Guid tenantId) => DbAsync(fx, async db =>
    {
        var counts = new Dictionary<string, int>();
        foreach (var type in db.Model.GetEntityTypes().Where(t => t.BaseType is null && t.GetTableName() is not null && t.FindProperty("TenantId") is not null))
            counts[type.Name] = await (Task<int>)CountOfMethod.MakeGenericMethod(type.ClrType).Invoke(null, [db, tenantId])!;
        return counts;
    });

    private static readonly MethodInfo CountOfMethod = typeof(ClientDeletionTests).GetMethod(nameof(CountOf), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static Task<int> CountOf<T>(CmmsDbContext db, Guid tenantId) where T : class =>
        db.Set<T>().IgnoreQueryFilters().CountAsync(e => EF.Property<Guid>(e, "TenantId") == tenantId);

    /// <summary>
    /// The tables of an organization without a TenantId of their own (a person's roles, an order's lines...): each one's rows in all, and how many
    /// of them hang off each of <paramref name="tenants"/>'s rows.
    /// </summary>
    private Task<Dictionary<string, (int All, int[] Of)>> LinkedRowsAsync(params Guid[] tenants) => DbAsync(fx, async db =>
    {
        var counts = new Dictionary<string, (int, int[])>();
        foreach (var t in OrganizationTables.Discover(db.Model).Where(t => !OrganizationTables.HasTenantId(t)))
        {
            var all = await (Task<int>)AllOfMethod.MakeGenericMethod(t.ClrType).Invoke(null, [db])!;
            var of = new int[tenants.Length];
            for (var i = 0; i < tenants.Length; i++)
                of[i] = await (Task<int>)ReachableMethod.MakeGenericMethod(t.ClrType).Invoke(null, [db, t, tenants[i]])!;
            counts[t.Name] = (all, of);
        }
        return counts;
    });

    private static readonly MethodInfo AllOfMethod = typeof(ClientDeletionTests).GetMethod(nameof(AllOf), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static Task<int> AllOf<T>(CmmsDbContext db) where T : class => db.Set<T>().IgnoreQueryFilters().CountAsync();

    private static readonly MethodInfo ReachableMethod = typeof(ClientDeletionTests).GetMethod(nameof(Reachable), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static Task<int> Reachable<T>(CmmsDbContext db, IEntityType table, Guid tenantId) where T : class => OrganizationTables.RowsOf<T>(db, table, tenantId).CountAsync();

    private Task<bool> TenantExistsAsync(Guid tenant) => DbAsync(fx, db => db.Tenants.AnyAsync(t => t.Id == tenant));

    private Task<ClientDeletion> RecordAsync(Guid id) => DbAsync(fx, db => db.ClientDeletions.AsNoTracking().SingleAsync(d => d.Id == id));

    private Task<List<OperatorLogEntry>> LogAsync(Guid client) =>
        DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == client).OrderBy(e => e.At).ToListAsync());

    [SkippableFact]
    public async Task Deleting_removes_every_row_and_file_and_keeps_the_record()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var support = await OperatorClientAsync(OperatorRole.Support);
        var org = await OrgAsync(fx, emailOn: false);
        // Data of every kind: a tree of locations and assets, a deleted asset, work with an attached file, the logo, an import's file.
        var room = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/locations",
            new { siteId = org.Site, parentId = org.Location, code = "L2", name = "Room", type = "Room", criticality = "Medium", isActive = true })));
        var line = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new { name = "Line", siteId = org.Site, locationId = room, status = "Active", criticality = "High", warrantyType = "None" })));
        await Ok(await org.Admin.PostAsJsonAsync("/api/assets", new { name = "Pump", siteId = org.Site, locationId = room, parentAssetId = line, status = "Active", criticality = "High", warrantyType = "None" }));
        var scrapped = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site, "Scrapped"))));
        Assert.True((await org.Admin.DeleteAsync($"/api/assets/{scrapped}")).IsSuccessStatusCode);
        var wo = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Fix the line", siteId = org.Site, type = "Corrective", priority = "Low", assetId = line })));
        var attachmentKey = await KeyOfAttachmentAsync(await AttachAsync(org.Admin, "WorkOrder", wo, "photo.bin"));
        byte[] logo = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Enumerable.Repeat((byte)7, 200)];
        var logoFile = new ByteArrayContent(logo);
        logoFile.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        await Ok(await org.Admin.PostAsync("/api/settings/logo", new MultipartFormDataContent { { logoFile, "file", "logo.png" } }));
        var logoKey = $"{org.Tenant:N}/tenant/logo";
        Assert.True(await FileExistsAsync(logoKey));
        // An import's file sits under the organization's id with dashes.
        var importKey = $"{org.Tenant}/imports/{Guid.NewGuid()}/assets.xlsx";
        await SaveFileAsync(importKey, "an import");
        await DbAsync(fx, db =>
        {
            db.ImportJobs.Add(new ImportJob { TenantId = org.Tenant, FileName = "assets.xlsx", StorageKey = importKey, Status = ImportJobStatus.Done, CreatedAt = DateTimeOffset.UtcNow });
            return db.SaveChangesAsync();
        });

        // Another organization, with data and a file of its own.
        var other = await OrgAsync(fx, emailOn: false);
        var otherWo = Id(await Ok(await other.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Someone else's work", siteId = other.Site, type = "Corrective", priority = "Low" })));
        var otherKey = await KeyOfAttachmentAsync(await AttachAsync(other.Admin, "WorkOrder", otherWo, "theirs.bin"));
        // An attachment record of the deleted organization pointing into the other one's folder (never made by the app): that file is not its to delete.
        var foreignKey = $"{other.Tenant:N}/workorder/{Guid.NewGuid():N}/{Guid.NewGuid():N}";
        await SaveFileAsync(foreignKey, "not yours");
        // And one that starts in its own folder but climbs out of it into the other one's.
        var climbedTo = $"{other.Tenant:N}/workorder/{Guid.NewGuid():N}/{Guid.NewGuid():N}";
        await SaveFileAsync(climbedTo, "not yours either");
        await DbAsync(fx, db =>
        {
            db.Attachments.Add(new Attachment { TenantId = org.Tenant, EntityType = "WorkOrder", EntityId = wo, FileName = "x.bin", ContentType = "application/octet-stream", StorageKey = foreignKey });
            // 0.42.0: a technician's check-in (distance only) is a row of its own that the export and the deletion must carry.
            db.WorkOrderCheckIns.Add(new FourC.Cmms.Core.Work.WorkOrderCheckIn
            {
                TenantId = org.Tenant, WorkOrderId = wo, EmployeeId = Guid.NewGuid(), EmployeeName = "Check In Tech", At = DateTimeOffset.UtcNow, DistanceM = 80, AccuracyM = 12,
                Near = true, PointSource = FourC.Cmms.Core.Maps.MapPointSource.Asset, CreatedAt = DateTimeOffset.UtcNow,
            });
            // 0.45.0: the client's live 4CSQL link row (its secret lives elsewhere) is a row of its own that the deletion must carry.
            db.LegacyLinks.Add(new FourC.Cmms.Core.Imports.LegacyLink { TenantId = org.Tenant, SecretName = $"cmms/legacy-link/{org.Tenant}", SavedBy = "Op", SavedAt = DateTimeOffset.UtcNow });
            db.Attachments.Add(new Attachment { TenantId = org.Tenant, EntityType = "WorkOrder", EntityId = wo, FileName = "y.bin", ContentType = "application/octet-stream", StorageKey = $"{org.Tenant:N}/../{climbedTo}" });
            return db.SaveChangesAsync();
        });

        await SuspendAsync(owner, org.Tenant);
        var export = await ReadyAsync(Id(await Ok(await owner.PostAsync($"/api/operator/clients/{org.Tenant}/exports", null))));
        Assert.True(await FileExistsAsync(export.StorageKey!));
        var tenant = await DbAsync(fx, db => db.Tenants.AsNoTracking().FirstAsync(t => t.Id == org.Tenant));

        var before = await RowsOfAsync(org.Tenant);
        Assert.True(before.Count > 50, $"only {before.Count} tenant tables found");
        Assert.Equal(1, before["FourC.Cmms.Core.Imports.LegacyLink"]);
        Assert.True(before.Count(kv => kv.Value > 0) >= 8, string.Join(", ", before.Where(kv => kv.Value > 0).Select(kv => kv.Key)));
        var linkedBefore = await LinkedRowsAsync(org.Tenant, other.Tenant);
        Assert.True(linkedBefore.Count(kv => kv.Value.Of[0] > 0) >= 1, "no rows without a TenantId of the organization");
        var otherBefore = await RowsOfAsync(other.Tenant);

        var from = DateTimeOffset.UtcNow;
        var deletionId = await DeletedAsync(await DeleteAsync(owner, org.Tenant, "  loop CO ")); // trimmed, any letter case
        var to = DateTimeOffset.UtcNow;

        // Not one row with its TenantId in any table, nor any row hanging off its rows; the organization itself is gone.
        var left = (await RowsOfAsync(org.Tenant)).Where(kv => kv.Value > 0).Select(kv => $"{kv.Key}: {kv.Value}").ToList();
        Assert.True(left.Count == 0, "rows left: " + string.Join(", ", left));
        var linkedAfter = await LinkedRowsAsync(org.Tenant, other.Tenant);
        foreach (var (table, (all, of)) in linkedBefore)
        {
            Assert.True(linkedAfter[table].All == all - of[0], $"{table}: {linkedAfter[table].All} rows, expected {all} - {of[0]}");
            Assert.Equal(of[1], linkedAfter[table].Of[1]);
        }
        Assert.False(await TenantExistsAsync(org.Tenant));
        // Its files are gone: the attachment, the logo, the import's file and the export zip.
        Assert.False(await FileExistsAsync(attachmentKey));
        Assert.False(await FileExistsAsync(logoKey));
        Assert.False(await FileExistsAsync(importKey));
        Assert.False(await FileExistsAsync(export.StorageKey!));

        // The other organization keeps every row and every file.
        Assert.Equal(otherBefore, await RowsOfAsync(other.Tenant));
        Assert.True(await FileExistsAsync(otherKey));
        Assert.True(await FileExistsAsync(foreignKey));
        Assert.True(await FileExistsAsync(climbedTo));
        await Ok(await other.Admin.GetAsync($"/api/work-orders/{otherWo}"));

        // The deletion record: who, when, what it had, the export used, and when its copies are gone.
        var d = await RecordAsync(deletionId);
        Assert.Equal((org.Tenant, Name, tenant.Slug, tenant.CreatedAt, "Owner Person"), (d.ClientId, d.ClientName, d.Slug, d.ClientCreatedAt, d.DeletedBy));
        Assert.InRange(d.DeletedAt, from, to);
        Assert.Equal(export.Id, d.ExportId);
        Assert.Null(d.SkippedExportReason);
        var today = SubscriptionRules.Today(tenant.Settings.TimeZone, from);
        Assert.True(today == SubscriptionRules.Today(tenant.Settings.TimeZone, to), "the day changed during the test; run it again");
        Assert.Equal(today.AddDays(365), d.DatabaseCopiesGoneBy);
        Assert.Equal(today.AddDays(90), d.LondonFileVersionsGoneBy);
        Assert.Equal(0, d.FilesNotDeleted);
        Assert.Null(d.IrelandPurgedAt);
        Assert.Null(d.IrelandPurgedBy);
        var counts = JsonSerializer.Deserialize<Dictionary<string, int>>(d.Counts)!;
        Assert.Equal(3, counts["Asset"]); // the deleted one included
        Assert.Equal(1, counts["WorkOrder"]);
        Assert.Equal(3, counts["Attachment"]);
        Assert.Equal(before.Where(kv => kv.Value > 0).Sum(kv => kv.Value) + linkedBefore.Sum(kv => kv.Value.Of[0]), counts.Values.Sum());
        Assert.DoesNotContain(org.AdminEmail, d.Counts);
        // Finished in the background: every counted row deleted, and the file list it worked from is gone from the record.
        Assert.InRange(d.CompletedAt!.Value, from, to);
        Assert.Equal(counts.Values.Sum(), d.RowsTotal);
        Assert.Equal(d.RowsTotal, d.RowsDeleted);
        Assert.Null(d.FileKeys);

        // The client's operator log stays, ending with the deletion.
        var log = await LogAsync(org.Tenant);
        Assert.Equal(["ClientSuspended", "ExportRequested", "ClientDeletionStarted", "ClientDeleted"],
            log.Select(e => e.Action).Where(a => a != "SubscriptionStateChanged").ToArray());
        var started = log.Single(e => e.Action == "ClientDeletionStarted");
        Assert.Equal(("Owner Person", Name), (started.OperatorName, started.ClientName));
        Assert.Contains(deletionId.ToString(), started.Changes);
        var deleted = log[^1];
        Assert.Equal(("Owner Person", Name), (deleted.OperatorName, deleted.ClientName));
        Assert.Equal(started.OperatorId, deleted.OperatorId);
        Assert.NotNull(deleted.OperatorId);
        Assert.Contains(deletionId.ToString(), deleted.Changes);
        Assert.Contains(export.Id.ToString(), deleted.Changes);

        // Its people stay signed out; the console's list of deletions shows it to any operator.
        Assert.Equal(HttpStatusCode.Unauthorized, (await org.Admin.GetAsync("/api/auth/me")).StatusCode);
        var shown = (await Ok(await support.GetAsync("/api/operator/deletions"))).EnumerateArray().Single(e => Id(e) == deletionId);
        Assert.Equal(["id", "clientId", "clientName", "slug", "clientCreatedAt", "deletedAt", "deletedBy", "counts", "exportId", "skippedExportReason",
            "databaseCopiesGoneBy", "londonFileVersionsGoneBy", "filesNotDeleted", "irelandPurgedAt", "irelandPurgedBy", "completedAt", "rowsTotal", "rowsDeleted"],
            shown.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(3, shown.GetProperty("counts").GetProperty("Asset").GetInt32());
        Assert.Equal(d.CompletedAt, shown.GetProperty("completedAt").GetDateTimeOffset());
        Assert.Equal(d.RowsTotal, shown.GetProperty("rowsTotal").GetInt64());
        Assert.Equal(d.RowsTotal, shown.GetProperty("rowsDeleted").GetInt64());
        Assert.Equal(Iso(today.AddDays(365)), shown.GetProperty("databaseCopiesGoneBy").GetString());
        // And the client is no longer a client.
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/operator/clients/{org.Tenant}")).StatusCode);
        Assert.DoesNotContain((await Ok(await owner.GetAsync("/api/operator/clients"))).EnumerateArray(), c => Id(c) == org.Tenant);
    }

    /// <summary>0.45.0: a deleted client's own link secret goes before its rows, with the practice copies that shared it; a copy's deletion leaves the owner's secret.</summary>
    [SkippableFact]
    public async Task Deleting_a_client_deletes_its_secret()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var secrets = fx.Factory!.Services.GetRequiredService<ILegacyLinkSecrets>();
        var details = new LegacyLinkDetails("10.9.8.7", 1433, "FourC", "ofoq_ro", "S3cret;x");
        async Task<(Loop.Org Org, string Secret)> LinkedAsync()
        {
            var org = await OrgAsync(fx, emailOn: false);
            var secret = await secrets.SaveAsync(org.Tenant, details, CancellationToken.None);
            await DbAsync(fx, db => { db.LegacyLinks.Add(new LegacyLink { TenantId = org.Tenant, SecretName = secret, SavedBy = "Op", SavedAt = DateTimeOffset.UtcNow }); return db.SaveChangesAsync(); });
            return (org, secret);
        }
        async Task<Loop.Org> SharingAsync(string secret, Guid from)
        {
            var org = await OrgAsync(fx, emailOn: false);
            await DbAsync(fx, db => { db.LegacyLinks.Add(new LegacyLink { TenantId = org.Tenant, SecretName = secret, SharedFromTenantId = from, SavedBy = "Op", SavedAt = DateTimeOffset.UtcNow }); return db.SaveChangesAsync(); });
            return org;
        }
        Task<bool> HasLinkAsync(Guid tenant) => DbAsync(fx, db => db.LegacyLinks.IgnoreQueryFilters().AnyAsync(l => l.TenantId == tenant));

        var (gone, goneSecret) = await LinkedAsync();
        var copy = await SharingAsync(goneSecret, gone.Tenant);
        var (other, otherSecret) = await LinkedAsync(); // a client that stays, with its own secret
        Assert.NotNull(await secrets.ReadAsync(goneSecret, CancellationToken.None));

        await SuspendAsync(owner, gone.Tenant);
        await DeletedAsync(await DeleteAsync(owner, gone.Tenant, Name, "Contract over"));

        // Its secret, its row and the row of the copy that shared it are gone; the other client's are not.
        Assert.Null(await secrets.ReadAsync(goneSecret, CancellationToken.None));
        Assert.False(await HasLinkAsync(gone.Tenant));
        Assert.False(await HasLinkAsync(copy.Tenant));
        Assert.True(await TenantExistsAsync(copy.Tenant));
        Assert.NotNull(await secrets.ReadAsync(otherSecret, CancellationToken.None));
        Assert.True(await HasLinkAsync(other.Tenant));

        // Deleting a copy leaves the secret it shared.
        var (keeper, keeperSecret) = await LinkedAsync();
        var practice = await SharingAsync(keeperSecret, keeper.Tenant);
        await SuspendAsync(owner, practice.Tenant);
        await DeletedAsync(await DeleteAsync(owner, practice.Tenant, Name, "Practice over"));
        Assert.False(await HasLinkAsync(practice.Tenant));
        Assert.NotNull(await secrets.ReadAsync(keeperSecret, CancellationToken.None));
        Assert.True(await HasLinkAsync(keeper.Tenant));
        // A secret that is already gone (an earlier run got that far) does not stop the deletion.
        var (late, lateSecret) = await LinkedAsync();
        await secrets.DeleteAsync(lateSecret, CancellationToken.None);
        await SuspendAsync(owner, late.Tenant);
        await DeletedAsync(await DeleteAsync(owner, late.Tenant, Name, "Contract over"));
        Assert.False(await TenantExistsAsync(late.Tenant));
    }

    [SkippableFact]
    public async Task Delete_needs_the_right_state_name_and_export()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var support = await OperatorClientAsync(OperatorRole.Support);
        var org = await OrgAsync(fx, emailOn: false);
        var wo = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Keep me", siteId = org.Site, type = "Corrective", priority = "Low" })));
        var key = await KeyOfAttachmentAsync(await AttachAsync(org.Admin, "WorkOrder", wo, "keep.bin"));
        var rows = await RowsOfAsync(org.Tenant);

        // An active client can't be deleted; nor by Support; nor one that doesn't exist.
        Assert.Equal(ConsoleClientEndpoints.DeleteOnlyStopped, await BadTitle(await DeleteAsync(owner, org.Tenant, Name, "Contract over")));
        Assert.Equal(HttpStatusCode.Forbidden, (await DeleteAsync(support, org.Tenant, Name, "Contract over")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DeleteAsync(owner, Guid.NewGuid(), Name, "Contract over")).StatusCode);

        await SuspendAsync(owner, org.Tenant);
        Assert.Equal(HttpStatusCode.Forbidden, (await DeleteAsync(support, org.Tenant, Name, "Contract over")).StatusCode);
        // The name has to match.
        Assert.Equal(ConsoleClientEndpoints.DeleteNameMismatch, await BadTitle(await DeleteAsync(owner, org.Tenant, "Loop Company", "Contract over")));
        Assert.Equal(ConsoleClientEndpoints.DeleteNameMismatch, await BadTitle(await DeleteAsync(owner, org.Tenant, null, "Contract over")));
        // An export from the last 30 days, or a reason.
        const string exportFirst = "Export the data first, or tick “Delete without an export” and give a reason.";
        Assert.Equal(exportFirst, ConsoleClientEndpoints.ExportFirst);
        Assert.Equal(exportFirst, await BadTitle(await DeleteAsync(owner, org.Tenant, Name)));
        Assert.Equal(exportFirst, await BadTitle(await DeleteAsync(owner, org.Tenant, Name, "   ")));
        await OldExportAsync(org.Tenant, TimeSpan.FromDays(31));
        Assert.Equal(exportFirst, await BadTitle(await DeleteAsync(owner, org.Tenant, Name)));
        // Another organization's recent export is not this one's.
        var stranger = await OrgAsync(fx, emailOn: false);
        await OldExportAsync(stranger.Tenant, TimeSpan.FromDays(1));
        Assert.Equal(exportFirst, await BadTitle(await DeleteAsync(owner, org.Tenant, Name)));
        Assert.Equal(ConsoleClientEndpoints.ReasonTooLong, await BadTitle(await DeleteAsync(owner, org.Tenant, Name, new string('r', ConsoleClientEndpoints.MaxReasonLength + 1))));
        // None of these removed anything.
        Assert.True(await TenantExistsAsync(org.Tenant));
        Assert.True(await FileExistsAsync(key));
        var stillThere = await RowsOfAsync(org.Tenant);
        Assert.All(rows.Where(kv => kv.Value > 0), kv => Assert.True(stillThere[kv.Key] > 0, kv.Key));
        Assert.DoesNotContain(await LogAsync(org.Tenant), e => e.Action is "ClientDeletionStarted" or "ClientDeleted");
        Assert.False(await DbAsync(fx, db => db.ClientDeletions.AnyAsync(x => x.ClientId == org.Tenant)));

        // With a reason it goes, and the reason is recorded.
        var deletionId = await DeletedAsync(await DeleteAsync(owner, org.Tenant, Name, "  The client keeps its own copy  "));
        var d = await RecordAsync(deletionId);
        Assert.Null(d.ExportId);
        Assert.Equal("The client keeps its own copy", d.SkippedExportReason);
        Assert.Equal("The client keeps its own copy", (await LogAsync(org.Tenant)).Single(e => e.Action == "ClientDeleted").Reason);
        Assert.Equal("The client keeps its own copy", (await LogAsync(org.Tenant)).Single(e => e.Action == "ClientDeletionStarted").Reason);
        Assert.False(await TenantExistsAsync(org.Tenant));
        Assert.False(await FileExistsAsync(key));
        Assert.Equal(HttpStatusCode.NotFound, (await DeleteAsync(owner, org.Tenant, Name, "again")).StatusCode);

        // Due for deletion counts too; an export finished 29 days ago (expired since) is recent enough, and it is the one recorded. A reason
        // given all the same goes in the operator log, not on the record (the export wasn't skipped).
        var due = await OrgAsync(fx, emailOn: false);
        var dueState = await DbAsync(fx, async db =>
        {
            var t = await db.Tenants.FirstAsync(x => x.Id == due.Tenant);
            t.SuspendedManually = true;
            t.SuspendedOn = Today.AddDays(-(SubscriptionRules.DeletionAfterDays + 2));
            await db.SaveChangesAsync();
            using var scope = fx.Factory!.Services.CreateScope();
            return await Subscriptions.ApplyAsync(scope.ServiceProvider, due.Tenant, DateTimeOffset.UtcNow, "CMX", null, CancellationToken.None);
        });
        Assert.Equal(SubscriptionState.DueForDeletion, dueState);
        await OldExportAsync(due.Tenant, TimeSpan.FromDays(40));
        var recent = await OldExportAsync(due.Tenant, TimeSpan.FromDays(29));
        var dueDeletion = await RecordAsync(await DeletedAsync(await DeleteAsync(owner, due.Tenant, Name, "Asked twice")));
        Assert.Equal(recent, dueDeletion.ExportId);
        Assert.Null(dueDeletion.SkippedExportReason);
        Assert.Equal("Asked twice", (await LogAsync(due.Tenant)).Single(e => e.Action == "ClientDeleted").Reason);
        Assert.False(await TenantExistsAsync(due.Tenant));
    }

    [SkippableFact]
    public async Task Erasing_is_all_or_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await org.Admin.PostAsJsonAsync("/api/assets", Asset(org.Site, "Stays")));
        var rows = await RowsOfAsync(org.Tenant);

        // A claim that fails: nothing is touched.
        var ran = false;
        Assert.False(await DbAsync(fx, db => OrganizationEraser.EraseAsync(db, org.Tenant, _ => Task.FromResult(false), CancellationToken.None,
            finish: _ => { ran = true; return Task.CompletedTask; })));
        Assert.False(ran);
        Assert.Equal(rows, await RowsOfAsync(org.Tenant));
        Assert.True(await TenantExistsAsync(org.Tenant));

        // A failure after every row was deleted, before the commit: everything is as it was.
        await Assert.ThrowsAsync<InvalidOperationException>(() => DbAsync(fx, db => OrganizationEraser.EraseAsync(db, org.Tenant, _ => Task.FromResult(true), CancellationToken.None,
            finish: async tk =>
            {
                Assert.False(await db.Tenants.AnyAsync(t => t.Id == org.Tenant, tk));
                throw new InvalidOperationException("Stopped before the commit.");
            })));
        Assert.Equal(rows, await RowsOfAsync(org.Tenant));
        Assert.True(await TenantExistsAsync(org.Tenant));
        await Ok(await org.Admin.GetAsync("/api/assets"));
    }

    [SkippableFact]
    public async Task Files_that_cant_be_deleted_are_counted()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var wo = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Stuck file", siteId = org.Site, type = "Corrective", priority = "Low" })));
        var stuck = await KeyOfAttachmentAsync(await AttachAsync(org.Admin, "WorkOrder", wo, "stuck.bin"));
        var goes = await KeyOfAttachmentAsync(await AttachAsync(org.Admin, "WorkOrder", wo, "goes.bin"));
        await SuspendAsync(owner, org.Tenant);

        fx.FailDeletesContaining = stuck;
        Guid deletionId;
        try { deletionId = await DeletedAsync(await DeleteAsync(owner, org.Tenant, Name, "Contract over")); }
        finally { fx.FailDeletesContaining = null; }

        // The rows are gone all the same; the file the storage refused stays, and the record says how many.
        Assert.False(await TenantExistsAsync(org.Tenant));
        Assert.DoesNotContain(await RowsOfAsync(org.Tenant), kv => kv.Value > 0);
        Assert.True(await FileExistsAsync(stuck));
        Assert.False(await FileExistsAsync(goes));
        Assert.Equal(1, (await RecordAsync(deletionId)).FilesNotDeleted);
    }

    [SkippableFact]
    public async Task Ireland_purge_is_marked_done()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var support = await OperatorClientAsync(OperatorRole.Support);
        var org = await OrgAsync(fx, emailOn: false);
        await SuspendAsync(owner, org.Tenant);
        var deletionId = await DeletedAsync(await DeleteAsync(owner, org.Tenant, Name, "Contract over"));
        var url = $"/api/operator/deletions/{deletionId}/ireland-purged";

        var waiting = (await Ok(await support.GetAsync("/api/operator/deletions"))).EnumerateArray().Single(e => Id(e) == deletionId);
        Assert.Equal(JsonValueKind.Null, waiting.GetProperty("irelandPurgedAt").ValueKind);

        // Only an Owner marks it, once.
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsync($"/api/operator/deletions/{Guid.NewGuid()}/ireland-purged", null)).StatusCode);
        var from = DateTimeOffset.UtcNow;
        await Ok(await owner.PostAsync(url, null));
        var to = DateTimeOffset.UtcNow;
        var d = await RecordAsync(deletionId);
        Assert.InRange(d.IrelandPurgedAt!.Value, from, to);
        Assert.Equal("Owner Person", d.IrelandPurgedBy);
        Assert.Equal(ConsoleClientEndpoints.AlreadyPurged, await BadTitle(await owner.PostAsync(url, null)));
        Assert.Equal(d.IrelandPurgedAt, (await RecordAsync(deletionId)).IrelandPurgedAt);

        var done = (await Ok(await support.GetAsync("/api/operator/deletions"))).EnumerateArray().Single(e => Id(e) == deletionId);
        Assert.Equal("Owner Person", done.GetProperty("irelandPurgedBy").GetString());
        Assert.Equal(d.IrelandPurgedAt, done.GetProperty("irelandPurgedAt").GetDateTimeOffset());
        var marked = (await LogAsync(org.Tenant)).Single(e => e.Action == "IrelandPurged");
        Assert.Equal(("Owner Person", Name), (marked.OperatorName, marked.ClientName));
        Assert.Contains(deletionId.ToString(), marked.Changes);
    }
    /// <summary>An Owner signed in on a second host whose database commands pass through <paramref name="interceptor"/>.</summary>
    private async Task<HttpClient> OwnerOnHostAsync(Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor interceptor)
    {
        var op = await OperatorAsync(fx, OperatorRole.Owner);
        await DbAsync(fx, db => db.Operators.Where(o => o.Id == op.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.LastTotpStep, (long?)null)));
        var host = fx.Factory!.WithWebHostBuilder(b => b.ConfigureServices(s => s.ConfigureDbContext<CmmsDbContext>(o => o.AddInterceptors(interceptor))));
        var c = host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        await Ok(await PasswordAsync(c, op.Email, OpPassword));
        await Ok(await c.PostAsJsonAsync("/api/operator/auth/code", new { code = Totp.Compute(op.Secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) }));
        return c;
    }

    /// <summary>The claim (<c>UPDATE … SET [t].[IsActive] = @p FROM [Tenants]</c>): the one write that holds the organization's row before its rows go.</summary>
    private const string ClaimMarker = "].[IsActive] = @";

    /// <summary>The row lock the console's saves of a client take before saving (<see cref="ConsoleClientEndpoints.SavedAsync"/>).</summary>
    private const string SaveLockMarker = "FROM [Tenants] WITH (UPDLOCK, ROWLOCK)";

    [SkippableFact]
    public async Task A_change_saved_after_the_delete_started_changes_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var worker = fx.Factory!.Services.GetRequiredService<ClientDeletionWorker>();
        Func<Task> before = () => Task.CompletedTask;
        var touch = new TouchOnce(() => before());
        var racing = await OwnerOnHostAsync(touch);

        // A reactivation (or a plan change) that read the client before its deletion started, and saves after the claim committed: 404, and
        // the client stays suspended and switched off while its rows go (its people can't sign in, its keys don't work).
        async Task RacedAsync(Func<Guid, Task<HttpResponseMessage>> change, string action)
        {
            var org = await OrgAsync(fx, emailOn: false);
            await SuspendAsync(owner, org.Tenant);
            var was = await DbAsync(fx, db => db.Tenants.AsNoTracking().SingleAsync(x => x.Id == org.Tenant));
            before = async () => await StartedAsync(await DeleteAsync(owner, org.Tenant, Name, "Contract over"));
            touch.Arm(SaveLockMarker);
            var r = await change(org.Tenant);
            Assert.True(touch.Fired, "the save was never seen");
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            Assert.Equal(ConsoleClientEndpoints.ClientNotFound, await Title(r));
            var t = await DbAsync(fx, db => db.Tenants.AsNoTracking().SingleAsync(x => x.Id == org.Tenant));
            Assert.Equal((false, SubscriptionState.Suspended, true, was.EndsOn, was.Kind), (t.IsActive, t.State, t.SuspendedManually, t.EndsOn, t.Kind));
            Assert.DoesNotContain(await LogAsync(org.Tenant), e => e.Action == action);
            Assert.Equal(1, await worker.RunOnceAsync(CancellationToken.None));
            Assert.False(await TenantExistsAsync(org.Tenant));
        }
        await RacedAsync(id => racing.PostAsJsonAsync($"/api/operator/clients/{id}/reactivate", new { reason = "Paid", noEnd = true }), "ClientReactivated");
        await RacedAsync(id => racing.PutAsJsonAsync($"/api/operator/clients/{id}/plan", new { kind = "Paid", endsOn = Today.AddDays(90) }), "PlanChanged");

        // Whatever else might write a client's dates or suspension while it is being deleted, the subscription cycle never brings it back.
        var late = await OrgAsync(fx, emailOn: false);
        await SuspendAsync(owner, late.Tenant);
        await StartedAsync(await DeleteAsync(owner, late.Tenant, Name, "Contract over"));
        // Dates that would make it Active again: no suspension, no end.
        await DbAsync(fx, db => db.Tenants.Where(x => x.Id == late.Tenant)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.SuspendedManually, false).SetProperty(x => x.Kind, PlanKind.Paid).SetProperty(x => x.EndsOn, (DateOnly?)null)));
        var lines = (await LogAsync(late.Tenant)).Count;
        using (var scope = fx.Factory!.Services.CreateScope())
            Assert.Equal(SubscriptionState.Suspended,
                await Subscriptions.ApplyAsync(scope.ServiceProvider, late.Tenant, DateTimeOffset.UtcNow, "CMX", null, CancellationToken.None));
        var lateRow = await DbAsync(fx, db => db.Tenants.AsNoTracking().SingleAsync(x => x.Id == late.Tenant));
        Assert.Equal((false, SubscriptionState.Suspended), (lateRow.IsActive, lateRow.State));
        Assert.Equal(lines, (await LogAsync(late.Tenant)).Count);
        Assert.Equal(1, await worker.RunOnceAsync(CancellationToken.None));
    }

    [SkippableFact]
    public async Task A_delete_that_loses_a_race_changes_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        Func<Task> before = () => Task.CompletedTask;
        var touch = new TouchOnce(() => before());
        var racing = await OwnerOnHostAsync(touch);

        // A reactivation saves between the checks and the claim (it clears the manual suspension first; the state follows after): 409.
        var org = await OrgAsync(fx, emailOn: false);
        var wo = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Raced", siteId = org.Site, type = "Corrective", priority = "Low" })));
        var key = await KeyOfAttachmentAsync(await AttachAsync(org.Admin, "WorkOrder", wo, "raced.bin"));
        await SuspendAsync(owner, org.Tenant);
        var rows = await RowsOfAsync(org.Tenant);
        var log = (await LogAsync(org.Tenant)).Count;
        before = () => DbAsync(fx, db => db.Tenants.Where(t => t.Id == org.Tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.SuspendedManually, false)));
        touch.Arm(ClaimMarker);
        var r = await DeleteAsync(racing, org.Tenant, Name, "Contract over");
        Assert.True(touch.Fired, "the claim was never seen");
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(ConsoleClientEndpoints.DeleteOnlyStopped, await Title(r));
        Assert.True(await TenantExistsAsync(org.Tenant));
        Assert.Equal(rows, await RowsOfAsync(org.Tenant));
        Assert.True(await FileExistsAsync(key));
        Assert.False(await DbAsync(fx, db => db.ClientDeletions.AnyAsync(d => d.ClientId == org.Tenant)));
        Assert.Equal(log, (await LogAsync(org.Tenant)).Count);

        // Another delete got there first: 404, and no second record.
        var gone = await OrgAsync(fx, emailOn: false);
        await SuspendAsync(owner, gone.Tenant);
        before = () => DbAsync(fx, db => OrganizationEraser.EraseAsync(db, gone.Tenant, _ => Task.FromResult(true), CancellationToken.None));
        touch.Arm(ClaimMarker);
        r = await DeleteAsync(racing, gone.Tenant, Name, "Contract over");
        Assert.True(touch.Fired, "the claim was never seen");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal(ConsoleClientEndpoints.ClientNotFound, await Title(r));
        Assert.False(await DbAsync(fx, db => db.ClientDeletions.AnyAsync(d => d.ClientId == gone.Tenant)));

        // Another delete started first and is still running (its record saved, its rows not yet gone): 404, and still one record.
        var going = await OrgAsync(fx, emailOn: false);
        await SuspendAsync(owner, going.Tenant);
        var first = Guid.Empty;
        before = () => DbAsync(fx, async db =>
        {
            var d = new ClientDeletion
            {
                ClientId = going.Tenant, ClientName = Name, Slug = "going", ClientCreatedAt = DateTimeOffset.UtcNow, DeletedAt = DateTimeOffset.UtcNow, DeletedBy = "Owner Person",
                Counts = "{}", DatabaseCopiesGoneBy = Today, LondonFileVersionsGoneBy = Today,
            };
            db.ClientDeletions.Add(d);
            await db.SaveChangesAsync();
            first = d.Id;
            return true;
        });
        touch.Arm(ClaimMarker);
        r = await DeleteAsync(racing, going.Tenant, Name, "Contract over");
        Assert.True(touch.Fired, "the claim was never seen");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal(ConsoleClientEndpoints.ClientNotFound, await Title(r));
        Assert.Equal([first], await DbAsync(fx, db => db.ClientDeletions.Where(d => d.ClientId == going.Tenant).Select(d => d.Id).ToListAsync()));
        Assert.True(await TenantExistsAsync(going.Tenant));
        // The deletion that got there first carries on.
        Assert.Equal(1, await fx.Factory!.Services.GetRequiredService<ClientDeletionWorker>().RunOnceAsync(CancellationToken.None));
        Assert.False(await TenantExistsAsync(going.Tenant));
    }

    [SkippableFact]
    public async Task An_export_asked_for_once_the_client_is_gone_leaves_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        await SuspendAsync(owner, org.Tenant);
        await StartedAsync(await DeleteAsync(owner, org.Tenant, Name, "Contract over"));

        // A request that was waiting for the organization's row when the delete started (its row is still there while the rows go) or
        // finished finds a deletion under way, or the organization gone, and saves nothing under its id.
        async Task AskAsync()
        {
            using var scope = fx.Factory!.Services.CreateScope();
            await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(org.Tenant, null, "CWorks", "CWorks"));
            Assert.Null((await OrganizationExports.RequestAsync(db, OrganizationExports.CWorks, CancellationToken.None)).Export);
            Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsync($"/api/operator/clients/{org.Tenant}/exports", null)).StatusCode);
        }
        await AskAsync();
        Assert.True(await TenantExistsAsync(org.Tenant));
        Assert.Equal(0, await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().CountAsync(e => e.TenantId == org.Tenant)));

        Assert.Equal(1, await fx.Factory!.Services.GetRequiredService<ClientDeletionWorker>().RunOnceAsync(CancellationToken.None));
        await AskAsync();
        Assert.DoesNotContain(await RowsOfAsync(org.Tenant), kv => kv.Value > 0);
    }

    // ---------------- Deletion certificate (0.30.0) ----------------

    private const string Verify = "/api/trust/verify";
    private static string CertificateUrl(Guid deletion) => $"/api/operator/deletions/{deletion}/certificate";

    /// <summary>A client suspended and deleted, the worker having finished: the deletion's id and the client's id.</summary>
    private async Task<(Guid Deletion, Guid Client)> FinishedAsync(HttpClient owner)
    {
        var org = await OrgAsync(fx, emailOn: false);
        await SuspendAsync(owner, org.Tenant);
        return (await DeletedAsync(await DeleteAsync(owner, org.Tenant, Name, "Contract over")), org.Tenant);
    }

    [SkippableFact]
    public async Task New_deletion_has_a_certificate_code()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var (id, _) = await FinishedAsync(owner);

        var code = (await RecordAsync(id)).CertificateCode;
        Assert.Matches(@"^[A-Z0-9]{4}(-[A-Z0-9]{4}){3}$", code); // set when the deletion completed, not on first open
        Assert.Equal(VerificationCodes.Normalise(code), code);
        Assert.Equal(code, (await Ok(await owner.GetAsync(CertificateUrl(id)))).GetProperty("code").GetString());
    }

    [SkippableFact]
    public async Task Unfinished_deletion_has_no_certificate()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        await SuspendAsync(owner, org.Tenant);
        var id = await StartedAsync(await DeleteAsync(owner, org.Tenant, Name, "Contract over")); // the worker hasn't run

        Assert.Null((await RecordAsync(id)).CertificateCode);
        var r = await owner.GetAsync(CertificateUrl(id));
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal("The deletion hasn't finished yet.", await Title(r));
        Assert.Null((await RecordAsync(id)).CertificateCode); // opening it gave it no code
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(CertificateUrl(Guid.NewGuid()))).StatusCode);

        // Even a code on an unfinished record never verifies.
        var planted = VerificationCodes.New();
        await DbAsync(fx, db => db.ClientDeletions.Where(d => d.Id == id).ExecuteUpdateAsync(s => s.SetProperty(d => d.CertificateCode, planted)));
        Assert.Equal(HttpStatusCode.NotFound, (await fx.Client().GetAsync($"{Verify}?code={planted}")).StatusCode);

        await fx.Factory!.Services.GetRequiredService<ClientDeletionWorker>().RunOnceAsync(CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync(CertificateUrl(id))).StatusCode);
    }

    [SkippableFact]
    public async Task Certificate_uses_the_completion_date()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var (id, client) = await FinishedAsync(owner);
        // The deletion was asked for earlier than it finished: the certificate dates the deletion by when the data went.
        var asked = DateTimeOffset.UtcNow.AddHours(-3);
        await DbAsync(fx, db => db.ClientDeletions.Where(d => d.Id == id).ExecuteUpdateAsync(s => s.SetProperty(d => d.DeletedAt, asked)));
        var d = await RecordAsync(id);

        var c = await Ok(await owner.GetAsync(CertificateUrl(id)));
        Assert.Equal(d.CompletedAt, c.GetProperty("deletedAt").GetDateTimeOffset());
        Assert.NotEqual(asked, c.GetProperty("deletedAt").GetDateTimeOffset());
        Assert.Equal(d.CompletedAt, c.GetProperty("londonFilesErasedAt").GetDateTimeOffset());
        Assert.Equal("CWorks", c.GetProperty("deletedBy").GetString());
        Assert.Equal(Name, c.GetProperty("clientName").GetString());
        Assert.Equal(client, c.GetProperty("clientId").GetGuid());
        Assert.Equal(d.ClientCreatedAt, c.GetProperty("createdAt").GetDateTimeOffset());
        Assert.False(c.GetProperty("exportUsed").GetBoolean());
        Assert.Equal("Contract over", c.GetProperty("skippedExportReason").GetString());
        Assert.Equal(d.LondonFileVersionsGoneBy, DateOnly.Parse(c.GetProperty("londonVersionsGoneBy").GetString()!));
        Assert.Equal(d.DatabaseCopiesGoneBy, DateOnly.Parse(c.GetProperty("databaseCopiesGoneBy").GetString()!));
        Assert.Equal(JsonValueKind.Object, c.GetProperty("counts").ValueKind);
        // Every field of the contract, and no more.
        Assert.Equal(["clientId", "clientName", "code", "counts", "createdAt", "databaseCopiesGoneBy", "deletedAt", "deletedBy", "exportUsed", "filesNotDeleted", "final",
            "irelandPurgedAt", "londonFilesErasedAt", "londonVersionsGoneBy", "skippedExportReason", "timeZone"], c.EnumerateObject().Select(p => p.Name).Order().ToArray());
    }

    [SkippableFact]
    public async Task Old_record_gets_a_code_on_open()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var support = await OperatorClientAsync(OperatorRole.Support);
        var (id, _) = await FinishedAsync(owner);
        await DbAsync(fx, db => db.ClientDeletions.Where(d => d.Id == id).ExecuteUpdateAsync(s => s.SetProperty(d => d.CertificateCode, (string?)null))); // a 0.29.x record
        Assert.Null((await RecordAsync(id)).CertificateCode);

        // Several opens at once all see the one code that was kept.
        var opened = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => (i % 2 == 0 ? owner : support).GetAsync(CertificateUrl(id))));
        var codes = new List<string>();
        foreach (var r in opened) codes.Add((await Ok(r)).GetProperty("code").GetString()!);
        Assert.Single(codes.Distinct());
        Assert.Equal(codes[0], (await RecordAsync(id)).CertificateCode);
        Assert.Equal(codes[0], (await Ok(await owner.GetAsync(CertificateUrl(id)))).GetProperty("code").GetString()); // and it stays
        Assert.Equal("deletion", (await Ok(await fx.Client().GetAsync($"{Verify}?code={codes[0]}"))).GetProperty("kind").GetString());
    }

    [SkippableFact]
    public async Task Certificate_provisional_until_purge_marked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var (id, _) = await FinishedAsync(owner);
        var before = await Ok(await owner.GetAsync(CertificateUrl(id)));
        Assert.False(before.GetProperty("final").GetBoolean());
        Assert.Equal(JsonValueKind.Null, before.GetProperty("irelandPurgedAt").ValueKind);
        var code = before.GetProperty("code").GetString();
        Assert.False((await Ok(await fx.Client().GetAsync($"{Verify}?code={code}"))).GetProperty("final").GetBoolean());

        await Ok(await owner.PostAsync($"/api/operator/deletions/{id}/ireland-purged", null));
        var after = await Ok(await owner.GetAsync(CertificateUrl(id)));
        Assert.True(after.GetProperty("final").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, after.GetProperty("irelandPurgedAt").ValueKind);
        Assert.Equal(code, after.GetProperty("code").GetString()); // the same code, now final
        Assert.True((await Ok(await fx.Client().GetAsync($"{Verify}?code={code}"))).GetProperty("final").GetBoolean());
    }

    [SkippableFact]
    public async Task Email_needs_owner_and_keeps_no_address()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var support = await OperatorClientAsync(OperatorRole.Support);
        var (id, client) = await FinishedAsync(owner);
        var url = $"{CertificateUrl(id)}/email";
        var to = Addr("auditor");

        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync(url, new { to })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fx.Client().PostAsJsonAsync(url, new { to })).StatusCode);
        foreach (var bad in new[] { "", "not an address", "a@b", "a@x.com; b@y.com" })
            Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(url, new { to = bad })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync($"{CertificateUrl(Guid.NewGuid())}/email", new { to })).StatusCode);
        Assert.Empty(fx.Emails.To(to));

        // An unfinished deletion has no certificate to send.
        var other = await OrgAsync(fx, emailOn: false);
        await SuspendAsync(owner, other.Tenant);
        var open = await StartedAsync(await DeleteAsync(owner, other.Tenant, Name, "Contract over"));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync($"{CertificateUrl(open)}/email", new { to })).StatusCode);
        await fx.Factory!.Services.GetRequiredService<ClientDeletionWorker>().RunOnceAsync(CancellationToken.None);

        await Ok(await owner.PostAsJsonAsync(url, new { to = $"  {to}  " }));
        // Until it is sent, the address lives in the outbox row alone.
        var queued = Assert.Single(await DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().AsNoTracking().Where(e => e.EventKey == "deletion.certificate" && e.ToAddress == to).ToListAsync()));
        Assert.Equal(Guid.Empty, queued.TenantId);
        var sender = fx.Factory!.Services.GetRequiredService<EmailSenderService>();
        while (await sender.RunOnceAsync() > 0) { }

        var code = (await RecordAsync(id)).CertificateCode!;
        var mail = Assert.Single(fx.Emails.To(to));
        Assert.Contains($"/trust/verify?code={code}", mail.Text);
        Assert.Contains(code, mail.Html);
        Assert.Contains(Name, mail.Text);
        Assert.DoesNotContain("30 days", mail.Text);
        Assert.Contains("about five weeks", mail.Text); // provisional: the Ireland copies are still to go
        Assert.Contains("the file copies kept in Ireland are still to be purged", mail.Text); // the files: database snapshots there expire on their own (A4)
        Assert.DoesNotContain("Ireland copies purged", mail.Text);
        Assert.Contains("provisional", mail.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("final certificate", mail.Text, StringComparison.OrdinalIgnoreCase); // no promise of a second e-mail
        // The e-mail is the recipient's only copy: every row of the certificate is in it.
        var rec = await RecordAsync(id);
        var cert = await Ok(await owner.GetAsync(CertificateUrl(id)));
        foreach (var row in new[] { "Client id: " + client, "Created:", "Deleted:", "Deleted by: CWorks", "No export: Contract over", "Records removed:", "London files erased:",
            "London old versions gone by: " + rec.LondonFileVersionsGoneBy.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture),
            "File copies in Ireland purged: Not yet", "Database backups gone by: " + rec.DatabaseCopiesGoneBy.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture), "Status: Provisional" })
            Assert.Contains(row, mail.Text);
        foreach (var kind in cert.GetProperty("counts").EnumerateObject().Where(k => k.Value.GetInt64() > 0))
            Assert.Contains($"{kind.Value.GetInt64():N0} {kind.Name}", mail.Text);

        // Sent: no row, log entry, record or text holds the address any more.
        var rows = await DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().AsNoTracking().Where(e => e.EventKey == "deletion.certificate").ToListAsync());
        Assert.DoesNotContain(rows, r => r.ToAddress == to);
        var sentRow = rows.Single(r => r.Id == queued.Id);
        Assert.Equal(EmailStatus.Sent, sentRow.Status);
        Assert.Equal("", sentRow.ToAddress);
        Assert.Null(sentRow.ToName);
        Assert.Null(sentRow.LastError);
        Assert.DoesNotContain(to, sentRow.Subject + sentRow.HtmlBody + sentRow.TextBody + sentRow.ReplyTo);
        var log = (await LogAsync(client)).Single(e => e.Action == "EmailedDeletionCertificate");
        Assert.Equal("Owner Person", log.OperatorName);
        Assert.Contains(id.ToString(), log.Changes);
        Assert.DoesNotContain(to, log.Changes + log.Reason + log.OperatorName + log.ClientName);
        Assert.DoesNotContain(to, await DbAsync(fx, async db => string.Concat(await db.OperatorLogEntries.AsNoTracking().Select(e => e.Changes + e.Reason).ToListAsync())));
        Assert.DoesNotContain(to, JsonSerializer.Serialize(await RecordAsync(id)));
    }

    [SkippableFact]
    public async Task A_failed_certificate_email_forgets_the_address_too()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var to = Addr("fail"); // the test sender rejects an address with "fail" in it, quoting the address in its error
        var id = await DbAsync(fx, async db =>
        {
            var row = new OutboundEmail { TenantId = Guid.Empty, EventKey = "deletion.certificate", ToAddress = to, ToName = "x", Subject = "s", HtmlBody = "h", TextBody = "t", Attempts = 4, Status = EmailStatus.Pending };
            db.OutboundEmails.Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        });
        while (await fx.Factory!.Services.GetRequiredService<EmailSenderService>().RunOnceAsync() > 0) { }
        var row = await DbAsync(fx, db => db.OutboundEmails.IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.Id == id));
        Assert.Equal(EmailStatus.Failed, row.Status);
        Assert.Equal("", row.ToAddress);
        Assert.DoesNotContain(to, row.LastError ?? "");
    }

    [SkippableFact]
    public async Task Verify_shows_deletion_summary()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var (id, _) = await FinishedAsync(owner);
        var d = await RecordAsync(id);
        var visitor = fx.Client();

        foreach (var typed in new[] { d.CertificateCode!, d.CertificateCode!.ToLowerInvariant(), d.CertificateCode.Replace("-", " ") })
        {
            var r = await visitor.GetAsync($"{Verify}?code={Uri.EscapeDataString(typed)}");
            Assert.Equal("no-store", r.Headers.CacheControl?.ToString());
            var v = await Ok(r);
            Assert.Equal(["clientName", "databaseCopiesGoneBy", "deletedAt", "final", "irelandPurgedAt", "kind", "timeZone"], v.EnumerateObject().Select(p => p.Name).Order().ToArray());
            Assert.Equal("deletion", v.GetProperty("kind").GetString());
            Assert.Equal(Name, v.GetProperty("clientName").GetString());
            Assert.Equal(d.CompletedAt, v.GetProperty("deletedAt").GetDateTimeOffset());
            Assert.False(v.GetProperty("final").GetBoolean());
            Assert.Equal(JsonValueKind.Null, v.GetProperty("irelandPurgedAt").ValueKind);
            Assert.Equal(d.DatabaseCopiesGoneBy, DateOnly.Parse(v.GetProperty("databaseCopiesGoneBy").GetString()!));
        }
        // Nothing else of the deletion is shown.
        var text = await (await visitor.GetAsync($"{Verify}?code={d.CertificateCode}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(d.ClientId.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(d.Slug, text);

        // A code that isn't one, or isn't a deletion's, is unknown.
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"{Verify}?code={VerificationCodes.New()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"{Verify}?code=%27%20OR%201%3D1--")).StatusCode);

        await Ok(await owner.PostAsync($"/api/operator/deletions/{id}/ireland-purged", null));
        var done = await Ok(await visitor.GetAsync($"{Verify}?code={d.CertificateCode}"));
        Assert.True(done.GetProperty("final").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, done.GetProperty("irelandPurgedAt").ValueKind);
    }

    [SkippableFact]
    public async Task Files_left_behind_keep_the_certificate_provisional()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var (id, _) = await FinishedAsync(owner);
        await Ok(await owner.PostAsync($"/api/operator/deletions/{id}/ireland-purged", null));
        Assert.True((await Ok(await owner.GetAsync(CertificateUrl(id)))).GetProperty("final").GetBoolean()); // purged, no files left: final

        await DbAsync(fx, db => db.ClientDeletions.Where(d => d.Id == id).ExecuteUpdateAsync(s => s.SetProperty(d => d.FilesNotDeleted, 2)));
        var c = await Ok(await owner.GetAsync(CertificateUrl(id)));
        Assert.False(c.GetProperty("final").GetBoolean());
        Assert.Equal(2, c.GetProperty("filesNotDeleted").GetInt32());
        Assert.Equal(JsonValueKind.Null, c.GetProperty("londonFilesErasedAt").ValueKind);
        var v = await Ok(await fx.Client().GetAsync($"{Verify}?code={c.GetProperty("code").GetString()}"));
        Assert.False(v.GetProperty("final").GetBoolean());
        Assert.DoesNotContain("filesNotDeleted", v.EnumerateObject().Select(p => p.Name)); // the verify fields stay as they were

        var to = Addr("auditor");
        await Ok(await owner.PostAsJsonAsync($"{CertificateUrl(id)}/email", new { to }));
        var sender = fx.Factory!.Services.GetRequiredService<EmailSenderService>();
        while (await sender.RunOnceAsync() > 0) { }
        var mail = Assert.Single(fx.Emails.To(to));
        Assert.Contains("2 files could not be erased", mail.Text);
        Assert.Contains("provisional", mail.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("data and files", mail.Text);
    }

    [SkippableFact]
    public async Task Email_dates_use_the_clients_time_zone()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var (id, _) = await FinishedAsync(owner);
        // 22:30 UTC on 10 Jan is 00:30 on 11 Jan in Cairo (UTC+2 in winter).
        var done = new DateTimeOffset(2027, 1, 10, 22, 30, 0, TimeSpan.Zero);
        await DbAsync(fx, db => db.ClientDeletions.Where(d => d.Id == id).ExecuteUpdateAsync(s => s.SetProperty(d => d.CompletedAt, done).SetProperty(d => d.TimeZone, "Africa/Cairo")));
        var to = Addr("auditor");
        await Ok(await owner.PostAsJsonAsync($"{CertificateUrl(id)}/email", new { to }));
        var sender = fx.Factory!.Services.GetRequiredService<EmailSenderService>();
        while (await sender.RunOnceAsync() > 0) { }
        var text = Assert.Single(fx.Emails.To(to)).Text;
        Assert.Contains("Deleted: 11 Jan 2027", text);
        Assert.DoesNotContain("Deleted: 10 Jan 2027", text);
    }
}
