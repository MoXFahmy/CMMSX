using FourC.Cmms.Api.Features.Import;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The console's Excel workbook import for one client, under <c>/api/operator/clients/{id}/data-import/excel</c> (0.29.7): the template, a check, an
/// import, and a job with its problems workbook. It queues the same <c>ImportJob</c>s the client's own Settings › Import does and the same worker
/// runs them, but as CWorks: no user (so nobody is e-mailed), every site, English. Any operator reads; only Owners download the template or start
/// a check or import. Allowed during setup (the client's own writes are closed then); refused while the client is read-only or suspended, or in shadow sync (0.45.0: its data comes only from 4CSQL).
/// </summary>
public static class ConsoleExcelEndpoints
{
    /// <param name="console">The console group from <see cref="OperatorAuth.MapConsole"/>.</param>
    public static void MapConsoleExcelEndpoints(this RouteGroupBuilder console)
    {
        var excel = console.MapGroup("/clients/{id:guid}/data-import/excel");
        excel.MapGet("/template", TemplateAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        excel.MapPost("/check", (Guid id, HttpContext http, CancellationToken ct) => QueueAsync(id, http, save: false, ct))
            .RequireAuthorization(OperatorAuth.OwnerPolicy).DisableAntiforgery();
        excel.MapPost("/run", (Guid id, HttpContext http, CancellationToken ct) => QueueAsync(id, http, save: true, ct))
            .RequireAuthorization(OperatorAuth.OwnerPolicy).DisableAntiforgery();
        excel.MapGet("/jobs/{jobId:guid}", JobAsync);
        excel.MapGet("/jobs/{jobId:guid}/problems", ProblemsAsync);
    }

    /// <summary>The blank import workbook, with this client's own lists (sites, roles and so on) in it, in English.</summary>
    private static async Task<IResult> TemplateAsync(Guid id, HttpContext http, CancellationToken ct)
    {
        await using var db = LegacyImportEndpoints.ClientDb(http.RequestServices, id);
        var t = await ConsoleClientEndpoints.Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        if (!t.IsActive || t.State >= SubscriptionState.ReadOnly) return OperatorAuth.Problem(LegacyImportTexts.NotWritable);
        if (t.ShadowSince is not null) return OperatorAuth.Problem(LegacyImportTexts.ShadowNoExcel);
        using (Translator.Use("en"))
            return Results.File(await ImportWorkbook.TemplateAsync(db, http.RequestServices.GetRequiredService<IOptions<MapOptions>>().Value, ct), ImportEndpoints.Xlsx, "CMX-import-template.xlsx");
    }

    /// <summary>
    /// Checks the uploaded workbook (nothing saved) or imports it, in the background: answers 202 with the job's id, which the section follows. The
    /// job's user is "CWorks (the operator)" and has no id. Logs <c>ExcelCheckQueued</c> or <c>ExcelImportQueued</c>.
    /// </summary>
    private static async Task<IResult> QueueAsync(Guid id, HttpContext http, bool save, CancellationToken ct)
    {
        var sp = http.RequestServices;
        await using var db = LegacyImportEndpoints.ClientDb(sp, id);
        var t = await ConsoleClientEndpoints.Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        if (!t.IsActive || t.State >= SubscriptionState.ReadOnly) return OperatorAuth.Problem(LegacyImportTexts.NotWritable);
        if (t.ShadowSince is not null) return OperatorAuth.Problem(LegacyImportTexts.ShadowNoExcel);
        var file = await ImportJobs.FileOfAsync(http.Request, ct);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var storage = sp.GetRequiredService<IFileStorage>();
        var jobId = await ImportJobs.QueueAsync(file, db, userId: null, userName: $"CWorks ({me.FullName})", language: "en", new ImportJobs.Access(null, null), save,
            storage, ct);
        OperatorLog.Add(db, me.FullName, me.Id, save ? "ExcelImportQueued" : "ExcelCheckQueued", id, t.Name, new { jobId, fileName = file.FileName });
        if (!await ConsoleClientEndpoints.SavedAsync(db, id, ct))
        {
            // The client's deletion started meanwhile. Its list of files was taken when it started, perhaps before this workbook was kept, so the
            // workbook goes now, and the job with it if the deletion hasn't removed it yet (the worker runs only active clients' jobs).
            await ForgetAsync(db, storage, jobId, sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(ConsoleExcelEndpoints)));
            return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        }
        return Results.Accepted($"/api/operator/clients/{id}/data-import/excel/jobs/{jobId}", new { id = jobId });
    }

    /// <summary>Removes a just-queued job and its stored workbook (whatever is left of either); a failure is logged by the job's id and the exception's type.</summary>
    private static async Task ForgetAsync(CmmsDbContext db, IFileStorage storage, Guid jobId, ILogger log)
    {
        var key = db.ChangeTracker.Entries<ImportJob>().Select(e => e.Entity).FirstOrDefault(j => j.Id == jobId)?.StorageKey;
        try
        {
            if (key is not null) await storage.DeleteAsync(key, CancellationToken.None);
            await db.ImportJobs.Where(j => j.Id == jobId).ExecuteDeleteAsync(CancellationToken.None);
        }
        catch (Exception e)
        {
            log.LogWarning("Console Excel job {JobId}: its workbook couldn't be removed after the client's deletion started ({Error})", jobId, e.GetType().Name);
        }
    }

    /// <summary>One job the console started for the client (a job its own people started is not shown here: 404), with its result, for any operator.</summary>
    private static async Task<IResult> JobAsync(Guid id, Guid jobId, HttpContext http, CancellationToken ct)
    {
        await using var db = LegacyImportEndpoints.ClientDb(http.RequestServices, id);
        if (!await ConsoleClientEndpoints.Clients(db).AsNoTracking().AnyAsync(x => x.Id == id, ct)) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        return await db.ImportJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId && j.UserId == null, ct) is { } job
            ? Results.Ok(ImportJobs.Shape(job, await ImportJobs.WaitingBehindAsync(db, job, ct), withResult: true))
            : OperatorAuth.Problem(LegacyImportTexts.JobNotFound, StatusCodes.Status404NotFound);
    }

    /// <summary>The rows a finished check or import found problems in, as they were in the file, with the reason beside each; for any operator; only for a job the console started (404 otherwise).</summary>
    private static async Task<IResult> ProblemsAsync(Guid id, Guid jobId, HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        await using var db = LegacyImportEndpoints.ClientDb(sp, id);
        if (!await ConsoleClientEndpoints.Clients(db).AsNoTracking().AnyAsync(x => x.Id == id, ct)) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        var job = await db.ImportJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId && j.UserId == null, ct);
        return await ImportJobs.ProblemsAsync(job, sp.GetRequiredService<IFileStorage>(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions, ImportEndpoints.Xlsx, ct);
    }
}
