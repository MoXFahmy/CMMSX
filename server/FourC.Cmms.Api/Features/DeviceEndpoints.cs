using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>Signed-in devices: everyone sees and signs out their own; administrators (Manage users) anyone's.</summary>
public static class DeviceEndpoints
{
    public static void MapDeviceEndpoints(this RouteGroupBuilder api)
    {
        // The support account (0.30.1) has no devices of its own: its sessions are visits, ended from the console or by Leave.
        var me = api.MapGroup("/auth/me/devices").WithTags("Devices").RequireAuthorization().NotForSupport();

        me.MapGet("/", async (HttpContext http, CmmsDbContext db, ITenantContext ctx, CancellationToken ct) =>
            await ListAsync(db, ctx.UserId!.Value, await Sessions.CurrentAsync(http), ct));

        me.MapPost("/{id:guid}/sign-out", async (Guid id, CmmsDbContext db, ITenantContext ctx, IMemoryCache cache, CancellationToken ct) =>
        {
            var device = await db.UserSessions.Where(s => s.Id == id && s.UserId == ctx.UserId).Select(s => s.DeviceName).FirstOrDefaultAsync(ct);
            if (device is null) return Results.NotFound();
            await Sessions.RevokeAsync(db, cache, db.UserSessions.Where(s => s.Id == id), ct);
            SignedOutEvent(db, ctx.UserId!.Value, device);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { ok = true });
        });

