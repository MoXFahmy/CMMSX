using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;

namespace FourC.Cmms.Tests;

/// <summary>
/// Deleting a client in the background (0.29.7): the console's Delete saves the deletion record and answers at once; <see cref="ClientDeletionWorker"/>
/// then removes the rows in small batches (<see cref="OrganizationEraser.EraseInBatchesAsync"/>), each its own transaction, then the files, then
/// completes the record. An interrupted delete resumes, other clients keep saving meanwhile, and trees deeper than a batch go.
/// </summary>
public class ClientDeletionWorkerTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Name = "Loop Co"; // what OrgAsync calls every organization

    private ClientDeletionWorker Worker => fx.Factory!.Services.GetRequiredService<ClientDeletionWorker>();
    private IFileStorage Storage => fx.Factory!.Services.GetRequiredService<IFileStorage>();

    private async Task<HttpClient> OwnerAsync() => await SignedInAsync(fx, await OperatorAsync(fx, OperatorRole.Owner));

    private static Task<HttpResponseMessage> DeleteAsync(HttpClient c, Guid client) =>
        c.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/operator/clients/{client}") { Content = JsonContent.Create(new { confirmName = Name, skipExportReason = "Contract over" }) });

    private static async Task<Guid> StartedAsync(HttpResponseMessage r)
    {
        Assert.True(r.StatusCode == HttpStatusCode.Accepted, $"expected 202, got {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return (await Ok(r)).GetProperty("deletionId").GetGuid();
    }

    private static async Task SuspendAsync(HttpClient owner, Guid client) =>
        await Ok(await owner.PostAsJsonAsync($"/api/operator/clients/{client}/suspend", new { reason = "Contract ended" }));

    private static object WorkOrder(Guid site, string title) => new { title, siteId = site, type = "Corrective", priority = "Low" };

    /// <summary>A work order with a file attached; the file's place in the storage.</summary>
    private async Task<string> WorkWithFileAsync(Loop.Org org)
    {
        var wo = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", WorkOrder(org.Site, "Fix the line"))));
        using var form = new MultipartFormDataContent { { new StringContent("WorkOrder"), "entityType" }, { new StringContent(wo.ToString()), "entityId" } };
        var file = new ByteArrayContent("a photo"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "files", "photo.bin");
        var attachment = (await Ok(await org.Admin.PostAsync("/api/attachments", form)))[0].GetProperty("id").GetGuid();
        return await DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().Where(a => a.Id == attachment).Select(a => a.StorageKey).SingleAsync());
    }

    private async Task<bool> FileExistsAsync(string key)
    {
        await using var s = await Storage.OpenReadAsync(key);
        return s is not null;
    }

    /// <summary>The organization's rows by table (deleted records included; empty when none is left), read on a connection of its own.</summary>
    private Task<Dictionary<string, int>> CountsAsync(Guid tenant) => DbAsync(fx, db => OrganizationEraser.CountsAsync(db, tenant, CancellationToken.None));

    private Task<bool> TenantExistsAsync(Guid tenant) => DbAsync(fx, db => db.Tenants.AnyAsync(t => t.Id == tenant));

    private Task<ClientDeletion> RecordAsync(Guid id) => DbAsync(fx, db => db.ClientDeletions.AsNoTracking().SingleAsync(d => d.Id == id));

    private Task<string[]> ActionsAsync(Guid client) => DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking()
        .Where(e => e.ClientId == client && e.Action != "SubscriptionStateChanged").OrderBy(e => e.At).Select(e => e.Action).ToArrayAsync());

    [SkippableFact]
    public async Task Delete_answers_at_once_and_finishes_in_the_background()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var key = await WorkWithFileAsync(org);
        await SuspendAsync(owner, org.Tenant);
        var before = await CountsAsync(org.Tenant);

        var from = DateTimeOffset.UtcNow;
        var deletionId = await StartedAsync(await DeleteAsync(owner, org.Tenant));

        // At once: the record says what there is to delete; nothing is deleted yet.
        var d = await RecordAsync(deletionId);
        Assert.Null(d.CompletedAt);
        Assert.Equal(before.Values.Sum(), d.RowsTotal);
        Assert.Equal(0, d.RowsDeleted);
        Assert.Contains(key, JsonSerializer.Deserialize<List<string>>(d.FileKeys!)!);
        Assert.Equal(before, await CountsAsync(org.Tenant));
        Assert.True(await TenantExistsAsync(org.Tenant));
        Assert.True(await FileExistsAsync(key));
        Assert.Equal(["ClientSuspended", "ClientDeletionStarted"], await ActionsAsync(org.Tenant));

        // The console treats it as gone: not listed, no page, nothing more can be done to it (a second delete makes no second record).
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/operator/clients/{org.Tenant}")).StatusCode);
        Assert.DoesNotContain((await Ok(await owner.GetAsync("/api/operator/clients"))).EnumerateArray(), c => Id(c) == org.Tenant);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/reactivate", new { reason = "Paid", noEnd = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsJsonAsync($"/api/operator/clients/{org.Tenant}/plan",
            new { kind = "Paid", startsOn = (DateOnly?)null, endsOn = (DateOnly?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsync($"/api/operator/clients/{org.Tenant}/exports", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DeleteAsync(owner, org.Tenant)).StatusCode);
        Assert.Equal(1, await DbAsync(fx, db => db.ClientDeletions.CountAsync(x => x.ClientId == org.Tenant)));
        Assert.Equal(before, await CountsAsync(org.Tenant));
        // The Deletions list shows it under way.
        var running = (await Ok(await owner.GetAsync("/api/operator/deletions"))).EnumerateArray().Single(e => Id(e) == deletionId);
        Assert.Equal(JsonValueKind.Null, running.GetProperty("completedAt").ValueKind);
        Assert.Equal(d.RowsTotal, running.GetProperty("rowsTotal").GetInt64());
        Assert.Equal(0, running.GetProperty("rowsDeleted").GetInt64());
        Assert.False(running.TryGetProperty("fileKeys", out _));

        // The worker finishes it: rows, organization, files, then the record and the log line.
        Assert.Equal(1, await Worker.RunOnceAsync(CancellationToken.None));
        var to = DateTimeOffset.UtcNow;
        d = await RecordAsync(deletionId);
        Assert.InRange(d.CompletedAt!.Value, from, to);
        Assert.Equal(d.RowsTotal, d.RowsDeleted);
        Assert.Null(d.FileKeys);
        Assert.Equal(0, d.FilesNotDeleted);
        Assert.Empty(await CountsAsync(org.Tenant));
        Assert.False(await TenantExistsAsync(org.Tenant));
        Assert.False(await FileExistsAsync(key));
        Assert.Equal(["ClientSuspended", "ClientDeletionStarted", "ClientDeleted"], await ActionsAsync(org.Tenant));
        var done = (await Ok(await owner.GetAsync("/api/operator/deletions"))).EnumerateArray().Single(e => Id(e) == deletionId);
        Assert.Equal(d.CompletedAt, done.GetProperty("completedAt").GetDateTimeOffset());
        Assert.Equal(d.RowsTotal, done.GetProperty("rowsDeleted").GetInt64());

        // Nothing is left to do.
        Assert.Equal(0, await Worker.RunOnceAsync(CancellationToken.None));
        Assert.Equal(["ClientSuspended", "ClientDeletionStarted", "ClientDeleted"], await ActionsAsync(org.Tenant));
    }

    [SkippableFact]
    public async Task The_dates_count_from_the_day_the_delete_completes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        const string zone = "Pacific/Kiritimati"; // UTC+14: its day is seldom UTC's
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, async db =>
        {
            var t = await db.Tenants.FirstAsync(x => x.Id == org.Tenant);
            t.Settings.TimeZone = zone;
            return await db.SaveChangesAsync();
        });
        await SuspendAsync(owner, org.Tenant);
        var id = await StartedAsync(await DeleteAsync(owner, org.Tenant));

        // When asked for, the record counts from the organization's today and keeps its time zone (its row goes before the record completes).
        var asked = await RecordAsync(id);
        Assert.Equal(zone, asked.TimeZone);
        var askedDay = SubscriptionRules.Today(zone, asked.DeletedAt);
        Assert.Equal(askedDay.AddDays(365), asked.DatabaseCopiesGoneBy);
        Assert.Equal(askedDay.AddDays(90), asked.LondonFileVersionsGoneBy);

        // Asked for three days ago (the record as the console wrote it then), and only finished now: the copies age out from today.
        await DbAsync(fx, db => db.ClientDeletions.Where(x => x.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.DeletedAt, asked.DeletedAt.AddDays(-3))
            .SetProperty(x => x.DatabaseCopiesGoneBy, asked.DatabaseCopiesGoneBy.AddDays(-3))
            .SetProperty(x => x.LondonFileVersionsGoneBy, asked.LondonFileVersionsGoneBy.AddDays(-3))));
        Assert.Equal(1, await Worker.RunOnceAsync(CancellationToken.None));
        var d = await RecordAsync(id);
        var completedDay = SubscriptionRules.Today(zone, d.CompletedAt!.Value);
        Assert.Equal(completedDay.AddDays(365), d.DatabaseCopiesGoneBy);
        Assert.Equal(completedDay.AddDays(90), d.LondonFileVersionsGoneBy);
        Assert.Equal(asked.DeletedAt.AddDays(-3), d.DeletedAt); // when it was asked for stays
    }

    [SkippableFact]
    public async Task An_interrupted_delete_resumes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var key = await WorkWithFileAsync(org);
        await SuspendAsync(owner, org.Tenant);
        var before = (await CountsAsync(org.Tenant)).Values.Sum();
        var deletionId = await StartedAsync(await DeleteAsync(owner, org.Tenant));

        // The server stops after the first table: its rows are gone (saved), the rest are not, the organization is still there.
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DbAsync(fx, async db =>
        {
            await OrganizationEraser.EraseInBatchesAsync(db, org.Tenant, ClientDeletionWorker.BatchSize, _ => { stop.Cancel(); return Task.CompletedTask; }, stop.Token);
            return true;
        }));
        var left = (await CountsAsync(org.Tenant)).Values.Sum();
        Assert.InRange(left, 1, before - 1);
        Assert.True(await TenantExistsAsync(org.Tenant));
        Assert.True(await FileExistsAsync(key));
        Assert.Null((await RecordAsync(deletionId)).CompletedAt);

        // The next run (after a restart) finishes it, once.
        Assert.Equal(1, await Worker.RunOnceAsync(CancellationToken.None));
        Assert.Empty(await CountsAsync(org.Tenant));
        Assert.False(await TenantExistsAsync(org.Tenant));
        Assert.False(await FileExistsAsync(key));
        var d = await RecordAsync(deletionId);
        Assert.NotNull(d.CompletedAt);
        Assert.Equal(d.RowsTotal, d.RowsDeleted);
        Assert.Equal(0, await Worker.RunOnceAsync(CancellationToken.None));
        Assert.Single(await ActionsAsync(org.Tenant), a => a == "ClientDeleted");

        // A server that stopped once the organization's row was gone, before its files and the record: the next run does those.
        var late = await OrgAsync(fx, emailOn: false);
        var lateKey = await WorkWithFileAsync(late);
        await SuspendAsync(owner, late.Tenant);
        var lateId = await StartedAsync(await DeleteAsync(owner, late.Tenant));
        await DbAsync(fx, async db =>
        {
            await OrganizationEraser.EraseInBatchesAsync(db, late.Tenant, ClientDeletionWorker.BatchSize, _ => Task.CompletedTask, CancellationToken.None);
            return true;
        });
        Assert.False(await TenantExistsAsync(late.Tenant));
        Assert.True(await FileExistsAsync(lateKey));
        Assert.Equal(1, await Worker.RunOnceAsync(CancellationToken.None));
        Assert.False(await FileExistsAsync(lateKey));
        var lateRecord = await RecordAsync(lateId);
        Assert.NotNull(lateRecord.CompletedAt);
        Assert.Null(lateRecord.FileKeys);
        Assert.Equal(["ClientSuspended", "ClientDeletionStarted", "ClientDeleted"], await ActionsAsync(late.Tenant));
    }

    [SkippableFact]
    public async Task Another_client_can_save_while_a_delete_runs()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        for (var i = 0; i < 3; i++) await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", WorkOrder(org.Site, $"Work {i}")));
        var other = await OrgAsync(fx, emailOn: false);
        var total = (await CountsAsync(org.Tenant)).Values.Sum();
        var otherBefore = await CountsAsync(other.Tenant);

        long gone = 0;
        var batches = 0;
        await DbAsync(fx, async db =>
        {
            await OrganizationEraser.EraseInBatchesAsync(db, org.Tenant, batchSize: 10, async n =>
            {
                batches++;
                gone += n;
                Assert.InRange(n, 1, 10);
                if (batches > 3) return;
                // Each batch is saved before the next starts: another connection already sees its rows gone.
                Assert.Equal(total - gone, (await CountsAsync(org.Tenant)).Values.Sum());
                // And another client saves meanwhile without waiting for the delete (a lock held across batches would stop it here).
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await Ok(await other.Admin.PostAsJsonAsync("/api/work-orders", WorkOrder(other.Site, $"Saved during batch {batches}"), limit.Token));
            }, CancellationToken.None);
            return true;
        });

        Assert.True(batches > 3, $"only {batches} batches");
        Assert.Equal(total, gone);
        Assert.Empty(await CountsAsync(org.Tenant));
        Assert.False(await TenantExistsAsync(org.Tenant));
        // The other client lost nothing and kept its three saves.
        var otherAfter = await CountsAsync(other.Tenant);
        Assert.Equal(otherBefore.GetValueOrDefault("WorkOrder") + 3, otherAfter["WorkOrder"]);
        Assert.All(otherBefore, kv => Assert.True(otherAfter.GetValueOrDefault(kv.Key) >= kv.Value, $"{kv.Key}: {otherAfter.GetValueOrDefault(kv.Key)} < {kv.Value}"));
    }

    [SkippableFact]
    public async Task Trees_are_deleted_in_batches()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        const int depth = 8, batch = 3; // a chain deeper than a batch: a batch would otherwise remove a parent whose child is still there

        async Task GrowAsync(Loop.Org o)
        {
            var parent = o.Location;
            for (var i = 0; i < depth; i++)
                parent = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/locations",
                    new { siteId = o.Site, parentId = parent, code = $"T{i}", name = $"Level {i}", type = "Room", criticality = "Medium", isActive = true })));
            Guid? asset = null;
            for (var i = 0; i < depth; i++)
                asset = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/assets",
                    new { name = $"Part {i}", siteId = o.Site, parentAssetId = asset, status = "Active", criticality = "High", warrantyType = "None" })));
            Guid? centre = null;
            for (var i = 0; i < depth; i++)
                centre = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/cost-centres", new { code = $"CC{i}", name = $"Centre {i}", parentId = centre, siteId = (Guid?)null, isActive = true })));
        }
        Task<(int Locations, int Assets, int Centres)> LinksAsync(Guid tenant) => DbAsync(fx, async db => (
            await db.Locations.IgnoreQueryFilters().CountAsync(l => l.TenantId == tenant && l.ParentId != null),
            await db.Assets.IgnoreQueryFilters().CountAsync(a => a.TenantId == tenant && a.ParentAssetId != null),
            await db.CostCentres.IgnoreQueryFilters().CountAsync(c => c.TenantId == tenant && c.ParentId != null)));

        var org = await OrgAsync(fx, emailOn: false);
        await GrowAsync(org);
        var other = await OrgAsync(fx, emailOn: false);
        await GrowAsync(other);
        var otherLinks = await LinksAsync(other.Tenant);
        Assert.Equal((depth, depth - 1, depth - 1), otherLinks);
        var otherBefore = await CountsAsync(other.Tenant);

        await DbAsync(fx, async db =>
        {
            await OrganizationEraser.EraseInBatchesAsync(db, org.Tenant, batch, n => { Assert.InRange(n, 1, batch); return Task.CompletedTask; }, CancellationToken.None);
            return true;
        });

        Assert.Empty(await CountsAsync(org.Tenant));
        Assert.False(await TenantExistsAsync(org.Tenant));
        // The other organization's trees keep every row and every link.
        Assert.Equal(otherBefore, await CountsAsync(other.Tenant));
        Assert.Equal(otherLinks, await LinksAsync(other.Tenant));
    }
}
