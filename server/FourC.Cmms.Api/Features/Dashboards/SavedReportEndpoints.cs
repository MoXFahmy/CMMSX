using System.Security.Claims;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Dashboards;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Api.Features.ReportEndpoints;

namespace FourC.Cmms.Api.Features.Dashboards;

/// <summary>
/// Saved reports (0.36.0): a report with its choices (a period preset, filters, grouping), the columns to show and who may open it, kept
/// under a name. The owner or a role it is shared with sees it; a run is the report itself, on the viewer's own sites and permissions.
/// </summary>
public static class SavedReportEndpoints
{
    public const int MaxName = 80;
    public const int MaxPerOwner = 100;

    public sealed record SavedReportInput(string? Name, string? ReportKey, ReportChoices? Choices, List<string>? Columns, List<Guid>? SharedRoleIds);

    private static Guid Me(HttpContext http) => Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// <summary>The report is still in the catalogue and the person may see it.</summary>
    private static ReportDef? DefFor(SavedReport r, IReadOnlySet<string> perms) => DefOf(r.ReportKey, perms);

    /// <summary>The report <paramref name="key"/> if it is in the catalogue and the person's permissions let them see it (dashboards ask the same).</summary>
    internal static ReportDef? DefOf(string? key, IReadOnlySet<string> perms) =>
        Catalog.FirstOrDefault(d => d.Key == key) is { } def && perms.Contains(def.Permission) ? def : null;

    /// <summary>The saved report if the person may open it: they own it or hold a role it is shared with, and they may see its report (dashboards ask the same).</summary>
    internal static async Task<SavedReport?> OpenableAsync(CmmsDbContext db, Guid id, Guid me, IReadOnlySet<string> perms, CancellationToken ct) =>
        await VisibleAsync(db, id, me, track: false, ct) is { } row && DefFor(row, perms) is not null ? row : null;

    private static bool CanEdit(SavedReport r, Guid me, IReadOnlySet<string> perms) => r.OwnerUserId == me || perms.Contains(Permissions.SettingsManage);

    public static void MapSavedReportEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/saved-reports").WithTags("Saved reports").RequirePermission(Permissions.ReportsView);

        // Mine and the ones shared with me; a report the person may not see is not listed.
        g.MapGet("/", async (HttpContext http, CmmsDbContext db, PermissionService permissions, CancellationToken ct) =>
        {
            var me = Me(http);
            var perms = await permissions.GetAsync(me);
            var roles = await TargetAccess.RoleIdsAsync(db, me, ct);
            var rows = (await db.SavedReports.AsNoTracking().OrderBy(r => r.Name).ToListAsync(ct))
                .Where(r => TargetAccess.CanSee(me, roles, r.OwnerUserId, r.SharedRoleIds) && DefFor(r, perms) is not null).ToList();
            return await ViewsAsync(db, rows, me, perms, ct);
        });

        // The roles a report (or a dashboard) can be shared with. The roles page is for user managers; sharing is for dashboard managers, so they get the names only.
        g.MapGet("/share-roles", async (CmmsDbContext db, CancellationToken ct) =>
            await db.Roles.AsNoTracking().OrderBy(r => r.Name).Select(r => new { r.Id, r.Name }).ToListAsync(ct)).RequirePermission(Permissions.DashboardsManage);

        g.MapGet("/{id:guid}", async (Guid id, HttpContext http, CmmsDbContext db, PermissionService permissions, CancellationToken ct) =>
        {
            var me = Me(http);
            var perms = await permissions.GetAsync(me);
            var row = await VisibleAsync(db, id, me, track: false, ct);
            return row is not null && DefFor(row, perms) is not null ? Results.Ok((await ViewsAsync(db, [row], me, perms, ct))[0]) : Results.NotFound();
        });

        // The report for the saved choices, with the saved columns. The runner does what the reports endpoint does: the viewer's sites and the report's own permission.
        g.MapGet("/{id:guid}/run", async (Guid id, HttpContext http, CmmsDbContext db, ReportRunner runner, CancellationToken ct) =>
        {
            var me = Me(http);
            if (await VisibleAsync(db, id, me, track: false, ct) is not { } row) return Results.NotFound();
            return await runner.RunAsync(me, row.ReportKey, row.Choices, ct) switch
            {
                ReportOutcome.Ok ok => Results.Ok(ReportColumns.Apply(ok.Result, row.Columns)),
                ReportOutcome.Forbidden => Results.Forbid(),
                _ => Results.NotFound(),
            };
        });

