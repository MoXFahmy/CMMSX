using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Platform;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;
using static FourC.Cmms.Tests.OperatorAuthTests;

namespace FourC.Cmms.Tests;

/// <summary>
/// Uploading a 4CSQL backup (0.29.7): the console sends the file in parts, straight to the imports bucket (links the app signs) or, with no
/// bucket, to the app's own disk. These tests run the disk store end to end, and the S3 signing against a fake S3.
/// </summary>
public class BackupUploadTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Name = "Loop Co"; // what OrgAsync calls every organization
    private const long DiskPart = 16L * 1024 * 1024;

    private async Task<HttpClient> OwnerAsync() => await SignedInAsync(fx, await OperatorAsync(fx, OperatorRole.Owner));

    private static string Base(Guid client) => $"/api/operator/clients/{client}/data-import/backup";

    private IBackupStore Store => fx.Factory!.Services.GetRequiredService<IBackupStore>();

    private static byte[] Bytes(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    private static async Task<(Guid BackupId, string UploadId, long PartSize, int Parts)> StartAsync(HttpClient owner, Guid client, string fileName, long bytes)
    {
        var started = await Ok(await owner.PostAsJsonAsync(Base(client), new { fileName, bytes }));
        return (started.GetProperty("backupId").GetGuid(), started.GetProperty("uploadId").GetString()!, started.GetProperty("partSize").GetInt64(), started.GetProperty("parts").GetInt32());
    }

    /// <summary>Sends one part to the app's disk store through the link the app signed for it; the part's ETag.</summary>
    private static async Task<string> PutPartAsync(HttpClient owner, Guid client, Guid backup, int number, byte[] data)
    {
        var urls = await Ok(await owner.PostAsJsonAsync($"{Base(client)}/{backup}/parts", new { numbers = new[] { number } }));
        var url = urls.GetProperty("urls")[0].GetString()!;
        var put = await owner.PutAsync(url, new ByteArrayContent(data));
        return (await Ok(put)).GetProperty("etag").GetString()!;
    }

    private static Task<HttpResponseMessage> CompleteAsync(HttpClient owner, Guid client, Guid backup, IEnumerable<string> etags) =>
        owner.PostAsJsonAsync($"{Base(client)}/{backup}/complete", new { parts = etags.Select((e, i) => new { number = i + 1, etag = e }) });

    private Task<LegacyBackup> RowAsync(Guid backup) => DbAsync(fx, db => db.LegacyBackups.IgnoreQueryFilters().AsNoTracking().SingleAsync(b => b.Id == backup));

    private static string KeyOf(Guid client, Guid backup) => $"{client}/{backup}.bak";

    /// <summary>A whole upload of <paramref name="data"/> in the store's own part size; the backup's id.</summary>
    private static async Task<Guid> UploadAsync(HttpClient owner, Guid client, string fileName, byte[] data)
    {
        var (backup, _, partSize, parts) = await StartAsync(owner, client, fileName, data.Length);
        var etags = new List<string>();
        for (var n = 1; n <= parts; n++)
            etags.Add(await PutPartAsync(owner, client, backup, n, data.Skip((int)((n - 1) * partSize)).Take((int)partSize).ToArray()));
        await Ok(await CompleteAsync(owner, client, backup, etags));
        return backup;
    }

    private async Task<byte[]> ContentAsync(string key)
    {
        var path = Path.Combine(Path.GetTempPath(), $"cmx-backup-{Guid.NewGuid():N}.bak");
        try
        {
            await Store.DownloadAsync(key, path, CancellationToken.None);
            return await File.ReadAllBytesAsync(path);
        }
        finally { File.Delete(path); }
    }

    [SkippableFact]
    public async Task Disk_upload_round_trip()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var data = Bytes((int)(2 * DiskPart + 1234), seed: 7);

        var started = await Ok(await owner.PostAsJsonAsync(Base(org.Tenant), new { fileName = "MEG.bak", bytes = data.Length }));
        var backup = started.GetProperty("backupId").GetGuid();
        Assert.Equal(DiskPart, started.GetProperty("partSize").GetInt64());
        Assert.Equal(3, started.GetProperty("parts").GetInt32());
        Assert.False(string.IsNullOrEmpty(started.GetProperty("uploadId").GetString()));
        var row = await RowAsync(backup);
        Assert.Equal(LegacyBackupStatus.Uploading, row.Status);
        Assert.Equal(KeyOf(org.Tenant, backup), row.StorageKey);
        Assert.Equal(started.GetProperty("uploadId").GetString(), row.UploadId);

        var etags = new List<string>();
        for (var n = 1; n <= 3; n++) etags.Add(await PutPartAsync(owner, org.Tenant, backup, n, data.Skip((int)((n - 1) * DiskPart)).Take((int)DiskPart).ToArray()));
        var done = await CompleteAsync(owner, org.Tenant, backup, etags);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);

        row = await RowAsync(backup);
        Assert.Equal(LegacyBackupStatus.Ready, row.Status);
        Assert.Null(row.UploadId);
        Assert.NotNull(row.ReadyAt);
        Assert.Equal(data.Length, row.Bytes);
        Assert.Equal("MEG.bak", row.FileName);
        Assert.Equal(data.Length, await Store.SizeAsync(row.StorageKey, CancellationToken.None));
        var onDisk = await ContentAsync(row.StorageKey);
        Assert.True(data.AsSpan().SequenceEqual(onDisk), "the bytes on disk are the bytes that were sent");
        Assert.Contains("BackupUploaded", await DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == org.Tenant).Select(e => e.Action).ToListAsync()));
    }

    [SkippableFact]
    public async Task Upload_refuses_other_files()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);

        foreach (var (name, bytes) in new[] { ("backup.zip", 1000L), ("MEG.bak", 0L), ("MEG.bak", 16_106_127_360L + 1), ("", 1000L), ("MEG.bak.exe", 1000L) })
            {
            var refused = await owner.PostAsJsonAsync(Base(org.Tenant), new { fileName = name, bytes });
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Equal(LegacyImportTexts.ChooseBackup, JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
        }

        // The limits themselves are fine, whatever the case of the extension.
        await Ok(await owner.PostAsJsonAsync(Base(org.Tenant), new { fileName = "Upper.BAK", bytes = 16_106_127_360L }));
        Assert.Equal(1, await DbAsync(fx, db => db.LegacyBackups.IgnoreQueryFilters().CountAsync(b => b.TenantId == org.Tenant && b.Status == LegacyBackupStatus.Uploading)));
    }

    [SkippableFact]
    public async Task A_new_upload_replaces_an_unfinished_one()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var first = await StartAsync(owner, org.Tenant, "one.bak", 1000);
        await PutPartAsync(owner, org.Tenant, first.BackupId, 1, Bytes(500, 1));

        var second = await StartAsync(owner, org.Tenant, "two.bak", 2000);

        var old = await RowAsync(first.BackupId);
        Assert.Equal(LegacyBackupStatus.Removed, old.Status);
        Assert.NotNull(old.RemovedAt);
        Assert.Equal(LegacyBackupStatus.Uploading, (await RowAsync(second.BackupId)).Status);
        // Its upload is gone: more of it is refused, and so is finishing it.
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync($"{Base(org.Tenant)}/{first.BackupId}/parts", new { numbers = new[] { 2 } })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CompleteAsync(owner, org.Tenant, first.BackupId, ["x"])).StatusCode);
    }

    [SkippableFact]
    public async Task A_finished_upload_replaces_the_ready_one()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var first = await UploadAsync(owner, org.Tenant, "one.bak", Bytes(1000, 1));
        var second = await UploadAsync(owner, org.Tenant, "two.bak", Bytes(2000, 2));

        Assert.Equal(LegacyBackupStatus.Removed, (await RowAsync(first)).Status);
        Assert.Equal(LegacyBackupStatus.Ready, (await RowAsync(second)).Status);
        Assert.Null(await Store.SizeAsync(KeyOf(org.Tenant, first), CancellationToken.None));
        Assert.Equal(2000, await Store.SizeAsync(KeyOf(org.Tenant, second), CancellationToken.None));
    }

    [SkippableFact]
    public async Task Complete_with_a_wrong_size_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var (backup, _, _, _) = await StartAsync(owner, org.Tenant, "short.bak", 1000);
        var etag = await PutPartAsync(owner, org.Tenant, backup, 1, Bytes(999, 3)); // one byte short of what was announced

        var refused = await CompleteAsync(owner, org.Tenant, backup, [etag]);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(LegacyImportTexts.WrongSize, JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
        Assert.Equal(LegacyBackupStatus.Removed, (await RowAsync(backup)).Status);
        Assert.Null(await Store.SizeAsync(KeyOf(org.Tenant, backup), CancellationToken.None));
    }

    [SkippableFact]
    public async Task Complete_with_a_part_that_changed_is_refused_and_can_be_retried()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var (backup, _, _, _) = await StartAsync(owner, org.Tenant, "a.bak", 10);
        var etag = await PutPartAsync(owner, org.Tenant, backup, 1, Bytes(10, 4));

        Assert.Equal(HttpStatusCode.BadRequest, (await CompleteAsync(owner, org.Tenant, backup, ["not-the-etag"])).StatusCode);
        Assert.Equal(LegacyBackupStatus.Uploading, (await RowAsync(backup)).Status);
        Assert.Equal(HttpStatusCode.OK, (await CompleteAsync(owner, org.Tenant, backup, [etag])).StatusCode);
    }

    [SkippableFact]
    public async Task Support_cannot_upload()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var support = await SignedInAsync(fx, await OperatorAsync(fx, OperatorRole.Support));
        var org = await OrgAsync(fx, emailOn: false);
        var (backup, _, _, _) = await StartAsync(owner, org.Tenant, "a.bak", 10);

        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync(Base(org.Tenant), new { fileName = "a.bak", bytes = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync($"{Base(org.Tenant)}/{backup}/parts", new { numbers = new[] { 1 } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PutAsync($"{Base(org.Tenant)}/{backup}/parts/1", new ByteArrayContent(Bytes(10, 5)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync($"{Base(org.Tenant)}/{backup}/complete", new { parts = new[] { new { number = 1, etag = "x" } } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.DeleteAsync(Base(org.Tenant))).StatusCode);
        Assert.Equal(LegacyBackupStatus.Uploading, (await RowAsync(backup)).Status);
    }

    [SkippableFact]
    public async Task Remove_deletes_the_object()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var backup = await UploadAsync(owner, org.Tenant, "gone.bak", Bytes(5000, 6));
        Assert.Equal(5000, await Store.SizeAsync(KeyOf(org.Tenant, backup), CancellationToken.None));

        var removed = await owner.DeleteAsync(Base(org.Tenant));

        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Null(await Store.SizeAsync(KeyOf(org.Tenant, backup), CancellationToken.None));
        var row = await RowAsync(backup);
        Assert.Equal(LegacyBackupStatus.Removed, row.Status);
        Assert.NotNull(row.RemovedAt);
        Assert.Contains("BackupRemoved", await DbAsync(fx, db => db.OperatorLogEntries.AsNoTracking().Where(e => e.ClientId == org.Tenant).Select(e => e.Action).ToListAsync()));
        // Nothing left to remove.
        Assert.Equal(HttpStatusCode.NotFound, (await owner.DeleteAsync(Base(org.Tenant))).StatusCode);
    }

    [SkippableFact]
    public async Task A_backup_of_another_client_is_not_found()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var mine = await OrgAsync(fx, emailOn: false);
        var other = await OrgAsync(fx, emailOn: false);
        var (backup, _, _, _) = await StartAsync(owner, mine.Tenant, "a.bak", 10);

        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync($"{Base(other.Tenant)}/{backup}/parts", new { numbers = new[] { 1 } })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsync($"{Base(other.Tenant)}/{backup}/parts/1", new ByteArrayContent(Bytes(10, 5)))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CompleteAsync(owner, other.Tenant, backup, ["x"])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync(Base(Guid.NewGuid()), new { fileName = "a.bak", bytes = 10 })).StatusCode);
    }

    [SkippableFact]
    public async Task Deleting_a_client_removes_its_backup()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await OwnerAsync();
        var org = await OrgAsync(fx, emailOn: false);
        var ready = await UploadAsync(owner, org.Tenant, "ready.bak", Bytes(3000, 8));
        var other = await OrgAsync(fx, emailOn: false);
        var kept = await UploadAsync(owner, other.Tenant, "kept.bak", Bytes(100, 9));
        // The client's next upload is unfinished (one part sent), so its staging folder holds data too.
        var (unfinished, _, _, _) = await StartAsync(owner, org.Tenant, "next.bak", 4000);
        await PutPartAsync(owner, org.Tenant, unfinished, 1, Bytes(4000, 10));
        await Ok(await owner.PostAsJsonAsync($"/api/operator/clients/{org.Tenant}/suspend", new { reason = "Contract ended" }));
        var root = fx.Factory!.Services.GetRequiredService<IConfiguration>()["Import:LocalDir"]!;
        Assert.True(Directory.Exists(Path.Combine(root, org.Tenant.ToString())));

        var started = await owner.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/operator/clients/{org.Tenant}")
        { Content = JsonContent.Create(new { confirmName = Name, skipExportReason = "Contract over" }) });
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var deletion = (await Ok(started)).GetProperty("deletionId").GetGuid();
        Assert.Equal(1, await fx.Factory!.Services.GetRequiredService<ClientDeletionWorker>().RunOnceAsync(CancellationToken.None));

        Assert.Null(await Store.SizeAsync(KeyOf(org.Tenant, ready), CancellationToken.None));
        Assert.False(Directory.Exists(Path.Combine(root, org.Tenant.ToString())), "nothing of the client's backups is left on disk, unfinished uploads included");
        // Another client's backup is left alone, and what the record kept to find the backups by is cleared with the rest.
        Assert.Equal(100, await Store.SizeAsync(KeyOf(other.Tenant, kept), CancellationToken.None));
        var record = await DbAsync(fx, db => db.ClientDeletions.AsNoTracking().SingleAsync(d => d.Id == deletion));
        Assert.NotNull(record.CompletedAt);
        Assert.Null(record.BackupKeys);
    }

    // ---------------- S3 ----------------

    /// <summary>An <see cref="IAmazonS3"/> that records the calls the store makes and answers the ones it needs.</summary>
    public class FakeS3 : DispatchProxy
    {
        public List<(string Method, object?[] Args)> Calls { get; } = [];
        public List<GetPreSignedUrlRequest> Signed { get; } = [];
        public long ObjectLength { get; set; } = 1234;

        public static (IAmazonS3 S3, FakeS3 Fake) Create()
        {
            var proxy = Create<IAmazonS3, FakeS3>();
            return (proxy, (FakeS3)(object)proxy);
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var name = method!.Name;
            Calls.Add((name, args ?? []));
            switch (name)
            {
                case "GetPreSignedURL":
                    var request = (GetPreSignedUrlRequest)args![0]!;
                    Signed.Add(request);
                    return $"https://{request.BucketName}.s3.example/{request.Key}?partNumber={request.PartNumber}&uploadId={request.UploadId}&sig=1";
                case "InitiateMultipartUploadAsync": return Task.FromResult(new InitiateMultipartUploadResponse { UploadId = "upload-1" });
                case "CompleteMultipartUploadAsync": return Task.FromResult(new CompleteMultipartUploadResponse());
                case "AbortMultipartUploadAsync": return Task.FromResult(new AbortMultipartUploadResponse());
                case "DeleteObjectAsync": return Task.FromResult(new DeleteObjectResponse());
                case "GetObjectMetadataAsync": return Task.FromResult(new GetObjectMetadataResponse { ContentLength = ObjectLength });
            }
            throw new NotSupportedException($"{name} wasn't expected");
        }
    }

    [Fact]
    public async Task S3_part_links_expire_in_an_hour()
    {
        var (s3, fake) = FakeS3.Create();
        var store = new S3BackupStore(s3, "cmx-imports");
        var before = DateTime.UtcNow;

        var start = await store.StartAsync("t/b.bak", 250L * 1024 * 1024, CancellationToken.None);
        var urls = await store.PartUrlsAsync("t/b.bak", start.UploadId, [1, 3], CancellationToken.None);

        Assert.Equal("upload-1", start.UploadId);
        Assert.Equal(100L * 1024 * 1024, start.PartSize);
        Assert.Equal(2, urls.Count);
        Assert.Equal([1, 3], fake.Signed.Select(s => s.PartNumber).ToArray());
        foreach (var s in fake.Signed)
        {
            Assert.Equal(HttpVerb.PUT, s.Verb);
            Assert.Equal("cmx-imports", s.BucketName);
            Assert.Equal("t/b.bak", s.Key);
            Assert.Equal("upload-1", s.UploadId);
            Assert.Equal(Amazon.S3.Protocol.HTTPS, s.Protocol);
            Assert.InRange(s.Expires!.Value, before.AddMinutes(59), DateTime.UtcNow.AddMinutes(61));
        }
    }

    [Fact]
    public async Task S3_complete_abort_size_and_delete_use_the_bucket()
    {
        var (s3, fake) = FakeS3.Create();
        var store = new S3BackupStore(s3, "cmx-imports");

        await store.CompleteAsync("t/b.bak", "u1", [new BackupPart(1, "\"a\""), new BackupPart(2, "\"b\"")], CancellationToken.None);
        await store.AbortAsync("t/b.bak", "u1", CancellationToken.None);
        var size = await store.SizeAsync("t/b.bak", CancellationToken.None);
        await store.DeleteAsync("t/b.bak", CancellationToken.None);

        Assert.Equal(1234, size);
        var complete = (CompleteMultipartUploadRequest)fake.Calls.Single(c => c.Method == "CompleteMultipartUploadAsync").Args[0]!;
        Assert.Equal(("cmx-imports", "t/b.bak", "u1"), (complete.BucketName, complete.Key, complete.UploadId));
        Assert.Equal([1, 2], complete.PartETags.Select(p => p.PartNumber).ToArray());
        Assert.Equal(["\"a\"", "\"b\""], complete.PartETags.Select(p => p.ETag).ToArray());
        Assert.Equal("u1", ((AbortMultipartUploadRequest)fake.Calls.Single(c => c.Method == "AbortMultipartUploadAsync").Args[0]!).UploadId);
        Assert.Equal("t/b.bak", ((DeleteObjectRequest)fake.Calls.Single(c => c.Method == "DeleteObjectAsync").Args[0]!).Key);
    }
}

