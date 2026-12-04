using System.Security.Claims;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Dashboards;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Dashboards;

/// <summary>
/// Scheduled report e-mails (0.36.0): a saved report or a dashboard sent daily, weekly or monthly at an hour of the organization's day. Dashboard
/// managers schedule what they can see, to people who can see it too; each schedule is its owner's, and settings managers see every schedule and
/// may pause or delete one but not change what it sends. API keys can't reach any of it (ApiKeyRules).
/// </summary>
public static class ReportScheduleEndpoints
{
    public const string SendNowLimit = "You can send this e-mail now up to {0} times an hour.";

    /// <summary>A schedule as sent. The day of the week counts for a weekly schedule only, the day of the month for a monthly one.</summary>
    public sealed record ScheduleInput(Guid? SavedReportId, Guid? DashboardId, ScheduleFrequency? Frequency, DayOfWeek? DayOfWeek, int? DayOfMonth, int? Hour,
        List<Guid>? RecipientUserIds, bool? Active);

    public sealed record PersonView(Guid Id, string Name);

    /// <summary>A schedule as listed: the last result in the reader's language, the next run as an instant (the page shows it in the organization's zone).</summary>
    public sealed record ScheduleView(Guid Id, Guid? SavedReportId, Guid? DashboardId, string? TargetName, ScheduleFrequency Frequency, DayOfWeek? DayOfWeek, int? DayOfMonth,
        int Hour, List<Guid> RecipientUserIds, List<PersonView> Recipients, Guid OwnerUserId, string? OwnerName, bool Mine, bool Active, DateTimeOffset NextRunAt,
        DateTimeOffset? LastRunAt, string? LastResult, string TimeZone);

    private static Guid Me(HttpContext http) => Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static bool Manages(IReadOnlySet<string> perms) => perms.Contains(Permissions.DashboardsManage) || perms.Contains(Permissions.SettingsManage);

    /// <summary>Its owner sees a schedule, and so does a settings manager.</summary>
    private static bool Sees(ReportSchedule s, Guid me, IReadOnlySet<string> perms) => s.OwnerUserId == me || perms.Contains(Permissions.SettingsManage);

    public static void MapReportScheduleEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/report-schedules").WithTags("Report schedules").RequireAuthorization();

        // The people a schedule can go to: the organization's active accounts (not service or support accounts). The users page is for user managers;
        // schedulers get names only.
        g.MapGet("/people", async (ITenantContext ctx, CmmsDbContext db, CancellationToken ct) =>
            await db.Users.AsNoTracking().People().Where(u => u.TenantId == ctx.TenantId && u.IsActive).OrderBy(u => u.FullName)
                .Select(u => new PersonView(u.Id, u.FullName)).ToListAsync(ct)).RequirePermission(Permissions.DashboardsManage);

        // Mine, or every schedule for a settings manager.
        g.MapGet("/", async (HttpContext http, ITenantContext ctx, CmmsDbContext db, PermissionService permissions, CancellationToken ct) =>
        {
            var me = Me(http);
            var perms = await permissions.GetAsync(me);
            if (!Manages(perms)) return Results.Forbid();
            var all = perms.Contains(Permissions.SettingsManage);
            var rows = await db.ReportSchedules.AsNoTracking().Where(s => all || s.OwnerUserId == me).OrderBy(s => s.NextRunAt).ToListAsync(ct);
            return Results.Ok(await ViewsAsync(db, ctx, rows, me, ct));
        });

        g.MapGet("/{id:guid}", async (Guid id, HttpContext http, ITenantContext ctx, CmmsDbContext db, PermissionService permissions, CancellationToken ct) =>
        {
            var me = Me(http);
            var perms = await permissions.GetAsync(me);
            if (!Manages(perms)) return Results.Forbid();
            var row = await db.ReportSchedules.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
            return row is not null && Sees(row, me, perms) ? Results.Ok((await ViewsAsync(db, ctx, [row], me, ct))[0]) : Results.NotFound();
        });