        g.MapPost("/", async (SavedReportInput input, HttpContext http, CmmsDbContext db, PermissionService permissions, ReportRunner runner, CancellationToken ct) =>
        {
            var me = Me(http);
            var perms = await permissions.GetAsync(me);
            var row = new SavedReport { Name = "", ReportKey = "", Choices = Empty, OwnerUserId = me };
            var v = Validate(input);
            if (v.IsValid && await db.SavedReports.CountAsync(r => r.OwnerUserId == me, ct) >= MaxPerOwner) v.Add("name", $"You can save up to {MaxPerOwner} reports.");
            if (!v.IsValid) return v.Problem();
            if (await ApplyAsync(row, input, new List<Guid>(), me, perms, db, runner, ct) is { } refusal) return refusal;
            db.SavedReports.Add(row);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { row.Id });
        });

        g.MapPut("/{id:guid}", async (Guid id, SavedReportInput input, HttpContext http, CmmsDbContext db, PermissionService permissions, ReportRunner runner, CancellationToken ct) =>
        {
            var me = Me(http);
            var perms = await permissions.GetAsync(me);
            if (await db.SavedReports.FirstOrDefaultAsync(r => r.Id == id, ct) is not { } row) return Results.NotFound();
            if (!CanEdit(row, me, perms)) return await VisibleAsync(db, id, me, track: false, ct) is null ? Results.NotFound() : Results.Forbid();
            var v = Validate(input);
            if (!v.IsValid) return v.Problem();
            if (await ApplyAsync(row, input, [.. row.SharedRoleIds], me, perms, db, runner, ct) is { } refusal) return refusal;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { row.Id });
        });

        g.MapDelete("/{id:guid}", async (Guid id, HttpContext http, CmmsDbContext db, PermissionService permissions, CancellationToken ct) =>
        {
            var me = Me(http);
            var perms = await permissions.GetAsync(me);
            if (await db.SavedReports.FirstOrDefaultAsync(r => r.Id == id, ct) is not { } row) return Results.NotFound();
            if (!CanEdit(row, me, perms)) return await VisibleAsync(db, id, me, track: false, ct) is null ? Results.NotFound() : Results.Forbid();
            db.SavedReports.Remove(row);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static readonly ReportChoices Empty = new(null, null, null, null, null, null, null, null, null, null, null);

    /// <summary>The row if the person owns it or holds a role it is shared with.</summary>
    private static async Task<SavedReport?> VisibleAsync(CmmsDbContext db, Guid id, Guid me, bool track, CancellationToken ct)
    {
        var rows = track ? db.SavedReports : db.SavedReports.AsNoTracking();
        if (await rows.FirstOrDefaultAsync(r => r.Id == id, ct) is not { } row) return null;
        return TargetAccess.CanSee(me, await TargetAccess.RoleIdsAsync(db, me, ct), row.OwnerUserId, row.SharedRoleIds) ? row : null;
    }

    private static Validator Validate(SavedReportInput i)
    {
        var name = i.Name?.Trim() ?? "";
        var v = new Validator();
        v.When(name.Length == 0, "name", "Give the report a name.")
         .When(name.Length > MaxName, "name", $"Keep the name to {MaxName} characters.")
         .When(Catalog.All(d => d.Key != i.ReportKey), "reportKey", "Choose a report from the list.");
        return v;
    }

    /// <summary>
    /// Checks the report, the sharing and the choices (by running the report once, which also tells which columns exist), then copies the input onto
    /// the row. Null when it all holds; else the answer to give (403 for a report or a sharing the person may not use, 400 for choices that don't hold).
    /// </summary>
    private static async Task<IResult?> ApplyAsync(SavedReport row, SavedReportInput i, List<Guid> alreadyShared, Guid me, IReadOnlySet<string> perms,
        CmmsDbContext db, ReportRunner runner, CancellationToken ct)
    {
        var key = i.ReportKey!;
        if (!perms.Contains(Catalog.First(d => d.Key == key).Permission)) return Results.Forbid();
        var shared = (i.SharedRoleIds ?? []).Distinct().ToList();
        // Taking roles away is for anyone who may edit it; adding them needs "dashboards.manage".
        if (shared.Any(s => !alreadyShared.Contains(s)) && !perms.Contains(Permissions.DashboardsManage)) return Results.Forbid();
        // Roles deleted since stay on the row until it is saved: those are dropped without a word (R9); only a new unknown role is refused.
        var known = shared.Count == 0 ? [] : await db.Roles.Where(r => shared.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);
        if (shared.Any(s => !known.Contains(s) && !alreadyShared.Contains(s)))
        {
            var v = new Validator();
            v.Add("sharedRoleIds", "Choose roles from the list.");
            return v.Problem();
        }
        shared = shared.Where(known.Contains).ToList();
        var choices = i.Choices ?? Empty;
        // An invalid period, asset or year throws the reports' own refusal (400).
        if (await runner.RunAsync(me, key, choices, ct) is not ReportOutcome.Ok ok)
        {
            var v = new Validator();
            v.Add("choices", "One of the choices isn't available to you.");
            return v.Problem();
        }
        var columnKeys = ok.Result.Columns.Select(c => c.Key).ToHashSet();
        var columns = (i.Columns ?? []).Distinct().Where(columnKeys.Contains).ToList();
        row.Name = i.Name!.Trim();
        row.ReportKey = key;
        row.Choices = choices with { Preset = string.IsNullOrWhiteSpace(choices.Preset) ? null : choices.Preset };
        row.Columns = columns.Count == 0 ? null : columns;
        row.SharedRoleIds = shared;
        return null;
    }

    private static async Task<List<object>> ViewsAsync(CmmsDbContext db, List<SavedReport> rows, Guid me, IReadOnlySet<string> perms, CancellationToken ct)
    {
        var owners = rows.Select(r => r.OwnerUserId).Distinct().ToList();
        var names = await db.Users.Where(u => owners.Contains(u.Id)).Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return rows.Select(r => (object)new
        {
            r.Id, r.Name, r.ReportKey,
            ReportTitle = Translator.T(Catalog.FirstOrDefault(d => d.Key == r.ReportKey)?.Title ?? r.ReportKey),
            r.Choices, r.Columns, r.OwnerUserId, OwnerName = names.GetValueOrDefault(r.OwnerUserId), r.SharedRoleIds,
            Mine = r.OwnerUserId == me, CanEdit = CanEdit(r, me, perms), r.CreatedAt, r.UpdatedAt,
        }).ToList();
    }
}