/// <summary>The imports bucket is set (0.29.7): the app's own security policy lets the browser send the file there, and there is no disk route.</summary>
public sealed class BackupBucketFixture : ApiFixture
{
    protected override void Configure(IWebHostBuilder b)
    {
        b.UseSetting("Import:Bucket", "cmx-imports-test");
        b.UseSetting("Storage:Region", "eu-west-2");
    }
}

public class BackupUploadCspTests(BackupBucketFixture fx) : IClassFixture<BackupBucketFixture>
{
    [SkippableFact]
    public async Task Csp_allows_the_imports_bucket_when_set()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var expected = SecurityHeaders.ContentSecurityPolicy.Replace("connect-src 'self';", "connect-src 'self' https://cmx-imports-test.s3.eu-west-2.amazonaws.com;");
        Assert.NotEqual(SecurityHeaders.ContentSecurityPolicy, expected);

        // Every page, not only the console's.
        foreach (var path in new[] { "/api/health", "/", "/operator", "/api/auth/me" })
        {
            var r = await fx.Client().GetAsync(path);
            Assert.Equal(expected, string.Join(",", r.Headers.GetValues("Content-Security-Policy")));
        }
    }

    [SkippableFact]
    public async Task The_part_route_exists_only_for_the_disk_store()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var owner = await SignedInAsync(fx, await OperatorAsync(fx, OperatorRole.Owner));
        var org = await OrgAsync(fx, emailOn: false);

        var put = await owner.PutAsync($"/api/operator/clients/{org.Tenant}/data-import/backup/{Guid.NewGuid()}/parts/1", new ByteArrayContent([1, 2, 3]));

        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.IsType<S3BackupStore>(fx.Factory!.Services.GetRequiredService<IBackupStore>());
    }
}
