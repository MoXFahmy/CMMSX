using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>Settings › Security (0.25.0): password rules, one session per person and activity retention.</summary>
public static class SecurityEndpoints
{
    public sealed record SecurityInput(int PasswordMinLength, int PasswordExpiryDays, int PasswordHistory, bool OneSessionPerUser, int? ActivityRetentionMonths);

    public sealed record TwoStepInput(string[]? RequireFor);

    private static IResult TwoStepProblem() => new Validator().When(true, "requireFor", "Choose who must use two-step sign-in from the list.").Problem();

    private static async Task<object> TwoStepViewAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct)
    {
        var groups = await TwoStepRules.GroupsAsync(db, tenantId, ct);
        var (asked, already) = await TwoStepRules.PreviewAsync(db, groups, ct);
        return new { requireFor = TwoStepRules.ToNames(groups), asked, already };
    }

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
            if (TwoStepRules.Parse(i.RequireFor) is not { } groups) return TwoStepProblem();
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

        // How many people a choice would ask to set it up, before it is saved.
        g.MapPost("/two-step/preview", async (TwoStepInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            if (TwoStepRules.Parse(i.RequireFor) is not { } groups) return TwoStepProblem();
            var (asked, already) = await TwoStepRules.PreviewAsync(db, groups, ct);
            return Results.Ok(new { asked, already });
        });
    }
}
