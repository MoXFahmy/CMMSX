using System.Security.Cryptography;
using System.Text.Json;
using Amazon;
using Amazon.S3;
using Amazon.S3.Model;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Imports;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>The size limits of an uploaded 4CSQL backup (0.29.7).</summary>
public static class BackupLimits
{
    /// <summary>15 GB: larger files fail anyway (SQL Server Express restores at most 10 GB of data).</summary>
    public const long MaxBytes = 16_106_127_360;
    /// <summary>S3 parts: 100 MB (a 15 GB file is 150 parts).</summary>
    public const long S3PartSize = 100L * 1024 * 1024;
    /// <summary>Parts on the app's own disk: 16 MB, so one part is a short request.</summary>
    public const long DiskPartSize = 16L * 1024 * 1024;
    /// <summary>How long a signed link to send one part lasts.</summary>
    public static readonly TimeSpan LinkLife = TimeSpan.FromHours(1);

    /// <summary>Where one organization's backup is kept: <c>{tenantId}/{backupId}.bak</c>.</summary>
    public static string KeyOf(Guid tenantId, Guid backupId) => $"{tenantId}/{backupId}.bak";
}

/// <param name="UploadId">What the parts and the completion are sent under.</param>
/// <param name="PartSize">The size of every part but the last.</param>
public sealed record BackupUploadStart(string UploadId, long PartSize);

/// <param name="Number">1 to 10,000.</param>
/// <param name="ETag">What the store answered when it took the part.</param>
public sealed record BackupPart(int Number, string ETag);

/// <summary>The store refused an upload for a reason the person can fix by sending it again (a part missing or changed, an upload that's gone).</summary>
public sealed class BackupUploadException(string message) : Exception(message);

/// <summary>
/// Where uploaded 4CSQL backups live (0.29.7): the imports bucket when <c>Import:Bucket</c> is set (<see cref="S3BackupStore"/>), else the
/// app's own disk under <c>Import:LocalDir</c> (<see cref="DiskBackupStore"/>: local development and tests). The browser sends a file in parts
/// through the links <see cref="PartUrlsAsync"/> returns; the import machine downloads it again through <see cref="DownloadAsync"/>.
/// </summary>
public interface IBackupStore
{
    /// <summary>Opens a multipart upload for <paramref name="key"/> of <paramref name="bytes"/>.</summary>
    Task<BackupUploadStart> StartAsync(string key, long bytes, CancellationToken ct);
    /// <summary>One link per number, in order, that takes that part with a PUT; a link lasts <see cref="BackupLimits.LinkLife"/>.</summary>
    Task<IReadOnlyList<string>> PartUrlsAsync(string key, string uploadId, IReadOnlyList<int> numbers, CancellationToken ct);
    /// <summary>Joins the parts (in the order given) into the object. <see cref="BackupUploadException"/> when a part is missing or isn't the one sent.</summary>
    Task CompleteAsync(string key, string uploadId, IReadOnlyList<BackupPart> parts, CancellationToken ct);
    /// <summary>Throws away an unfinished upload and what it holds; never fails for one that's gone.</summary>
    Task AbortAsync(string key, string uploadId, CancellationToken ct);
    /// <summary>The object's size, or null when there is none.</summary>
    Task<long?> SizeAsync(string key, CancellationToken ct);
    /// <summary>Copies the object to the file at <paramref name="path"/>.</summary>
    Task DownloadAsync(string key, string path, CancellationToken ct);
    /// <summary>Removes the object; never fails for one that's gone.</summary>
    Task DeleteAsync(string key, CancellationToken ct);
}

/// <summary>
/// Backups in the imports bucket. The browser PUTs each part straight to S3 through a link this store signs (valid for one hour, for one
/// object and one part). On AWS the app signs with its task role; the bucket is private and encrypted.
/// </summary>
public sealed class S3BackupStore : IBackupStore, IDisposable
{
    private readonly Lazy<IAmazonS3> _s3;
    private readonly string _bucket;

