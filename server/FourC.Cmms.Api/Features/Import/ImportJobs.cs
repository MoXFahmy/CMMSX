using System.Text.Json;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Import;

/// <summary>Background imports (0.26.0): queuing an upload, claiming the next job, progress and jobs left behind by a restart.</summary>
public static class ImportJobs
{
    /// <summary>The longest error a job keeps (its column's size).</summary>
    public const int MaxError = 1000;

    public const long MaxBytes = 25 * 1024 * 1024;
    public const string ChooseFile = "Choose a file of up to 25 MB.";
    public const string Restarted = "The server restarted during this import. Nothing was saved. Try again.";
    public const string Broke = "Something went wrong during this import. Nothing was saved.";
    public const string FileGone = "This file is no longer kept.";
    /// <summary>A running job whose heartbeat is older than this was left behind by a server that stopped.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromMinutes(2);

    public sealed record Access(IReadOnlyList<Guid>? SiteIds, IReadOnlyList<string>? BranchPaths);

    /// <summary>The uploaded file of a form post (<c>file</c>), refused when it is missing, empty or over the limit.</summary>
    public static async Task<IFormFile> FileOfAsync(HttpRequest req, CancellationToken ct)
    {
        if (!req.HasFormContentType) throw new DomainException(ChooseFile);
        var form = await req.ReadFormAsync(ct);
        var file = form.Files.GetFile("file");
        if (file is null || file.Length == 0 || file.Length > MaxBytes) throw new DomainException(ChooseFile);
        return file;
    }

    /// <summary>Checks the upload (size, readable, row limits), keeps the file and queues the job as the person asking; the job's id.</summary>
    public static async Task<Guid> QueueAsync(HttpRequest req, CmmsDbContext db, ITenantContext ctx, IFileStorage storage, bool save, CancellationToken ct) =>
        await QueueAsync(await FileOfAsync(req, ct), db, ctx.UserId, ctx.UserName, Translator.CurrentLanguage, new Access(ctx.SiteIds, ctx.BranchPaths), save, storage, ct);

    /// <summary>
    /// Checks the file (size, readable, row limits), keeps it and queues the job for <paramref name="db"/>'s organization, to run as
    /// <paramref name="userId"/> (null for CWorks: the console's imports, which e-mail nobody), with <paramref name="access"/>; the job's id.
    /// </summary>
    public static async Task<Guid> QueueAsync(IFormFile file, CmmsDbContext db, Guid? userId, string? userName, string language, Access access, bool save,
        IFileStorage storage, CancellationToken ct)
    {
        if (file.Length == 0 || file.Length > MaxBytes) throw new DomainException(ChooseFile);
        byte[] bytes;
        await using (var s = file.OpenReadStream()) { using var m = new MemoryStream(); await s.CopyToAsync(m, ct); bytes = m.ToArray(); }
        // A little past the limit, so a file just over it gets the exact count; a huge one is refused while it's read.
        var book = SpreadsheetReader.Read(new MemoryStream(bytes), file.FileName, ImportRun.MaxRowsPerFile + 1_000);
        var rows = ImportRun.CheckLimits(book);
        var name = Path.GetFileName(file.FileName) is { Length: > 0 } n ? n[..Math.Min(n.Length, 200)] : "import.xlsx";
        var job = new ImportJob
        {
            Id = Guid.CreateVersion7(), FileName = name, Save = save, Status = ImportJobStatus.Queued, UserId = userId, UserName = userName,
            Language = language, AccessJson = JsonSerializer.Serialize(access), CreatedAt = DateTimeOffset.UtcNow,
            RowsTotal = rows,
        };
        job.StorageKey = $"{db.CurrentTenantId}/imports/{job.Id}/{SafeName(name)}";
        await using (var m = new MemoryStream(bytes)) await storage.SaveAsync(job.StorageKey, m, ct);
        db.ImportJobs.Add(job);
        await Housekeeping.SaveOrRemoveFileAsync(storage, job.StorageKey, () => db.SaveChangesAsync(ct), ct);
        return job.Id;
    }

