using System.Security.Claims;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Dashboards;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Dashboards;

/// <summary>
/// The bulletin board (0.36.0): short posts for everyone, one site or some roles, shown while they run. Anyone signed in reads the board; posting
/// needs "bulletin.manage". A manager whose access is limited to some sites (the context has a site list) posts only for those sites, never for
/// everyone, and changes only posts of those sites; the site filter already hides the rest. Nothing is e-mailed or pushed when a post goes up.
/// </summary>
public static class BulletinEndpoints
{
    public const int BoardSize = 20;

    /// <summary>A post as sent. On a change, a missing start keeps the one it has; on a new post it is now.</summary>
    public sealed record BulletinInput(string? Title, string? Body, Guid? SiteId, List<Guid>? RoleIds, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, bool Pinned);

    public sealed record BulletinPostDto(Guid Id, string Title, string Body, Guid? SiteId, string? SiteName, List<Guid> RoleIds, DateTimeOffset StartsAt, DateTimeOffset? EndsAt,
        bool Pinned, string? CreatedByName, DateTimeOffset CreatedAt);

    /// <summary>A post in the manager's list: the same, and whether this manager may change it.</summary>
    public sealed record ManagedPostDto(Guid Id, string Title, string Body, Guid? SiteId, string? SiteName, List<Guid> RoleIds, DateTimeOffset StartsAt, DateTimeOffset? EndsAt,
        bool Pinned, string? CreatedByName, DateTimeOffset CreatedAt, bool CanEdit);

    private static Guid Me(HttpContext http) => Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// <summary>A site-limited manager changes only posts of a site: one for everyone reaches sites they can't see.</summary>
    private static bool CanChange(CmmsDbContext db, BulletinPost p) => p.SiteId is not null || db.CurrentSiteIds is null;

    public static void MapBulletinEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/bulletin").WithTags("Bulletin").RequireAuthorization();

        // The board for me: started, not ended, for my site or everyone, for my role or every role. Pinned first, then newest.
        g.MapGet("/", async (HttpContext http, CmmsDbContext db, CancellationToken ct) =>
        {
            var roles = await TargetAccess.RoleIdsAsync(db, Me(http), ct);
            var now = DateTimeOffset.UtcNow;
            var rows = await db.BulletinPosts.AsNoTracking().Where(p => p.StartsAt <= now && (p.EndsAt == null || p.EndsAt > now))
                .OrderByDescending(p => p.Pinned).ThenByDescending(p => p.StartsAt).ThenByDescending(p => p.CreatedAt).ToListAsync(ct);
            var shown = rows.Where(p => p.RoleIds.Count == 0 || p.RoleIds.Any(roles.Contains)).Take(BoardSize).ToList();
            var (sites, names) = await NamesAsync(db, shown, ct);
            return shown.Select(p => Dto(p, sites, names)).ToList();
        });

        // Every post the manager can see, the expired and the coming ones too, newest first.
        g.MapGet("/all", async (CmmsDbContext db, int page = 1, int pageSize = 50, CancellationToken ct = default) =>
        {
            var paged = await db.BulletinPosts.AsNoTracking().OrderByDescending(p => p.StartsAt).ThenByDescending(p => p.CreatedAt).ToPagedAsync(page, pageSize, ct, maxPageSize: 100);
            var (sites, names) = await NamesAsync(db, paged.Items, ct);
            return new PagedResult<ManagedPostDto>(paged.Items.Select(p => Managed(db, p, sites, names)).ToList(), paged.Total, paged.Page, paged.PageSize);
        }).RequirePermission(Permissions.BulletinManage);

        // The roles a post can be limited to. The roles page is for user managers; posting is for bulletin managers, so they get the names only.
        g.MapGet("/roles", async (CmmsDbContext db, CancellationToken ct) =>
            await db.Roles.AsNoTracking().OrderBy(r => r.Name).Select(r => new { r.Id, r.Name }).ToListAsync(ct)).RequirePermission(Permissions.BulletinManage);