    public S3BackupStore(IConfiguration config)
    {
        _bucket = config["Import:Bucket"] is { Length: > 0 } b ? b : throw new InvalidOperationException("Import:Bucket is required for the S3 backup store.");
        var s3Config = new AmazonS3Config();
        if (config["Storage:Region"] is { Length: > 0 } region) s3Config.RegionEndpoint = RegionEndpoint.GetBySystemName(region);
        // Made on first use, so an app that never touches a backup needs no credentials to start.
        _s3 = new Lazy<IAmazonS3>(() => new AmazonS3Client(s3Config));
    }

    public S3BackupStore(IAmazonS3 s3, string bucket)
    {
        _s3 = new Lazy<IAmazonS3>(s3);
        _bucket = bucket;
    }

    public async Task<BackupUploadStart> StartAsync(string key, long bytes, CancellationToken ct)
    {
        var started = await _s3.Value.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = _bucket, Key = key }, ct);
        return new BackupUploadStart(started.UploadId, BackupLimits.S3PartSize);
    }

    public Task<IReadOnlyList<string>> PartUrlsAsync(string key, string uploadId, IReadOnlyList<int> numbers, CancellationToken ct)
    {
        var expires = DateTime.UtcNow.Add(BackupLimits.LinkLife);
        IReadOnlyList<string> urls = numbers.Select(n => _s3.Value.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _bucket, Key = key, Verb = HttpVerb.PUT, Expires = expires, UploadId = uploadId, PartNumber = n, Protocol = Protocol.HTTPS,
        })).ToList();
        return Task.FromResult(urls);
    }

    public async Task CompleteAsync(string key, string uploadId, IReadOnlyList<BackupPart> parts, CancellationToken ct)
    {
        try
        {
            await _s3.Value.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
            {
                BucketName = _bucket, Key = key, UploadId = uploadId, PartETags = parts.Select(p => new PartETag(p.Number, p.ETag)).ToList(),
            }, ct);
        }
        catch (AmazonS3Exception e) when (e.ErrorCode is "InvalidPart" or "InvalidPartOrder" or "NoSuchUpload" or "EntityTooSmall")
        {
            throw new BackupUploadException(e.ErrorCode); // the code only: never what S3 said about the bucket
        }
    }

    public async Task AbortAsync(string key, string uploadId, CancellationToken ct)
    {
        try { await _s3.Value.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = _bucket, Key = key, UploadId = uploadId }, ct); }
        catch (AmazonS3Exception e) when (e.ErrorCode == "NoSuchUpload") { }
    }

    public async Task<long?> SizeAsync(string key, CancellationToken ct)
    {
        try { return (await _s3.Value.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = _bucket, Key = key }, ct)).ContentLength; }
        catch (AmazonS3Exception e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound) { return null; }
    }

    public async Task DownloadAsync(string key, string path, CancellationToken ct)
    {
        using var response = await _s3.Value.GetObjectAsync(new GetObjectRequest { BucketName = _bucket, Key = key }, ct);
        await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
        await response.ResponseStream.CopyToAsync(file, 1 << 20, ct);
    }

    public async Task DeleteAsync(string key, CancellationToken ct) =>
        await _s3.Value.DeleteObjectAsync(new DeleteObjectRequest { BucketName = _bucket, Key = key }, ct);

    public void Dispose()
    {
        if (_s3.IsValueCreated) _s3.Value.Dispose();
    }
}

/// <summary>
/// Backups on the app's own disk under <c>Import:LocalDir</c> (default <c>/data/imports</c>), for local development and tests, where there is no
/// imports bucket. The parts are sent through the app (<see cref="PutPartAsync"/>, the console's PUT route) into a staging folder next to the
/// object, and joined by <see cref="CompleteAsync"/>.
/// </summary>
public sealed class DiskBackupStore(IConfiguration config) : IBackupStore
{
    private readonly string _root = Path.GetFullPath(config["Import:LocalDir"] is { Length: > 0 } dir ? dir : "/data/imports");

