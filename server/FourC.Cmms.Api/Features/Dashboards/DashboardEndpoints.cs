using System.Security.Claims;
using System.Text.RegularExpressions;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Dashboards;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Api.Features.ReportEndpoints;

namespace FourC.Cmms.Api.Features.Dashboards;

/// <summary>
/// Dashboards (0.36.0): named boards of widgets (cards, reports, saved reports, KPI trends, work queues, links, the bulletin). The owner or a role
/// it is shared with sees one, and each widget is worked out for the person looking, on their own sites and permissions: a widget they may not
/// see comes back as "not available" without its settings. Owner, sharing and edit rules are those of saved reports. (Named apart from the older
/// home-page <c>DashboardEndpoints</c> in AdminEndpoints.cs.)
/// </summary>
public static partial class DashboardBoardEndpoints
{
    public const int MaxName = 80, MaxTitle = 60, MaxUrl = 500, MaxWidgets = 16, MaxPerOwner = 30, MaxQuery = 500, MaxQueryValue = 100, DefaultMonths = 12;

    /// <summary>A dashboard as sent: widgets keep only the settings of their type.</summary>
    public sealed record DashboardInput(string? Name, List<DashboardWidget>? Widgets, List<Guid>? SharedRoleIds);

    /// <summary>A widget as shown to one person: the settings only when they may see it.</summary>
    public sealed record WidgetView(string Id, string Type, string? Title, string Width, bool Available, string? CardType, string? ReportKey, ReportChoices? Choices,
        List<string>? Columns, string? View, Guid? SavedReportId, List<string>? KpiKeys, int? Months, Guid? SiteId, string? Query, string? Label, string? Url);

    /// <summary>A dashboard in a list, or the head of one opened.</summary>
    public sealed record DashboardSummary(Guid Id, string Name, int WidgetCount, Guid OwnerUserId, string? OwnerName, List<Guid> SharedRoleIds, bool Mine, bool CanEdit, bool CanDelete,
        DateTimeOffset CreatedAt, DateTimeOffset? UpdatedAt);

    /// <summary>The person asking: who, what they may do, and whether they are a technician (the "My work" card needs that).</summary>
    private sealed record Viewer(Guid Id, IReadOnlySet<string> Perms, bool Employee);

    private static Guid Me(HttpContext http) => Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static async Task<Viewer> ViewerAsync(HttpContext http, CmmsDbContext db, PermissionService permissions, CancellationToken ct)
    {
        var me = Me(http);
        return new Viewer(me, await permissions.GetAsync(me), await db.Employees.AsNoTracking().AnyAsync(e => e.UserId == me && e.IsActive, ct));
    }

    private static bool CanEdit(Dashboard d, Viewer me) => d.OwnerUserId == me.Id || me.Perms.Contains(Permissions.SettingsManage);

    public static void MapDashboardBoardEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/dashboards").WithTags("Dashboards").RequirePermission(Permissions.DashboardView);

        // The dashboards shared with a role, for the role's home page editor. Outside the group above on purpose: it is gated like the role home save
        // (the roles endpoints, "users.manage"), not by "dashboard.view", since the person editing the role may not see the dashboards themselves.
        api.MapGet("/dashboards/shared-with/{roleId:guid}", async (Guid roleId, CmmsDbContext db, CancellationToken ct) =>
            (await db.Dashboards.AsNoTracking().OrderBy(d => d.Name).Select(d => new { d.Id, d.Name, d.SharedRoleIds }).ToListAsync(ct))
                .Where(d => d.SharedRoleIds.Contains(roleId)).Select(d => new { d.Id, d.Name }).ToList())
            .WithTags("Dashboards").RequirePermission(Permissions.UsersManage);

        // Mine and the ones shared with me, without their widgets.
        g.MapGet("/", async (HttpContext http, CmmsDbContext db, PermissionService permissions, CancellationToken ct) =>
        {
            var me = await ViewerAsync(http, db, permissions, ct);
            var roles = await TargetAccess.RoleIdsAsync(db, me.Id, ct);
            var rows = (await db.Dashboards.AsNoTracking().OrderBy(d => d.Name).ToListAsync(ct)).Where(d => TargetAccess.CanSee(me.Id, roles, d.OwnerUserId, d.SharedRoleIds)).ToList();
            var owners = await OwnerNamesAsync(db, rows, ct);
            return rows.Select(d => Summary(d, me, owners)).ToList();
        });