    /// <summary>The problems workbook of a finished check or import (the rows with a problem, as in the file, with the reason beside each); 404 when there is none or the file is gone.</summary>
    public static async Task<IResult> ProblemsAsync(ImportJob? job, IFileStorage storage, System.Text.Json.JsonSerializerOptions json, string contentType, CancellationToken ct)
    {
        if (job?.ResultJson is null) return Results.NotFound();
        if (job.StorageKey is null || await storage.OpenReadAsync(job.StorageKey, ct) is not { } stream)
            return Results.Problem(title: Translator.T(FileGone), statusCode: 404);
        SpreadsheetBook book;
        await using (stream) book = SpreadsheetReader.Read(stream, job.FileName);
        var result = JsonSerializer.Deserialize<ImportResult>(job.ResultJson, json)!;
        return Results.File(ImportWorkbook.Problems(book, result), contentType, "CMX-import-problems.xlsx");
    }

    private static string SafeName(string name) => string.Concat(name.Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_'));

    /// <summary>Takes the oldest queued job (any organization) for this server: exactly one server gets each job.</summary>
    public static async Task<Guid?> ClaimNextAsync(CmmsDbContext root, DateTimeOffset now, CancellationToken ct)
    {
        var ids = await root.Database.SqlQuery<Guid>($"""
            WITH next AS (SELECT TOP (1) * FROM [ImportJobs] WITH (UPDLOCK, READPAST, ROWLOCK) WHERE [Status] = N'Queued'
                AND [TenantId] IN (SELECT [Id] FROM [Tenants] WHERE [IsActive] = 1 AND [State] < {(int)SubscriptionState.ReadOnly}) ORDER BY [CreatedAt])
            UPDATE next SET [Status] = N'Running', [StartedAt] = {now}, [HeartbeatAt] = {now} OUTPUT inserted.[Id] AS [Value]
            """).ToListAsync(ct);
        return ids.Count == 1 ? ids[0] : null;
    }

    /// <summary>Running jobs nobody has heard from for <see cref="Stale"/>: their server stopped, so nothing was saved.</summary>
    public static Task<int> FailStaleAsync(CmmsDbContext root, DateTimeOffset now, CancellationToken ct)
    {
        var before = now - Stale;
        return root.ImportJobs.IgnoreQueryFilters()
            .Where(j => j.Status == ImportJobStatus.Running && (j.HeartbeatAt == null || j.HeartbeatAt < before))
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ImportJobStatus.Failed).SetProperty(j => j.Error, Restarted).SetProperty(j => j.FinishedAt, now), ct);
    }

    /// <summary>
    /// The jobs someone may see: all of the organization's when they see every site; only their own when they're limited to
    /// some sites (a job's result holds rows from every site in its file).
    /// </summary>
    public static IQueryable<ImportJob> Visible(CmmsDbContext db, ITenantContext ctx) =>
        db.CurrentSiteIds is null ? db.ImportJobs.AsNoTracking() : db.ImportJobs.AsNoTracking().Where(j => j.UserId == ctx.UserId);

    /// <summary>How many jobs (any organization) run before this queued one.</summary>
    public static Task<int> WaitingBehindAsync(CmmsDbContext db, ImportJob job, CancellationToken ct) =>
        job.Status != ImportJobStatus.Queued ? Task.FromResult(0)
        : db.ImportJobs.IgnoreQueryFilters().CountAsync(j => j.Id != job.Id && (j.Status == ImportJobStatus.Running || (j.Status == ImportJobStatus.Queued && j.CreatedAt < job.CreatedAt)), ct);

    /// <summary>A job as the import page and the API show it; the result only when asked for one job.</summary>
    public static object Shape(ImportJob j, int waitingBehind, bool withResult) => new
    {
        j.Id, j.Save, Status = j.Status.ToString(), j.FileName, j.UserName, j.CreatedAt, j.StartedAt, j.FinishedAt, j.Sheet, j.RowsDone, j.RowsTotal,
        WaitingBehind = waitingBehind, Error = j.Error is null ? null : Translator.T(j.Error),
        Result = withResult && j.ResultJson is not null ? JsonDocument.Parse(j.ResultJson).RootElement.Clone() : (JsonElement?)null,
    };
}