    /// <summary>The object's file; a key that climbs out of the folder, or isn't a plain <c>folder/name</c>, is refused.</summary>
    private string PathOf(string key)
    {
        if (key.Contains('\\') || key.Split('/').Any(s => s is "" or "." or "..")) throw new ArgumentException("Not a backup key.", nameof(key));
        var full = Path.GetFullPath(Path.Combine(_root, key));
        return full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : throw new ArgumentException("Not a backup key.", nameof(key));
    }

    /// <summary>Where one upload's parts wait; the upload's id is one of our own (32 hex digits), never a path.</summary>
    private string StagingOf(string key, string uploadId) =>
        Guid.TryParseExact(uploadId, "N", out _) ? $"{PathOf(key)}.{uploadId}.parts" : throw new BackupUploadException("NoSuchUpload");

    private static string PartFile(string staging, int number) => Path.Combine(staging, $"{number:D5}.part");

    public Task<BackupUploadStart> StartAsync(string key, long bytes, CancellationToken ct)
    {
        var uploadId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(StagingOf(key, uploadId));
        return Task.FromResult(new BackupUploadStart(uploadId, BackupLimits.DiskPartSize));
    }

    /// <summary>The console's own PUT route for each part: <c>/api/operator/clients/{tenant}/data-import/backup/{backup}/parts/{n}</c>.</summary>
    public Task<IReadOnlyList<string>> PartUrlsAsync(string key, string uploadId, IReadOnlyList<int> numbers, CancellationToken ct)
    {
        var folder = key.Split('/')[0];
        var backup = Path.GetFileNameWithoutExtension(key.Split('/')[1]);
        IReadOnlyList<string> urls = numbers.Select(n => $"/api/operator/clients/{folder}/data-import/backup/{backup}/parts/{n}").ToList();
        return Task.FromResult(urls);
    }

