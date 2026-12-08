using FourC.Cmms.Api.Features.Import;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Migration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FourC.Cmms.Api.Features;

/// <summary>Settings › Import: check a workbook (nothing saved) or import it. Administrators only.</summary>
public static class ImportEndpoints
{
    public static void MapImportEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/import").WithTags("Import");

        // Checks and imports run in the background (0.26.0): the upload answers at once with the job, which the page follows.
        g.MapPost("/check", (HttpRequest req, CmmsDbContext db, ITenantContext ctx, IFileStorage storage, CancellationToken ct) => QueueAsync(req, db, ctx, storage, save: false, ct))
            .RequirePermission(Permissions.SettingsManage).DisableAntiforgery();

        g.MapPost("/run", (HttpRequest req, CmmsDbContext db, ITenantContext ctx, IFileStorage storage, CancellationToken ct) => QueueAsync(req, db, ctx, storage, save: true, ct))
            .RequirePermission(Permissions.SettingsManage).DisableAntiforgery();

        // The list leaves each job's result out (it can be large); it's read one job at a time.
        g.MapGet("/jobs", async (CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
            (await ImportJobs.Visible(db, ctx).OrderByDescending(j => j.CreatedAt).Take(100)
                .Select(j => new FourC.Cmms.Core.Imports.ImportJob
                {
                    Id = j.Id, TenantId = j.TenantId, Save = j.Save, Status = j.Status, FileName = j.FileName, UserId = j.UserId, UserName = j.UserName, CreatedAt = j.CreatedAt,
                    StartedAt = j.StartedAt, FinishedAt = j.FinishedAt, Sheet = j.Sheet, RowsDone = j.RowsDone, RowsTotal = j.RowsTotal, Error = j.Error,
                }).ToListAsync(ct)).Select(j => ImportJobs.Shape(j, 0, withResult: false)))
            .RequirePermission(Permissions.SettingsManage);

        g.MapGet("/jobs/{id:guid}", async (Guid id, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
            await ImportJobs.Visible(db, ctx).FirstOrDefaultAsync(j => j.Id == id, ct) is { } job
                ? Results.Ok(ImportJobs.Shape(job, await ImportJobs.WaitingBehindAsync(db, job, ct), withResult: true)) : Results.NotFound())
            .RequirePermission(Permissions.SettingsManage);

        // The rows a finished check or import found problems in, as they were in the file, with the reason beside each.
        g.MapGet("/jobs/{id:guid}/problems", async (Guid id, CmmsDbContext db, ITenantContext ctx, IFileStorage storage,
            Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json, CancellationToken ct) =>
            await ImportJobs.ProblemsAsync(await ImportJobs.Visible(db, ctx).FirstOrDefaultAsync(j => j.Id == id, ct), storage, json.Value.SerializerOptions, Xlsx, ct))
            .RequirePermission(Permissions.SettingsManage);

        // The 4CSQL imports CWorks ran into this organization (0.29.7, spec 6.11), and (0.45.0) its nightly syncs: the ones that ended, newest first, with their report.
        // Checks are CWorks' own business and are never listed. The answer is { shadow, jobs }: shadow is null unless the organization is in shadow sync, and then
        // holds when it started and when the last copy ended. A sync carries what its report compared (CMX's counts next to 4CSQL's, the stock difference, what it
        // removed and what it held back), never anything about the link: no server, login, password or secret (the link is not read at all here).
        g.MapGet("/legacy", async (CmmsDbContext db, CancellationToken ct) =>
        {
            var since = await db.Tenants.AsNoTracking().Where(t => t.Id == db.CurrentTenantId).Select(t => t.ShadowSince).FirstOrDefaultAsync(ct);
            object? shadow = since is { } started ? new { Since = started, LastCopyAt = await SubscriptionGate.LastCopyAtAsync(db, ct) } : null;
            // 4CSQL imports are CWorks' and cover every site (their report names records from all of them): a person limited to some sites
            // has none of their own, like ImportJobs.Visible's rule, so sees none.
            if (db.CurrentSiteIds is not null) return new { shadow, jobs = new List<object>() };
            var ended = new[] { LegacyJobStatus.Done, LegacyJobStatus.Failed, LegacyJobStatus.Stopped };
            // Imports and syncs are kept apart so that a month of nightly syncs never pushes an import out of the list.
            var imports = await db.LegacyImportJobs.AsNoTracking().Where(j => j.Kind == LegacyJobKind.Import && ended.Contains(j.Status))
                .OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id).Take(LegacyShown).ToListAsync(ct);
            var syncs = await db.LegacyImportJobs.AsNoTracking().Where(j => j.Kind == LegacyJobKind.Sync && ended.Contains(j.Status))
                .OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id).Take(LegacyShown).ToListAsync(ct);
            var jobs = imports.Concat(syncs).OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id).Select(j =>
            {
                var report = ReadReport(j.ReportJson);
                return (object)new
                {
                    j.Id, Kind = j.Kind.ToString(), Status = j.Status.ToString(),
                    StartedBy = j.Kind == LegacyJobKind.Sync && j.OperatorId is null ? j.StartedBy : $"CWorks ({j.StartedBy})", StartedAt = j.StartedAt ?? j.CreatedAt, j.FinishedAt,
                    Counts = report?.Counts ?? new SortedDictionary<string, LegacyCount>(), Warnings = (report?.Warnings ?? []).Take(LegacyWarningsShown).ToList(),
                    WarningCount = report?.Warnings.Count ?? 0,
                    // Only these fields of a sync's report (0.45.0), one by one rather than the whole report.
                    Comparison = report?.Comparison ?? [], StockDiffCount = report?.StockDiffCount ?? 0,
                    Removed = report?.Counts.Values.Sum(c => c.Removed) ?? 0, Held = report?.Held ?? [],
                };
            }).ToList();
            return new { shadow, jobs };
        }).RequirePermission(Permissions.SettingsManage);

        g.MapGet("/template", async (CmmsDbContext db, IOptions<MapOptions> maps, CancellationToken ct) =>
            Results.File(await ImportWorkbook.TemplateAsync(db, maps.Value, ct), Xlsx, "CMX-import-template.xlsx"))
            .RequirePermission(Permissions.SettingsManage);

        // The specification sheet of one category (0.32.0): its assets and their current specification values, to fill in and upload.
        g.MapGet("/specifications", async (Guid categoryId, CmmsDbContext db, CancellationToken ct) =>
        {
            var code = await db.AssetCategories.AsNoTracking().Where(c => c.Id == categoryId).Select(c => c.Code).FirstOrDefaultAsync(ct);
            if (code is null) return Results.NotFound();
            var safe = new string(code.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_').ToArray());
            return Results.File(await ImportWorkbook.SpecificationsAsync(db, categoryId, ct), Xlsx, $"CMX-specifications-{safe}-{DateTime.UtcNow:yyyy-MM-dd}.xlsx");
        }).RequirePermission(Permissions.SettingsManage);

        g.MapGet("/current", async (CmmsDbContext db, ITenantContext ctx, IOptions<MapOptions> maps, CancellationToken ct) =>
            Results.File(await ImportWorkbook.CurrentAsync(db, ctx, maps.Value, ct), Xlsx, $"CMX-data-{DateTime.UtcNow:yyyy-MM-dd}.xlsx"))
            .RequirePermission(Permissions.SettingsManage);
    }

    private const int LegacyShown = 50;
    private const int LegacyWarningsShown = 200;
    private static readonly System.Text.Json.JsonSerializerOptions ReportOptions = new(System.Text.Json.JsonSerializerDefaults.Web);

    private static LegacyReport? ReadReport(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<LegacyReport>(json, ReportOptions); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    internal const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private static async Task<IResult> QueueAsync(HttpRequest req, CmmsDbContext db, ITenantContext ctx, IFileStorage storage, bool save, CancellationToken ct)
    {
        var id = await ImportJobs.QueueAsync(req, db, ctx, storage, save, ct);
        return Results.Accepted($"/api/import/jobs/{id}", new { id });
    }
}