        g.MapPost("/", async (ScheduleInput input, HttpContext http, ITenantContext ctx, CmmsDbContext db, PermissionService permissions, CancellationToken ct) =>
        {
            var me = Me(http);
            var perms = await permissions.GetAsync(me);
            if (!perms.Contains(Permissions.DashboardsManage)) return Results.Forbid();
            var v = Validate(input);
            if (v.IsValid && await db.ReportSchedules.CountAsync(s => s.OwnerUserId == me, ct) >= ReportSchedule.MaxPerOwner)
                v.Add("savedReportId", $"You can schedule up to {ReportSchedule.MaxPerOwner} e-mails.");
            if (!v.IsValid) return v.Problem();
            var row = new ReportSchedule { OwnerUserId = me };
            if (await CheckAsync(db, ctx, input, me, perms, permissions, ct) is { } refusal) return refusal;
            Apply(row, input);
            row.Active = input.Active ?? true;
            row.NextRunAt = await NextAsync(db, ctx, row, ct);
            db.ReportSchedules.Add(row);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { row.Id });
        });

        // The owner changes anything; a settings manager may only pause or resume someone else's (the rest of what they send must be as it is).
        g.MapPut("/{id:guid}", async (Guid id, ScheduleInput input, HttpContext http, ITenantContext ctx, CmmsDbContext db, PermissionService permissions, CancellationToken ct) =>
        {
            var me = Me(http);
            var perms = await permissions.GetAsync(me);
            if (!Manages(perms)) return Results.Forbid();
            if (await db.ReportSchedules.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } row || !Sees(row, me, perms)) return Results.NotFound();
            var wasActive = row.Active;
            var timing = (row.Frequency, row.DayOfWeek, row.DayOfMonth, row.Hour);
            if (row.OwnerUserId != me)
            {
                if (!SameSends(row, input) || input.Active is null) return Results.Forbid();
                row.Active = input.Active.Value;
            }
            else
            {
                if (!perms.Contains(Permissions.DashboardsManage)) return Results.Forbid();
                // Pausing changes nothing it sends, so it always works, even when a recipient lost access or the report is gone. Resuming checks again.
                if (wasActive && input.Active == false && SameSends(row, input)) row.Active = false;
                else
                {
                    var v = Validate(input);
                    if (!v.IsValid) return v.Problem();
                    if (await CheckAsync(db, ctx, input, me, perms, permissions, ct) is { } refusal) return refusal;
                    Apply(row, input);
                    row.Active = input.Active ?? row.Active;
                }
            }
            // Turned back on, or a new time: the next run is worked out again from now, so a paused schedule doesn't send its missed runs.
            if (row.Active && (!wasActive || timing != (row.Frequency, row.DayOfWeek, row.DayOfMonth, row.Hour))) row.NextRunAt = await NextAsync(db, ctx, row, ct);
            if (row.Active && !wasActive) row.LastResult = null;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { row.Id });
        });

        g.MapDelete("/{id:guid}", async (Guid id, HttpContext http, CmmsDbContext db, PermissionService permissions, CancellationToken ct) =>
        {
            var me = Me(http);
            var perms = await permissions.GetAsync(me);
            if (!Manages(perms)) return Results.Forbid();
            if (await db.ReportSchedules.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } row || !Sees(row, me, perms)) return Results.NotFound();
            db.ReportSchedules.Remove(row);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // The owner sends it to themselves, now, to see what it looks like: up to 5 times an hour, counted on the row so every server agrees.
        g.MapPost("/{id:guid}/send-now", async (Guid id, HttpContext http, ITenantContext ctx, CmmsDbContext db, PermissionService permissions,
            ReportScheduleWorker worker, CancellationToken ct) =>
        {
            var me = Me(http);
            var perms = await permissions.GetAsync(me);
            if (!perms.Contains(Permissions.DashboardsManage)) return Results.Forbid();
            if (await db.ReportSchedules.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is not { } row) return Results.NotFound();
            if (row.OwnerUserId != me) return perms.Contains(Permissions.SettingsManage) ? Results.Forbid() : Results.NotFound();
            var now = DateTimeOffset.UtcNow;
            var hourAgo = now.AddHours(-1);
            // One statement counts the send and refuses past the limit: two clicks on two servers can't both be the fifth.
            var counted = await db.ReportSchedules
                .Where(s => s.Id == id && (s.SendNowFrom == null || s.SendNowFrom <= hourAgo || s.SendNowCount < ReportSchedule.SendNowPerHour))
                .ExecuteUpdateAsync(u => u
                    .SetProperty(s => s.SendNowCount, s => s.SendNowFrom == null || s.SendNowFrom <= hourAgo ? 1 : s.SendNowCount + 1)
                    .SetProperty(s => s.SendNowFrom, s => s.SendNowFrom == null || s.SendNowFrom <= hourAgo ? now : s.SendNowFrom), ct);
            if (counted == 0)
                return Results.Problem(title: Translator.T(string.Format(SendNowLimit, ReportSchedule.SendNowPerHour)), statusCode: StatusCodes.Status429TooManyRequests);
            var why = await worker.SendNowAsync(ctx.TenantId!.Value, id, ct);
            return why is null ? Results.Ok(new { sent = true }) : Results.Problem(title: ReportScheduleWorker.ResultText(why), statusCode: StatusCodes.Status400BadRequest);
        });
    }

    private static Validator Validate(ScheduleInput input)
    {
        var v = new Validator();
        if ((input.SavedReportId is null) == (input.DashboardId is null)) v.Add("savedReportId", "Choose a saved report or a dashboard.");
        if (input.Frequency is not { } frequency || !Enum.IsDefined(frequency)) v.Add("frequency", "Choose how often to send it.");
        else if (frequency == ScheduleFrequency.Weekly && (input.DayOfWeek is not { } day || !Enum.IsDefined(day))) v.Add("dayOfWeek", "Choose the day of the week.");
        else if (frequency == ScheduleFrequency.Monthly && input.DayOfMonth is not (>= 1 and <= 28)) v.Add("dayOfMonth", "Choose a day of the month from 1 to 28.");
        if (input.Hour is not (>= 0 and <= 23)) v.Add("hour", "Choose an hour from 00:00 to 23:00.");
        var people = input.RecipientUserIds?.Distinct().Count() ?? 0;
        if (people == 0) v.Add("recipientUserIds", "Choose who gets it.");
        else if (people > ReportSchedule.MaxRecipients) v.Add("recipientUserIds", $"Choose up to {ReportSchedule.MaxRecipients} people.");
        return v;
    }

    /// <summary>
    /// What the schedule sends must be visible to its owner (else not found), a dashboard must have something an e-mail can carry, and every
    /// recipient must be an active person of the organization who may have it (the run's rule): the refusal names those who can't, and why.
    /// </summary>
    private static async Task<IResult?> CheckAsync(CmmsDbContext db, ITenantContext ctx, ScheduleInput input, Guid me, IReadOnlySet<string> perms,
        PermissionService permissions, CancellationToken ct)
    {
        Guid owner;
        List<Guid> shared;
        string? reportKey = null;
        var dashboard = input.DashboardId is not null;
        if (input.SavedReportId is { } rid)
        {
            if (await SavedReportEndpoints.OpenableAsync(db, rid, me, perms, ct) is not { } report) return Results.NotFound();
            (owner, shared, reportKey) = (report.OwnerUserId, report.SharedRoleIds, report.ReportKey);
        }
        else
        {
            var board = await db.Dashboards.AsNoTracking().FirstOrDefaultAsync(d => d.Id == input.DashboardId, ct);
            if (board is null || !perms.Contains(Permissions.DashboardView)
                || !TargetAccess.CanSee(me, await TargetAccess.RoleIdsAsync(db, me, ct), board.OwnerUserId, board.SharedRoleIds))
                return Results.NotFound();
            var v = new Validator();
            if (!board.Widgets.Any(w => WidgetTypes.Emailable.Contains(w.Type))) v.Add("dashboardId", "This dashboard has nothing to send by e-mail.");
            if (!v.IsValid) return v.Problem();
            (owner, shared) = (board.OwnerUserId, board.SharedRoleIds);
        }

        var ids = input.RecipientUserIds!.Distinct().ToList();
        var people = await db.Users.AsNoTracking().People().Where(u => ids.Contains(u.Id) && u.TenantId == ctx.TenantId && u.IsActive)
            .Select(u => new { u.Id, u.FullName }).ToListAsync(ct);
        var check = new Validator();
        if (people.Count != ids.Count)
        {
            check.Add("recipientUserIds", "Choose people of your organization who can sign in.");
            return check.Problem();
        }
        // The run's own rule (ReportScheduleWorker.ReachAsync), so nobody is accepted here to be skipped on every run.
        var notAllowed = new List<string>();
        var notShared = new List<string>();
        foreach (var p in people.OrderBy(p => p.FullName))
        {
            var reach = await ReportScheduleWorker.ReachAsync(db, p.Id, await permissions.GetAsync(p.Id), reportKey, dashboard, owner, shared, ct);
            if (reach == ReportScheduleWorker.Reach.NotAllowed) notAllowed.Add(p.FullName);
            else if (reach == ReportScheduleWorker.Reach.NotShared) notShared.Add(p.FullName);
        }
        if (notAllowed.Count == 0 && notShared.Count == 0) return null;
        var cantSee = string.Join(", ", notAllowed);
        var unshared = string.Join(", ", notShared);
        if (notAllowed.Count > 0 && dashboard) check.Add("recipientUserIds", $"Their role doesn't let them see this dashboard: {cantSee}");
        else if (notAllowed.Count > 0) check.Add("recipientUserIds", $"Their role doesn't let them see this report: {cantSee}");
        if (notShared.Count > 0 && dashboard) check.Add("recipientUserIds", $"Share the dashboard with their role first: {unshared}");
        else if (notShared.Count > 0) check.Add("recipientUserIds", $"Share the report with their role first: {unshared}");
        return check.Problem();
    }

    private static void Apply(ReportSchedule row, ScheduleInput input)
    {
        row.SavedReportId = input.SavedReportId;
        row.DashboardId = input.DashboardId;
        row.Frequency = input.Frequency!.Value;
        row.DayOfWeek = row.Frequency == ScheduleFrequency.Weekly ? input.DayOfWeek : null;
        row.DayOfMonth = row.Frequency == ScheduleFrequency.Monthly ? input.DayOfMonth : null;
        row.Hour = input.Hour!.Value;
        row.RecipientUserIds = input.RecipientUserIds!.Distinct().ToList();
    }

    /// <summary>The input sends the same thing at the same times to the same people as the schedule (a settings manager's pause changes only that).</summary>
    private static bool SameSends(ReportSchedule row, ScheduleInput input) =>
        input.SavedReportId == row.SavedReportId && input.DashboardId == row.DashboardId && input.Frequency == row.Frequency && input.Hour == row.Hour
        && (row.Frequency != ScheduleFrequency.Weekly || input.DayOfWeek == row.DayOfWeek)
        && (row.Frequency != ScheduleFrequency.Monthly || input.DayOfMonth == row.DayOfMonth)
        && input.RecipientUserIds is { } to && to.ToHashSet().SetEquals(row.RecipientUserIds);

    private static async Task<DateTimeOffset> NextAsync(CmmsDbContext db, ITenantContext ctx, ReportSchedule row, CancellationToken ct) =>
        ScheduleClock.Next(row, Downtime.Zone(await ZoneIdAsync(db, ctx, ct)), DateTimeOffset.UtcNow);

    private static async Task<string> ZoneIdAsync(CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
        (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == ctx.TenantId, ct)).Settings.TimeZone;

    private static async Task<List<ScheduleView>> ViewsAsync(CmmsDbContext db, ITenantContext ctx, List<ReportSchedule> rows, Guid me, CancellationToken ct)
    {
        var userIds = rows.SelectMany(r => r.RecipientUserIds.Append(r.OwnerUserId)).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id) && u.TenantId == ctx.TenantId).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var reportIds = rows.Where(r => r.SavedReportId is not null).Select(r => r.SavedReportId!.Value).Distinct().ToList();
        var boardIds = rows.Where(r => r.DashboardId is not null).Select(r => r.DashboardId!.Value).Distinct().ToList();
        var reports = await db.SavedReports.AsNoTracking().Where(r => reportIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var boards = await db.Dashboards.AsNoTracking().Where(d => boardIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name, ct);
        var zone = await ZoneIdAsync(db, ctx, ct);
        return rows.Select(r => new ScheduleView(r.Id, r.SavedReportId, r.DashboardId,
            r.SavedReportId is { } rid ? reports.GetValueOrDefault(rid) : r.DashboardId is { } did ? boards.GetValueOrDefault(did) : null,
            r.Frequency, r.DayOfWeek, r.DayOfMonth, r.Hour, r.RecipientUserIds,
            r.RecipientUserIds.Where(names.ContainsKey).Select(u => new PersonView(u, names[u])).OrderBy(p => p.Name).ToList(),
            r.OwnerUserId, names.GetValueOrDefault(r.OwnerUserId), r.OwnerUserId == me, r.Active, r.NextRunAt, r.LastRunAt,
            ReportScheduleWorker.ResultText(r.LastResult), zone)).ToList();
    }
}
