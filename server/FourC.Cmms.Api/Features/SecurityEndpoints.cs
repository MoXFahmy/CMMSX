using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>Settings › Security (0.25.0): password rules, one session per person and activity retention.</summary>
public static class SecurityEndpoints
{
    public sealed record SecurityInput(int PasswordMinLength, int PasswordExpiryDays, int PasswordHistory, bool OneSessionPerUser, int? ActivityRetentionMonths);

    public sealed record TwoStepInput(string[]? RequireFor);

    public sealed record NetworksInput(string[]? Ranges, bool CoverApiKeys, bool ConfirmClientNetworks = false);

    public sealed record AlertsInput(bool On);

    public sealed record SessionsInput(int? IdleMinutes, int? MaxSessionHours);

    public const string IdleChoice = "Choose how long a sign-in may go unused from the list.";
    public const string MaxChoice = "Choose the longest a sign-in may last from the list.";

    private static object SessionsView(SecuritySettings s) => new { idleMinutes = s.IdleMinutes, maxSessionHours = s.MaxSessionHours };

    private static IResult TwoStepProblem() => new Validator().When(true, "requireFor", "Choose who must use two-step sign-in from the list.").Problem();

    private static async Task<object> TwoStepViewAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct)
    {
        var groups = await TwoStepRules.GroupsAsync(db, tenantId, ct);
        var (asked, already) = await TwoStepRules.PreviewAsync(db, groups, ct);
        return new { requireFor = TwoStepRules.ToNames(groups), asked, already };
    }

    private static object NetworksView(SecuritySettings security, HttpContext http) =>
        new { ranges = security.AllowedNetworks, coverApiKeys = security.NetworksCoverApiKeys, yourAddress = OrgNetworks.Shown(http) };

    public static void MapSecurityEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/settings/security").WithTags("Settings").RequirePermission(Permissions.SettingsManage);
        g.MapGet("/", async (CmmsDbContext db, CancellationToken ct) =>
            (await db.Tenants.AsNoTracking().Where(t => t.Id == db.CurrentTenantId).Select(t => t.Settings).FirstAsync(ct)).Security);

        g.MapPut("/", async (SecurityInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var v = new Validator()
                .When(i.PasswordMinLength is < 8 or > 64, "passwordMinLength", "Enter a minimum length from 8 to 64.")
                .When(i.PasswordExpiryDays != 0 && i.PasswordExpiryDays is < 30 or > 730, "passwordExpiryDays", "Enter 0 (never) or 30 to 730 days.")
                .When(i.PasswordHistory is < 0 or > 24, "passwordHistory", "Enter 0 to 24.")
                .When(i.ActivityRetentionMonths is < 12 or > 120, "activityRetentionMonths", "Keep at least 12 months, at most 120, or leave it empty.");
            if (!v.IsValid) return v.Problem();
            var tenant = await db.Tenants.FirstAsync(t => t.Id == db.CurrentTenantId, ct);
            // Start from the stored settings and change only these five: the 0.30.0 rules are saved on their own (R21).
            var settings = tenant.Settings;
            var after = settings.Security;
            var before = (after.PasswordMinLength, after.PasswordExpiryDays, after.PasswordHistory, after.OneSessionPerUser, after.ActivityRetentionMonths);
            after.PasswordMinLength = i.PasswordMinLength; after.PasswordExpiryDays = i.PasswordExpiryDays; after.PasswordHistory = i.PasswordHistory;
            after.OneSessionPerUser = i.OneSessionPerUser; after.ActivityRetentionMonths = i.ActivityRetentionMonths;
            // Each changed rule, old and new, in the activity log.
            var changes = new Dictionary<string, object?>();
            void Diff(string key, object? from, object? to) { if (!Equals(from, to)) changes[$"security.{key}"] = new { from, to }; }
            Diff("passwordMinLength", before.PasswordMinLength, after.PasswordMinLength);
            Diff("passwordExpiryDays", before.PasswordExpiryDays, after.PasswordExpiryDays);
            Diff("passwordHistory", before.PasswordHistory, after.PasswordHistory);
            Diff("oneSessionPerUser", before.OneSessionPerUser, after.OneSessionPerUser);
            Diff("activityRetentionMonths", before.ActivityRetentionMonths, after.ActivityRetentionMonths);
            tenant.Settings = settings;
            db.Entry(tenant).Property(t => t.Settings).IsModified = true;
            if (changes.Count > 0) AuditLog.Event(db, "Tenant", tenant.Id, "SettingsChanged", changes);
            await db.SaveChangesAsync(ct);
            return Results.Ok(after);
        });

        // Who must use two-step sign-in (0.30.0), saved on its own.
        g.MapGet("/two-step", async (CmmsDbContext db, CancellationToken ct) => await TwoStepViewAsync(db, db.CurrentTenantId!.Value, ct));

        g.MapPut("/two-step", async (TwoStepInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            // A list is needed: an empty one means nobody, but a missing one is refused rather than read as "nobody" (D7).
            if (i.RequireFor is null || TwoStepRules.Parse(i.RequireFor) is not { } groups) return TwoStepProblem();
            var tenant = await db.Tenants.FirstAsync(t => t.Id == db.CurrentTenantId, ct);
            var settings = tenant.Settings;
            var from = settings.Security.RequireTwoStepFor;
            if (from != groups)
            {
                settings.Security.RequireTwoStepFor = groups;
                tenant.Settings = settings;
                db.Entry(tenant).Property(t => t.Settings).IsModified = true;
                AuditLog.Event(db, "Tenant", tenant.Id, "SettingsChanged", new Dictionary<string, object?>
                {
                    ["security.requireTwoStepFor"] = new { from = string.Join(", ", TwoStepRules.ToNames(from)), to = string.Join(", ", TwoStepRules.ToNames(groups)) },
                });
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(await TwoStepViewAsync(db, tenant.Id, ct));
        });

        // Allowed networks for office users (0.30.0, D8), saved on their own. Your address is shown to you and never stored.
        g.MapGet("/networks", async (HttpContext http, CmmsDbContext db, CancellationToken ct) => NetworksView(
            (await db.Tenants.AsNoTracking().Where(t => t.Id == db.CurrentTenantId).Select(t => t.Settings).FirstAsync(ct)).Security, http));

        g.MapPut("/networks", async (NetworksInput i, HttpContext http, CmmsDbContext db, IMemoryCache cache, IConfiguration config, CancellationToken ct) =>
        {
            // In a CWorks visit (0.30.1) the address is CWorks', not the client's: the own-address rule is skipped, and a list needs the tick instead.
            var visit = SupportVisits.Of(http) is not null;
            var (networks, problems) = OrgNetworks.Check(i.Ranges, OrgNetworks.PublicAddress(http), skipOwnAddress: visit);
            if (visit && networks is { Count: > 0 } && !i.ConfirmClientNetworks) problems.Add("confirmClientNetworks", SupportVisits.ConfirmClientNetworks);
            if (networks is null || !problems.IsValid) return problems.Problem();
            var tenant = await db.Tenants.FirstAsync(t => t.Id == db.CurrentTenantId, ct);
            var settings = tenant.Settings;
            var security = settings.Security;
            var from = security.AllowedNetworks.ToList();
            var to = networks.Select(OrgNetworks.Canonical).ToList();
            var changes = new Dictionary<string, object?>();
            if (!from.SequenceEqual(to)) changes["security.allowedNetworks"] = new { from = string.Join(", ", from), to = string.Join(", ", to) };
            // Keys are only covered by a list: with no list the tick is off, so a later list starts the way the administrator sees it.
            var cover = to.Count > 0 && i.CoverApiKeys;
            if (security.NetworksCoverApiKeys != cover) changes["security.networksCoverApiKeys"] = new { from = security.NetworksCoverApiKeys, to = cover };
            if (changes.Count > 0)
            {
                security.AllowedNetworks = to;
                security.NetworksCoverApiKeys = cover;
                tenant.Settings = settings;
                db.Entry(tenant).Property(t => t.Settings).IsModified = true;
                AuditLog.Event(db, "Tenant", tenant.Id, "SettingsChanged", changes);
                await db.SaveChangesAsync(ct);
            }
            OrgNetworks.Invalidate(cache, tenant.Id);
            return Results.Ok(NetworksView(security, http));
        });

        // E-mail people about a sign-in from a new device or country (0.30.0), saved on its own. Off by default.
        g.MapGet("/alerts", async (CmmsDbContext db, CancellationToken ct) =>
            new { on = (await db.Tenants.AsNoTracking().Where(t => t.Id == db.CurrentTenantId).Select(t => t.Settings).FirstAsync(ct)).Security.SignInAlerts });

        g.MapPut("/alerts", async (AlertsInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var tenant = await db.Tenants.FirstAsync(t => t.Id == db.CurrentTenantId, ct);
            var settings = tenant.Settings;
            var from = settings.Security.SignInAlerts;
            if (from != i.On)
            {
                settings.Security.SignInAlerts = i.On;
                tenant.Settings = settings;
                db.Entry(tenant).Property(t => t.Settings).IsModified = true;
                AuditLog.Event(db, "Tenant", tenant.Id, "SettingsChanged", new Dictionary<string, object?> { ["security.signInAlerts"] = new { from, to = i.On } });
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(new { on = i.On });
        });

        // How long browser sign-ins may go unused and last in all (0.30.0), saved on their own. Empty = today's behaviour; the Android app is exempt.
        g.MapGet("/sessions", async (CmmsDbContext db, CancellationToken ct) =>
            SessionsView(await PasswordRules.SettingsAsync(db, db.CurrentTenantId!.Value, ct)));

        g.MapPut("/sessions", async (SessionsInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var v = new Validator()
                .When(i.IdleMinutes is { } m && !SessionLimits.IdleChoices.Contains(m), "idleMinutes", IdleChoice)
                .When(i.MaxSessionHours is { } h && !SessionLimits.MaxChoices.Contains(h), "maxSessionHours", MaxChoice);
            if (!v.IsValid) return v.Problem();
            var tenant = await db.Tenants.FirstAsync(t => t.Id == db.CurrentTenantId, ct);
            var settings = tenant.Settings;
            var security = settings.Security;
            var changes = new Dictionary<string, object?>();
            if (security.IdleMinutes != i.IdleMinutes) changes["security.idleMinutes"] = new { from = security.IdleMinutes, to = i.IdleMinutes };
            if (security.MaxSessionHours != i.MaxSessionHours) changes["security.maxSessionHours"] = new { from = security.MaxSessionHours, to = i.MaxSessionHours };
            if (changes.Count > 0)
            {
                security.IdleMinutes = i.IdleMinutes;
                security.MaxSessionHours = i.MaxSessionHours;
                tenant.Settings = settings;
                db.Entry(tenant).Property(t => t.Settings).IsModified = true;
                AuditLog.Event(db, "Tenant", tenant.Id, "SettingsChanged", changes);
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(SessionsView(security));
        });

        // The Overview tab (0.30.0): coverage, administrators, API keys, quiet accounts, who is signed in without a required two-step, the review's due date.
        g.MapGet("/overview", async (HttpContext http, CmmsDbContext db, PermissionService perms, CancellationToken ct) =>
            SecurityOverview.Limited(http) ? SecurityOverview.Refused() : Results.Ok(await SecurityOverview.BuildAsync(db, perms, DateTimeOffset.UtcNow, ct)));

        g.MapPost("/sign-out-uncovered", async (HttpContext http, CmmsDbContext db, PermissionService perms, IMemoryCache cache, ITenantContext ctx, CancellationToken ct) =>
            SecurityOverview.Limited(http) ? SecurityOverview.Refused()
                : Results.Ok(new { signedOut = await SecurityOverview.SignOutUncoveredAsync(db, perms, cache, ctx.UserId, DateTimeOffset.UtcNow, ct) }));

        // How many people a choice would ask to set it up, before it is saved.
        g.MapPost("/two-step/preview", async (TwoStepInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            if (TwoStepRules.Parse(i.RequireFor) is not { } groups) return TwoStepProblem();
            var (asked, already) = await TwoStepRules.PreviewAsync(db, groups, ct);
            return Results.Ok(new { asked, already });
        });
    }
}