    /// <summary>Keeps one part; its ETag (the SHA-256 of what was sent). A part larger than <see cref="BackupLimits.DiskPartSize"/> is refused.</summary>
    public async Task<string> PutPartAsync(string key, string uploadId, int number, Stream body, CancellationToken ct)
    {
        var staging = StagingOf(key, uploadId);
        if (!Directory.Exists(staging)) throw new BackupUploadException("NoSuchUpload");
        var file = PartFile(staging, number);
        var temp = $"{file}.{Guid.NewGuid():N}.tmp";
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
            {
                var buffer = new byte[1 << 20];
                long total = 0;
                int read;
                while ((read = await body.ReadAsync(buffer, ct)) > 0)
                {
                    total += read;
                    if (total > BackupLimits.DiskPartSize) throw new BackupUploadException("EntityTooLarge");
                    hash.AppendData(buffer.AsSpan(0, read));
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }
            File.Move(temp, file, overwrite: true); // a part sent again replaces the first
        }
        finally { File.Delete(temp); }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    public async Task CompleteAsync(string key, string uploadId, IReadOnlyList<BackupPart> parts, CancellationToken ct)
    {
        var staging = StagingOf(key, uploadId);
        if (!Directory.Exists(staging)) throw new BackupUploadException("NoSuchUpload");
        if (parts.Any(p => !File.Exists(PartFile(staging, p.Number)))) throw new BackupUploadException("InvalidPart");
        var path = PathOf(key);
        var temp = $"{path}.{uploadId}.tmp";
        try
        {
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
            {
                var buffer = new byte[1 << 20];
                foreach (var part in parts)
                {
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    await using (var input = new FileStream(PartFile(staging, part.Number), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true))
                    {
                        int read;
                        while ((read = await input.ReadAsync(buffer, ct)) > 0)
                        {
                            hash.AppendData(buffer.AsSpan(0, read));
                            await output.WriteAsync(buffer.AsMemory(0, read), ct);
                        }
                    }
                    if (!string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), part.ETag.Trim('"'), StringComparison.OrdinalIgnoreCase))
                        throw new BackupUploadException("InvalidPart");
                }
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
        Directory.Delete(staging, recursive: true);
    }

    public Task AbortAsync(string key, string uploadId, CancellationToken ct)
    {
        var staging = StagingOf(key, uploadId);
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        Prune(key);
        return Task.CompletedTask;
    }

    public Task<long?> SizeAsync(string key, CancellationToken ct) =>
        Task.FromResult(new FileInfo(PathOf(key)) is { Exists: true } f ? (long?)f.Length : null);

    public async Task DownloadAsync(string key, string path, CancellationToken ct)
    {
        await using var input = new FileStream(PathOf(key), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
        await input.CopyToAsync(output, 1 << 20, ct);
    }

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        File.Delete(PathOf(key));
        Prune(key);
        return Task.CompletedTask;
    }

    /// <summary>Removes the organization's folder once nothing is left in it.</summary>
    private void Prune(string key)
    {
        try { Directory.Delete(Path.GetDirectoryName(PathOf(key))!, recursive: false); }
        catch (IOException) { } // still holds another backup or an upload
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Where the app and the import machine keep uploaded 4CSQL backups (0.29.7).</summary>
public static class BackupStoreSetup
{
    /// <summary>The imports bucket when <c>Import:Bucket</c> is set, else the app's own disk (local development and tests).</summary>
    public static IServiceCollection AddBackupStore(this IServiceCollection services, IConfiguration config)
    {
        if (!string.IsNullOrWhiteSpace(config["Import:Bucket"]))
            services.AddSingleton<IBackupStore>(sp => new S3BackupStore(sp.GetRequiredService<IConfiguration>()));
        else services.AddSingleton<IBackupStore, DiskBackupStore>();
        return services;
    }
}

/// <summary>One backup object a client deletion has to remove; <paramref name="UploadId"/> only for an upload still unfinished.</summary>
public sealed record BackupToRemove(string Key, string? UploadId);

/// <summary>What a client deletion does about the client's 4CSQL backups (0.29.7).</summary>
public static class ClientBackups
{
    /// <summary>The objects to remove, read when the deletion starts (the rows that name them are gone by the time it finishes): every backup not yet removed.</summary>
    public static Task<List<BackupToRemove>> ToRemoveAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct) =>
        db.LegacyBackups.IgnoreQueryFilters().AsNoTracking().Where(b => b.TenantId == tenantId && b.Status != LegacyBackupStatus.Removed)
            .Select(b => new BackupToRemove(b.StorageKey, b.UploadId)).ToListAsync(ct);

    /// <summary>
    /// Ends the unfinished uploads and deletes the objects named by <paramref name="json"/> (what <see cref="ToRemoveAsync"/> saved), only those under
    /// the organization's own folder. Never throws: one the store refuses is logged by the organization's id and the exception's type (never the key)
    /// and counted. How many couldn't be removed.
    /// </summary>
    public static async Task<int> RemoveAsync(IBackupStore store, Guid tenantId, string? json, ILogger log, CancellationToken ct)
    {
        var items = json is null ? [] : JsonSerializer.Deserialize<List<BackupToRemove>>(json, JsonSerializerOptions.Web) ?? [];
        var failed = 0;
        foreach (var item in items)
        {
            if (!item.Key.StartsWith($"{tenantId}/", StringComparison.Ordinal) || item.Key.Contains('\\') || item.Key.Split('/').Contains("..")) { failed++; continue; }
            try
            {
                if (item.UploadId is not null) await store.AbortAsync(item.Key, item.UploadId, ct);
                await store.DeleteAsync(item.Key, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                failed++;
                log.LogWarning("Organization {TenantId}: a backup couldn't be removed ({Error})", tenantId, e.GetType().Name);
            }
        }
        return failed;
    }
}