        g.MapPost("/", async (BulletinInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var row = new BulletinPost { Title = "", Body = "" };
            if (await ApplyAsync(row, input, null, db, ct) is { } refusal) return refusal;
            db.BulletinPosts.Add(row);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { row.Id });
        }).RequirePermission(Permissions.BulletinManage);

        g.MapPut("/{id:guid}", async (Guid id, BulletinInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            if (await db.BulletinPosts.FirstOrDefaultAsync(p => p.Id == id, ct) is not { } row) return Results.NotFound();
            if (!CanChange(db, row)) return Results.Forbid();
            if (await ApplyAsync(row, input, row, db, ct) is { } refusal) return refusal;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { row.Id });
        }).RequirePermission(Permissions.BulletinManage);

        g.MapDelete("/{id:guid}", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            if (await db.BulletinPosts.FirstOrDefaultAsync(p => p.Id == id, ct) is not { } row) return Results.NotFound();
            if (!CanChange(db, row)) return Results.Forbid();
            db.BulletinPosts.Remove(row);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.BulletinManage);
    }

    /// <summary>
    /// Checks the input and copies it onto the row; null when it holds, else the 400. The site must be one the person sees, and a site-limited person
    /// must give one. Roles must exist, except the ones the post already holds: a role deleted since must not stop an edit.
    /// </summary>
    private static async Task<IResult?> ApplyAsync(BulletinPost row, BulletinInput i, BulletinPost? existing, CmmsDbContext db, CancellationToken ct)
    {
        var v = new Validator();
        var title = i.Title.Clean();
        var body = i.Body?.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        v.Required("title", title, "Title", BulletinPost.MaxTitle).Required("body", body, "Body", BulletinPost.MaxBody);

        if (i.SiteId is null && db.CurrentSiteIds is not null) v.Add("siteId", "People with limited access post for a site of their own.");
        else if (i.SiteId is { } site && !await db.Sites.AnyAsync(s => s.Id == site, ct)) v.Add("siteId", "Choose a site you can see.");

        var roles = (i.RoleIds ?? []).Distinct().ToList();
        var asked = roles.Where(r => existing is null || !existing.RoleIds.Contains(r)).ToList();
        if (asked.Count > 0 && await db.Roles.CountAsync(r => asked.Contains(r.Id), ct) != asked.Count) v.Add("roleIds", "Choose roles from the list.");

        var starts = i.StartsAt ?? existing?.StartsAt ?? DateTimeOffset.UtcNow;
        v.When(i.EndsAt is { } ends && ends <= starts, "endsAt", "The end must be after the start.");
        if (!v.IsValid) return v.Problem();

        row.Title = title!; row.Body = body!; row.SiteId = i.SiteId; row.RoleIds = roles; row.StartsAt = starts; row.EndsAt = i.EndsAt; row.Pinned = i.Pinned;
        return null;
    }

    /// <summary>The names of the posts' sites and posters. A site the person doesn't see can't be on a post they see, so the filtered lookup finds them all.</summary>
    private static async Task<(Dictionary<Guid, string> Sites, Dictionary<Guid, string> Users)> NamesAsync(CmmsDbContext db, IReadOnlyList<BulletinPost> rows, CancellationToken ct)
    {
        var siteIds = rows.Where(r => r.SiteId is not null).Select(r => r.SiteId!.Value).Distinct().ToList();
        var userIds = rows.Where(r => r.CreatedById is not null).Select(r => r.CreatedById!.Value).Distinct().ToList();
        var sites = siteIds.Count == 0 ? [] : await db.Sites.AsNoTracking().Where(s => siteIds.Contains(s.Id)).Select(s => new { s.Id, s.Name }).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var users = userIds.Count == 0 ? [] : await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return (sites, users);
    }

    private static BulletinPostDto Dto(BulletinPost p, Dictionary<Guid, string> sites, Dictionary<Guid, string> users) =>
        new(p.Id, p.Title, p.Body, p.SiteId, p.SiteId is { } s ? sites.GetValueOrDefault(s) : null, p.RoleIds, p.StartsAt, p.EndsAt, p.Pinned,
            p.CreatedById is { } u ? users.GetValueOrDefault(u) : null, p.CreatedAt);

    private static ManagedPostDto Managed(CmmsDbContext db, BulletinPost p, Dictionary<Guid, string> sites, Dictionary<Guid, string> users) =>
        new(p.Id, p.Title, p.Body, p.SiteId, p.SiteId is { } s ? sites.GetValueOrDefault(s) : null, p.RoleIds, p.StartsAt, p.EndsAt, p.Pinned,
            p.CreatedById is { } u ? users.GetValueOrDefault(u) : null, p.CreatedAt, CanChange(db, p));
}