        g.MapGet("/{id:guid}", async (Guid id, HttpContext http, CmmsDbContext db, PermissionService permissions, CancellationToken ct) =>
        {
            var me = await ViewerAsync(http, db, permissions, ct);
            if (await VisibleAsync(db, id, me.Id, track: false, ct) is not { } row) return Results.NotFound();
            var owners = await OwnerNamesAsync(db, [row], ct);
            var widgets = new List<WidgetView>();
            foreach (var w in row.Widgets) widgets.Add(await ViewAsync(db, w, me, ct));
            var head = Summary(row, me, owners);
            return Results.Ok(new { head.Id, head.Name, Widgets = widgets, head.OwnerUserId, head.OwnerName, head.SharedRoleIds, head.Mine, head.CanEdit, head.CanDelete, head.CreatedAt, head.UpdatedAt });
        });

        g.MapPost("/", async (DashboardInput input, HttpContext http, CmmsDbContext db, PermissionService permissions, ReportRunner runner, CancellationToken ct) =>
        {
            var me = await ViewerAsync(http, db, permissions, ct);
            if (await db.Dashboards.CountAsync(d => d.OwnerUserId == me.Id, ct) >= MaxPerOwner)
            {
                var v = new Validator();
                v.Add("name", $"You can keep up to {MaxPerOwner} dashboards.");
                return v.Problem();
            }
            var row = new Dashboard { Name = "", OwnerUserId = me.Id };
            if (await ApplyAsync(row, input, [], me, db, runner, ct) is { } refusal) return refusal;
            db.Dashboards.Add(row);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { row.Id });
        }).RequirePermission(Permissions.DashboardsManage);

        g.MapPut("/{id:guid}", async (Guid id, DashboardInput input, HttpContext http, CmmsDbContext db, PermissionService permissions, ReportRunner runner, CancellationToken ct) =>
        {
            var me = await ViewerAsync(http, db, permissions, ct);
            if (await db.Dashboards.FirstOrDefaultAsync(d => d.Id == id, ct) is not { } row) return Results.NotFound();
            if (!CanEdit(row, me)) return await VisibleAsync(db, id, me.Id, track: false, ct) is null ? Results.NotFound() : Results.Forbid();
            if (await ApplyAsync(row, input, [.. row.SharedRoleIds], me, db, runner, ct) is { } refusal) return refusal;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { row.Id });
        }).RequirePermission(Permissions.DashboardsManage);

        // A copy of one the person may open, as their own and private. Widgets they may not use are left out (the answer says how many).
        g.MapPost("/{id:guid}/copy", async (Guid id, HttpContext http, CmmsDbContext db, PermissionService permissions, CancellationToken ct) =>
        {
            var me = await ViewerAsync(http, db, permissions, ct);
            if (await VisibleAsync(db, id, me.Id, track: false, ct) is not { } source) return Results.NotFound();
            if (await db.Dashboards.CountAsync(d => d.OwnerUserId == me.Id, ct) >= MaxPerOwner)
            {
                var v = new Validator();
                v.Add("name", $"You can keep up to {MaxPerOwner} dashboards.");
                return v.Problem();
            }
            var kept = new List<DashboardWidget>();
            foreach (var w in source.Widgets) if (await AvailableAsync(db, w, me, ct)) kept.Add(w);
            var suffix = " (copy)";
            var name = source.Name.Length + suffix.Length > MaxName ? source.Name[..(MaxName - suffix.Length)].TrimEnd() + suffix : source.Name + suffix;
            var copy = new Dashboard { Name = name, OwnerUserId = me.Id, Widgets = kept.Select(Duplicate).ToList(), SharedRoleIds = [] };
            db.Dashboards.Add(copy);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { copy.Id, Dropped = source.Widgets.Count - kept.Count });
        }).RequirePermission(Permissions.DashboardsManage);

        g.MapDelete("/{id:guid}", async (Guid id, HttpContext http, CmmsDbContext db, PermissionService permissions, CancellationToken ct) =>
        {
            var me = await ViewerAsync(http, db, permissions, ct);
            if (await db.Dashboards.FirstOrDefaultAsync(d => d.Id == id, ct) is not { } row) return Results.NotFound();
            if (!CanEdit(row, me)) return await VisibleAsync(db, id, me.Id, track: false, ct) is null ? Results.NotFound() : Results.Forbid();
            // Role homes that show it keep their card; it is simply not shown any more (the home page leaves out a dashboard that is gone).
            db.Dashboards.Remove(row);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static DashboardWidget Duplicate(DashboardWidget w) => new()
    {
        Id = w.Id, Type = w.Type, Title = w.Title, Width = w.Width, CardType = w.CardType, ReportKey = w.ReportKey, Choices = w.Choices, Columns = w.Columns is null ? null : [.. w.Columns],
        View = w.View, SavedReportId = w.SavedReportId, KpiKeys = w.KpiKeys is null ? null : [.. w.KpiKeys], Months = w.Months, SiteId = w.SiteId, Query = w.Query, Label = w.Label, Url = w.Url,
    };

    /// <summary>The row if the person owns it or holds a role it is shared with.</summary>
    private static async Task<Dashboard?> VisibleAsync(CmmsDbContext db, Guid id, Guid me, bool track, CancellationToken ct)
    {
        var rows = track ? db.Dashboards : db.Dashboards.AsNoTracking();
        if (await rows.FirstOrDefaultAsync(d => d.Id == id, ct) is not { } row) return null;
        return TargetAccess.CanSee(me, await TargetAccess.RoleIdsAsync(db, me, ct), row.OwnerUserId, row.SharedRoleIds) ? row : null;
    }

    private static async Task<Dictionary<Guid, string>> OwnerNamesAsync(CmmsDbContext db, List<Dashboard> rows, CancellationToken ct)
    {
        var owners = rows.Select(r => r.OwnerUserId).Distinct().ToList();
        return await db.Users.Where(u => owners.Contains(u.Id)).Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }

    private static DashboardSummary Summary(Dashboard d, Viewer me, Dictionary<Guid, string> owners) =>
        new(d.Id, d.Name, d.Widgets.Count, d.OwnerUserId, owners.GetValueOrDefault(d.OwnerUserId), d.SharedRoleIds, d.OwnerUserId == me.Id,
            CanEdit(d, me) && me.Perms.Contains(Permissions.DashboardsManage), CanEdit(d, me), d.CreatedAt, d.UpdatedAt);

    /// <summary>A widget the person may see, in full; otherwise only its place and size, so the layout doesn't jump.</summary>
    private static async Task<WidgetView> ViewAsync(CmmsDbContext db, DashboardWidget w, Viewer me, CancellationToken ct) =>
        await AvailableAsync(db, w, me, ct)
            ? new WidgetView(w.Id, w.Type, w.Title, w.Width, true, w.CardType, w.ReportKey, w.Choices, w.Columns, w.View, w.SavedReportId, w.KpiKeys, w.Months, w.SiteId, w.Query, w.Label, w.Url)
            : new WidgetView(w.Id, w.Type, null, w.Width, false, null, null, null, null, null, null, null, null, null, null, null, null);

    /// <summary>The cards a widget can show: every card but the shortcuts (tiles are the role's own) and the dashboard card (it needs an id, and would nest).</summary>
    public static bool IsWidgetCard(string? card) => card is not null && HomeCardTypes.All.Contains(card) && card is not (HomeCardTypes.Shortcuts or HomeCardTypes.Dashboard);

    /// <summary>Whether the person may use the card. Showing "My work" also needs a technician record; building a board with it does not (each viewer sees their own).</summary>
    private static bool CardUsable(string card, Viewer me, bool showing) =>
        HomeCardTypes.NeedsOf(card).All(anyOf => anyOf.Any(me.Perms.Contains)) && (!showing || card != "my-work" || me.Employee);

    /// <summary>The reports, saved reports and KPIs are served by endpoints that need "reports.view" besides the report's own permission.</summary>
    private static bool CanReport(Viewer me) => me.Perms.Contains(Permissions.ReportsView);

    /// <summary>Whether the person may see what the widget shows: the permission of its card, report, KPIs or work orders, or a saved report they can open.</summary>
    private static async Task<bool> AvailableAsync(CmmsDbContext db, DashboardWidget w, Viewer me, CancellationToken ct) =>
        await PinnedSiteSeenAsync(db, w, ct) && await PermittedAsync(db, w, me, ct);

    /// <summary>
    /// The same check for a person away from a request (0.36.0: a scheduled e-mail leaves out what its recipient may not see). <paramref name="db"/>
    /// must be the person's own (their sites). Only for the widgets an e-mail carries: whether they are a technician isn't looked up.
    /// </summary>
    internal static Task<bool> EmailWidgetAvailableAsync(CmmsDbContext db, DashboardWidget w, Guid userId, IReadOnlySet<string> perms, CancellationToken ct) =>
        WidgetTypes.Emailable.Contains(w.Type) ? AvailableAsync(db, w, new Viewer(userId, perms, Employee: false), ct) : Task.FromResult(false);

    /// <summary>A widget pinned to a site (a KPI's, or a report's site choice) is only for people who see that site; the lookup carries the person's site limits.</summary>
    private static async Task<bool> PinnedSiteSeenAsync(CmmsDbContext db, DashboardWidget w, CancellationToken ct)
    {
        var site = w.Type == WidgetTypes.KpiTrend ? w.SiteId : w.Type == WidgetTypes.Report ? w.Choices?.SiteId : null;
        return site is not { } pinned || await db.Sites.AnyAsync(s => s.Id == pinned, ct);
    }

    private static async Task<bool> PermittedAsync(CmmsDbContext db, DashboardWidget w, Viewer me, CancellationToken ct) => w.Type switch
    {
        WidgetTypes.Card => IsWidgetCard(w.CardType) && CardUsable(w.CardType!, me, showing: true),
        WidgetTypes.Report => CanReport(me) && SavedReportEndpoints.DefOf(w.ReportKey, me.Perms) is not null,
        WidgetTypes.SavedReport => CanReport(me) && w.SavedReportId is { } id && await SavedReportEndpoints.OpenableAsync(db, id, me.Id, me.Perms, ct) is not null,
        WidgetTypes.KpiTrend => CanReport(me) && w.KpiKeys is { Count: > 0 } keys && keys.All(k => KpiCatalog.Find(k) is { } d && me.Perms.Contains(d.Permission)),
        WidgetTypes.Queue => me.Perms.Contains(Permissions.WorkOrdersView),
        WidgetTypes.Link or WidgetTypes.Bulletin => true,
        _ => false,
    };

    /// <summary>
    /// Checks the name, the sharing and every widget, then copies the input onto the row. Null when it all holds; else the answer to give: 400 with the
    /// problems (each widget by its place, "Widget 3: …"), or 403 for a card, report, KPI or list the person may not use. A report widget is run once,
    /// which checks its choices and tells which columns exist.
    /// </summary>
    private static async Task<IResult?> ApplyAsync(Dashboard row, DashboardInput i, List<Guid> alreadyShared, Viewer me, CmmsDbContext db, ReportRunner runner, CancellationToken ct)
    {
        var v = new Validator();
        var check = new Validator(); // what the person may not use: told apart, since it is a 403 and not a 400
        var name = i.Name?.Trim() ?? "";
        v.When(name.Length == 0, "name", "Give the dashboard a name.")
         .When(name.Length > MaxName, "name", $"Keep the name to {MaxName} characters.");
        var shared = (i.SharedRoleIds ?? []).Distinct().ToList();
        // Roles deleted since stay on the row until it is saved: those are dropped without a word (R9); only a new unknown role is refused.
        var knownRoles = shared.Count == 0 ? [] : await db.Roles.Where(r => shared.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);
        if (shared.Any(s => !knownRoles.Contains(s) && !alreadyShared.Contains(s))) v.Add("sharedRoleIds", "Choose roles from the list.");
        shared = shared.Where(knownRoles.Contains).ToList();
        var input = i.Widgets ?? [];
        if (input.Count > MaxWidgets) v.Add("widgets", $"A dashboard can have up to {MaxWidgets} widgets.");
        var widgets = new List<DashboardWidget>();
        var ids = new HashSet<string>();
        for (var at = 0; at < input.Count && input.Count <= MaxWidgets; at++)
        {
            var n = at + 1;
            if (input[at] is not { } w || !WidgetTypes.All.Contains(w.Type ?? "")) { v.Add("widgets", $"Widget {n}: choose a widget type from the list."); continue; }
            var title = w.Title.Clean();
            if (title is not null && title.Length > MaxTitle) v.Add("widgets", $"Widget {n}: keep the title to {MaxTitle} characters.");
            var width = string.IsNullOrWhiteSpace(w.Width) ? WidgetTypes.Half : w.Width;
            if (!WidgetTypes.Widths.Contains(width)) v.Add("widgets", $"Widget {n}: choose half or full width.");
            // The id is only the place's name for the screen: a missing, odd or repeated one is replaced.
            var id = w.Id?.Trim() is { } given && ValidId().IsMatch(given) && ids.Add(given) ? given : NewId(ids);
            var type = w.Type!; // checked against the list above
            var c = new DashboardWidget { Id = id, Type = type, Title = title, Width = width };
            switch (w.Type)
            {
                case WidgetTypes.Card:
                    if (!IsWidgetCard(w.CardType)) v.Add("widgets", $"Widget {n}: choose a card from the list.");
                    else
                    {
                        if (!CardUsable(w.CardType!, me, showing: false)) check.Add("widgets", $"Widget {n}: you can't use that card.");
                        c.CardType = w.CardType;
                    }
                    break;
                case WidgetTypes.Report:
                    if (Catalog.All(d => d.Key != w.ReportKey)) v.Add("widgets", $"Widget {n}: choose a report from the list.");
                    else if (!CanReport(me) || SavedReportEndpoints.DefOf(w.ReportKey, me.Perms) is null) check.Add("widgets", $"Widget {n}: you can't use that report.");
                    if (!WidgetTypes.Views.Contains(w.View ?? "")) v.Add("widgets", $"Widget {n}: choose how to show the report.");
                    if (w.Choices?.SiteId is { } reportSite && !await db.Sites.AnyAsync(s => s.Id == reportSite, ct)) v.Add("widgets", $"Widget {n}: choose a site from the list.");
                    c.ReportKey = w.ReportKey; c.View = w.View; c.Columns = w.Columns; c.Choices = w.Choices ?? EmptyChoices;
                    break;
                case WidgetTypes.SavedReport:
                    if (!CanReport(me)) check.Add("widgets", $"Widget {n}: you can't use that report.");
                    else if (w.SavedReportId is not { } saved || await SavedReportEndpoints.OpenableAsync(db, saved, me.Id, me.Perms, ct) is null)
                        v.Add("widgets", $"Widget {n}: choose a saved report you can open.");
                    if (!WidgetTypes.Views.Contains(w.View ?? "")) v.Add("widgets", $"Widget {n}: choose how to show the report.");
                    c.SavedReportId = w.SavedReportId; c.View = w.View;
                    break;
                case WidgetTypes.KpiTrend:
                    var keys = (w.KpiKeys ?? []).Distinct().ToList();
                    var months = w.Months ?? DefaultMonths;
                    if (keys.Count is < 1 or > KpiCatalog.MostKeys) v.Add("widgets", KpiCatalog.ChooseKpis);
                    else if (keys.Any(k => KpiCatalog.Find(k) is null)) v.Add("widgets", KpiCatalog.UnknownKpi);
                    else if (!CanReport(me) || keys.Any(k => !me.Perms.Contains(KpiCatalog.Find(k)!.Permission))) check.Add("widgets", $"Widget {n}: you can't use one of those KPIs.");
                    if (months is < KpiCatalog.FewestMonths or > KpiCatalog.MostMonths) v.Add("widgets", KpiCatalog.ChooseMonths);
                    // The site must be one this person sees (the context's site limits apply to the lookup).
                    if (w.SiteId is { } site && !await db.Sites.AnyAsync(s => s.Id == site, ct)) v.Add("widgets", $"Widget {n}: choose a site from the list.");
                    c.KpiKeys = keys; c.Months = months; c.SiteId = w.SiteId;
                    break;
                case WidgetTypes.Queue:
                    if (!me.Perms.Contains(Permissions.WorkOrdersView)) check.Add("widgets", $"Widget {n}: you can't see work orders.");
                    c.Query = QueueQuery.Clean(w.Query);
                    break;
                case WidgetTypes.Link:
                    var label = w.Label.Clean();
                    if (label is null || label.Length > MaxTitle) v.Add("widgets", $"Widget {n}: give the link a label of up to {MaxTitle} characters.");
                    if (!IsSecureUrl(w.Url?.Trim())) v.Add("widgets", $"Widget {n}: a link must be a secure web address (https) of up to {MaxUrl} characters.");
                    c.Label = label; c.Url = w.Url?.Trim();
                    break;
            }
            widgets.Add(c);
        }
        if (!v.IsValid) return v.Problem();
        if (!check.IsValid) return Results.Problem(title: Translator.T(check.Messages.First()), statusCode: StatusCodes.Status403Forbidden);
        // Each report once with its own choices: a period, asset or year that doesn't hold is refused here (400), and the columns are checked.
        for (var at = 0; at < widgets.Count; at++)
        {
            var w = widgets[at];
            if (w.Type != WidgetTypes.Report) continue;
            if (await runner.RunAsync(me.Id, w.ReportKey!, w.Choices!, ct) is not ReportOutcome.Ok ok) { v.Add("widgets", $"Widget {at + 1}: one of the report's choices isn't available to you."); continue; }
            var known = ok.Result.Columns.Select(x => x.Key).ToHashSet();
            var columns = (w.Columns ?? []).Distinct().Where(known.Contains).ToList();
            w.Columns = columns.Count == 0 ? null : columns;
            w.Choices = w.Choices! with { Preset = string.IsNullOrWhiteSpace(w.Choices.Preset) ? null : w.Choices.Preset };
        }
        if (!v.IsValid) return v.Problem();
        row.Name = name;
        row.Widgets = widgets;
        row.SharedRoleIds = shared;
        return null;
    }

    private static readonly ReportChoices EmptyChoices = new(null, null, null, null, null, null, null, null, null, null, null);

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,40}$")] private static partial Regex ValidId();

    private static string NewId(HashSet<string> taken)
    {
        while (true)
        {
            var id = Guid.NewGuid().ToString("N")[..8];
            if (taken.Add(id)) return id;
        }
    }

    /// <summary>An absolute https address with a host and no sign-in details, up to 500 characters, with no spaces or control characters.</summary>
    public static bool IsSecureUrl(string? url) =>
        !string.IsNullOrEmpty(url) && url.Length <= MaxUrl && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !url.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch))
        && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.Host.Length > 0 && u.UserInfo.Length == 0;
}