        me.MapPost("/sign-out-others", async (HttpContext http, CmmsDbContext db, ITenantContext ctx, IMemoryCache cache, CancellationToken ct) =>
        {
            var current = await Sessions.CurrentAsync(http);
            await Sessions.RevokeAsync(db, cache, db.UserSessions.Where(s => s.UserId == ctx.UserId && s.Id != current), ct);
            // Also sign-ins from before 0.4.0 that have not been used since (they have no device session yet).
            await db.Users.Where(u => u.Id == ctx.UserId).ExecuteUpdateAsync(x => x.SetProperty(u => u.SignedOutBefore, DateTimeOffset.UtcNow), ct);
            SignedOutEvent(db, ctx.UserId!.Value, "Other devices");
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { ok = true });
        });

        // Every device including this one (0.30.0): this request is the last that works, and the next says the sign-in ended. Ends every sign-in
        // as an administrator's force-out does, e-mailed password links included; who did it is the entry's person.
        me.MapPost("/sign-out-everywhere", async (CmmsDbContext db, ITenantContext ctx, IMemoryCache cache, CancellationToken ct) =>
        {
            var user = await db.Users.FirstAsync(u => u.Id == ctx.UserId, ct);
            await EndSignInsAsync(db, cache, user, DateTimeOffset.UtcNow, ct); // a sign-in half way through (password passed) can't finish either
            AuditLog.Event(db, "AppUser", user.Id, "SignedOutEverywhere");
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { ok = true });
        });

        var users = api.MapGroup("/users/{userId:guid}/devices").WithTags("Devices").RequirePermission(Permissions.UsersManage);

        // An administrator looking at their own devices sees which one they're on.
        users.MapGet("/", async (Guid userId, HttpContext http, CmmsDbContext db, CancellationToken ct) =>
        {
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId && u.TenantId == db.CurrentTenantId && !u.IsSupportAccount, ct);
            if (user is null) return Results.NotFound();
            if (await UserAccessRules.OutsideAsync(db, Access.Of(http) ?? UserAccess.Everything, user, ct) is { } outside) throw new DomainException(outside);
            return Results.Ok(await ListAsync(db, userId, await Sessions.CurrentAsync(http), ct));
        });

        // Every live phone and browser session of the organization (0.42.0), within the caller's reach.
        api.MapGet("/devices", ListAllAsync).WithTags("Devices").RequirePermission(Permissions.UsersManage);

        api.MapPost("/users/{userId:guid}/sign-out-everywhere", ForceOutAsync).WithTags("Devices").RequirePermission(Permissions.UsersManage);

        users.MapPost("/{id:guid}/sign-out", async (Guid userId, Guid id, CmmsDbContext db, IMemoryCache cache, HttpContext http, CancellationToken ct) =>
        {
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId && u.TenantId == db.CurrentTenantId && !u.IsSupportAccount, ct);
            if (user is null) return Results.NotFound();
            if (await UserAccessRules.OutsideAsync(db, Access.Of(http) ?? UserAccess.Everything, user, ct) is { } outside) throw new DomainException(outside);
            var device = await db.UserSessions.Where(s => s.Id == id && s.UserId == userId).Select(s => s.DeviceName).FirstOrDefaultAsync(ct);
            if (device is null) return Results.NotFound();
            await Sessions.RevokeAsync(db, cache, db.UserSessions.Where(s => s.Id == id), ct);
            SignedOutEvent(db, userId, device);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { ok = true });
        });
    }

    /// <summary>A signed-in device in the organization's list (0.42.0): who, which app and view versions, when it last synced and how many changes wait on it.</summary>
    public sealed record DeviceRow(Guid Id, Guid UserId, string PersonName, string? Email, string DeviceName, string? AppVersion, string? ViewVersion, DateTimeOffset CreatedAt,
        DateTimeOffset LastSeenAt, DateTimeOffset? LastSyncAt, short? PendingActions, bool Push, string? Country);

    private const int MaxDevicesPage = 200;

    /// <summary>
    /// <c>GET /api/devices?appOnly&amp;notSyncedDays&amp;search&amp;page&amp;pageSize</c>: live sessions (not signed out, not past their expiry) of people the caller may manage,
    /// the support account left out. A caller limited to places sees only people whose access is inside theirs, decided before the paging so the total counts
    /// what they see.
    /// </summary>
    private static async Task<PagedResult<DeviceRow>> ListAllAsync(HttpContext http, CmmsDbContext db, bool? appOnly, int? notSyncedDays, string? search, int? page, int? pageSize,
        CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var live = db.UserSessions.AsNoTracking().Where(s => s.RevokedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now));
        var people = db.Users.AsNoTracking().Where(u => u.TenantId == db.CurrentTenantId && !u.IsSupportAccount);
        var access = Access.Of(http) ?? UserAccess.Everything;
        if (access.Limited)
        {
            var withSessions = await live.Select(s => s.UserId).Distinct().ToListAsync(ct);
            var kept = new List<Guid>();
            foreach (var u in await people.Where(u => withSessions.Contains(u.Id)).ToListAsync(ct))
                if (await UserAccessRules.OutsideAsync(db, access, u, ct) is null) kept.Add(u.Id);
            people = people.Where(u => kept.Contains(u.Id));
        }
        var q = from s in live join u in people on s.UserId equals u.Id select new { s, u };
        if (appOnly == true) q = q.Where(x => x.s.AppSession);
        if (notSyncedDays is >= 0 and var days)
        {
            var cutoff = now.AddDays(-days);
            q = q.Where(x => x.s.LastSyncAt == null || x.s.LastSyncAt < cutoff);
        }
        if (search.Clean() is { } term)
            q = q.Where(x => x.u.FullName.Contains(term) || (x.u.Email != null && x.u.Email.Contains(term)) || x.s.DeviceName.Contains(term));
        return await q.OrderBy(x => x.u.FullName).ThenBy(x => x.u.Id).ThenByDescending(x => x.s.LastSeenAt).ThenBy(x => x.s.Id)
            .Select(x => new DeviceRow(x.s.Id, x.s.UserId, x.u.FullName, x.u.Email, x.s.DeviceName, x.s.AppVersion, x.s.ViewVersion, x.s.CreatedAt, x.s.LastSeenAt, x.s.LastSyncAt,
                x.s.PendingActions, x.s.PushToken != null, x.s.Country))
            .ToPagedAsync(page ?? 1, pageSize ?? 50, ct, MaxDevicesPage);
    }

    public sealed record ForceOutRequest(bool ResetTwoStep, bool MustChangePassword);

    public const string OwnTwoStep = "Ask another administrator to reset your two-step sign-in.";

    /// <summary>
    /// <c>POST /api/users/{userId}/sign-out-everywhere</c> (0.30.0, §6.7): an administrator ends every session of a person within their access, and
    /// any sign-in half way through (a new security stamp and <c>SignedOutBefore</c>). Optionally resets their two-step (R2: everything, passkeys
    /// included, so they can sign in and set it up again; they are e-mailed) and makes them choose a new password at the next sign-in. Resetting
    /// your own two-step is refused: someone else must, or it is the way round a stolen session.
    /// </summary>
    private static async Task<IResult> ForceOutAsync(Guid userId, [Microsoft.AspNetCore.Mvc.FromBody] ForceOutRequest? req, HttpContext http, CmmsDbContext db, ITenantContext ctx, IMemoryCache cache,
        UserManager<AppUser> um, EmailOutbox mail, CancellationToken ct)
    {
        var resetTwoStep = req?.ResetTwoStep == true;
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.TenantId == db.CurrentTenantId && !u.IsSupportAccount, ct);
        if (user is null) return Results.NotFound();
        if (await UserAccessRules.OutsideAsync(db, Access.Of(http) ?? UserAccess.Everything, user, ct) is { } outside) throw new DomainException(outside);
        if (resetTwoStep && userId == ctx.UserId) throw new DomainException(OwnTwoStep);
        await EndSignInsAsync(db, cache, user, DateTimeOffset.UtcNow, ct);
        var changes = new Dictionary<string, object?>();
        if (req?.MustChangePassword == true) { user.MustChangePassword = true; changes["MustChangePassword"] = new { to = true }; }
        AuditLog.Event(db, "AppUser", userId, "SignedOutEverywhere", changes.Count == 0 ? null : changes);
        if (resetTwoStep)
        {
            TwoStepUser.Clear(user);
            await SignInGate.ClearPasskeysAsync(um, user);
            AuditLog.Event(db, "AppUser", userId, "TwoStepReset");
            var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == user.TenantId, ct);
            var actor = await db.Users.AsNoTracking().Where(u => u.Id == ctx.UserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
            await mail.TwoStepNoticeAsync(db, tenant, user, TwoStepNotice.ResetByAdmin, actor, ct);
        }
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { ok = true });
    }

    /// <summary>
    /// Ends every sign-in of a person: each session, any password link already e-mailed, older sign-ins (<c>SignedOutBefore</c>) and any sign-in
    /// half way through (a new security stamp). Shared by a person's own sign-out everywhere, an administrator's force-out and the console's two-step
    /// reset; the caller saves.
    /// </summary>
    internal static async Task EndSignInsAsync(CmmsDbContext db, IMemoryCache cache, AppUser user, DateTimeOffset now, CancellationToken ct)
    {
        await Sessions.RevokeAsync(db, cache, db.UserSessions.Where(s => s.UserId == user.Id), ct);
        await PasswordLinks.EndAllAsync(db, user.Id, now, ct); // links e-mailed before no longer work, as with the console's sign-out
        user.SignedOutBefore = now;
        user.SecurityStamp = Guid.NewGuid().ToString("N"); // a pending ticket (between the password and the second step) is refused too
    }

    /// <summary>A device signed out, on the person's record in the activity log (0.25.0); who did it is the entry's person.</summary>
    private static void SignedOutEvent(CmmsDbContext db, Guid userId, string device) =>
        FourC.Cmms.Core.Auditing.AuditLog.Event(db, "AppUser", userId, "DeviceSignedOut", new Dictionary<string, object?> { ["Device"] = new { to = device } });

    /// <summary>Devices still signed in: not signed out, and not past when their sign-in runs out.</summary>
    private static async Task<List<object>> ListAsync(CmmsDbContext db, Guid userId, Guid? current, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        return (await db.UserSessions.AsNoTracking().Where(s => s.UserId == userId && s.RevokedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now))
                .OrderByDescending(s => s.LastSeenAt).ToListAsync(ct))
            .Select(s => (object)new { s.Id, s.DeviceName, s.CreatedAt, s.LastSeenAt, s.Country, Current = s.Id == current }).ToList();
    }
}