/// <summary>
/// A queue widget's work order list address (0.36.0), cleaned to what the list itself reads (web/src/components/list/apiQueries.ts): its own known
/// parameters only, each once with a short value. Paging, and anything else, is dropped, so a stored address can only ask the list for what the list offers.
/// </summary>
public static class QueueQuery
{
    /// <summary>The parameters the work order list reads from its address, with the values the list accepts for the ones that have a fixed set.</summary>
    private static readonly Dictionary<string, string[]?> Known = new(StringComparer.Ordinal)
    {
        ["tab"] = ["active", "Open", "InProgress", "OnHold", "Completed", "Closed", "all"],
        ["view"] = ["everyone", "mine", "unassigned", "overdue", "dueSoon", "responseLate"],
        ["dir"] = ["asc", "desc"],
        ["search"] = null, ["siteId"] = null, ["priority"] = null, ["type"] = null, ["tradeId"] = null, ["assetId"] = null, ["assetGroupId"] = null, ["locationId"] = null,
        ["assigneeId"] = null, ["teamId"] = null, ["createdFrom"] = null, ["createdTo"] = null, ["dueFrom"] = null, ["dueTo"] = null, ["source"] = null, ["completedFrom"] = null,
        ["completedTo"] = null, ["cancelReasonId"] = null, ["onlyWhenStopped"] = null, ["groupId"] = null, ["symptomId"] = null, ["causeId"] = null, ["remedyId"] = null,
        ["inFailureTree"] = null, ["codeCheck"] = null, ["sort"] = null,
    };

    /// <summary>The cleaned address (no leading "?"), or null when nothing known is left.</summary>
    public static string? Clean(string? query)
    {
        var kept = new List<KeyValuePair<string, string>>();
        foreach (var part in (query ?? "").TrimStart().TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string key, value;
            try { (key, value) = (Uri.UnescapeDataString(part[..eq].Replace('+', ' ')), Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' ')).Trim()); }
            catch (UriFormatException) { continue; }
            if (!Known.TryGetValue(key, out var allowed) || value.Length == 0 || value.Length > DashboardBoardEndpoints.MaxQueryValue || value.Any(char.IsControl)) continue;
            if (allowed is not null && !allowed.Contains(value)) continue;
            if (kept.Any(k => k.Key == key)) continue; // the first one counts
            kept.Add(new(key, value));
        }
        var text = string.Join("&", kept.Select(k => $"{k.Key}={Uri.EscapeDataString(k.Value)}"));
        return text.Length == 0 || text.Length > DashboardBoardEndpoints.MaxQuery ? null : text;
    }
}
