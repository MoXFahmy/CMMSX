using FourC.Cmms.Core.Common;
using System.Text.RegularExpressions;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Core.Services;

public static partial class TenantProvisioning
{
    public static readonly (string Name, string Description, string[] Permissions)[] DefaultRoles =
    [
        ("Administrator", "Full access to everything in the organization", Permissions.All.Select(p => p.Code).ToArray()),
        ("Maintenance Manager", "Manages assets, locations, people and all maintenance work",
            Permissions.All.Select(p => p.Code).Where(c => c is not Permissions.UsersManage and not Permissions.SettingsManage).ToArray()),
        ("Technician", "Executes work orders and raises requests",
            [Permissions.DashboardView, Permissions.LocationsView, Permissions.AssetsView, Permissions.PeopleView, Permissions.RequestsView, Permissions.RequestsCreate,
             Permissions.WorkOrdersView, Permissions.WorkOrdersCreate, Permissions.WorkOrdersExecute, Permissions.PmView, Permissions.MetersRecord, Permissions.InventoryView, Permissions.InventoryTransact,
             Permissions.PurchasingRequest, Permissions.ContractsView, Permissions.AssetsNameplate]),
        ("Requester", "Submits and follows their own work requests", [Permissions.RequestsCreate, Permissions.LocationsView, Permissions.AssetsView]),
        ("Viewer", "Read-only access", [Permissions.DashboardView, Permissions.LocationsView, Permissions.AssetsView, Permissions.PeopleView, Permissions.RequestsView, Permissions.WorkOrdersView, Permissions.PmView,
             Permissions.InventoryView, Permissions.PurchasingView, Permissions.ReportsView, Permissions.ContractsView]),
    ];

    public static readonly (string Code, string Name, string Color)[] DefaultTrades =
    [
        ("MECH", "Mechanical", "#868e96"), ("ELEC", "Electrical", "#fab005"), ("HVAC", "HVAC", "#228be6"), ("CIVIL", "Civil / Building", "#fd7e14"),
        ("INST", "Instrumentation", "#7950f2"), ("PLMB", "Plumbing", "#15aabf"), ("GEN", "General", "#40c057"),
    ];

    public static readonly (string Code, string Name)[] DefaultFailureCodes =
    [
        ("WEAR", "Wear and tear"), ("ELEC", "Electrical fault"), ("LUBE", "Lubrication failure"), ("MISU", "Misuse / operator error"),
        ("LEAK", "Leak"), ("BLOCK", "Blockage / jam"), ("CTRL", "Control / sensor fault"), ("UNK", "Unknown"),
    ];

    /// <summary>Kinds of purchase order (0.16.0); the migration gives existing organizations the same list.</summary>
    /// <summary>Kinds of service contract (0.17.0); the migration gives existing organizations the same list.</summary>
    public static readonly (string Code, string Name)[] DefaultContractTypes = [("MAINT", "Maintenance"), ("INSP", "Inspection"), ("LEASE", "Lease"), ("WARR", "Warranty")];

    /// <summary>Time away and extra time (0.19.0); the migration gives existing organizations the same list.</summary>
    public static readonly (string Code, string Name, string Color, Planning.AvailabilityKind Kind)[] DefaultAvailabilityTypes =
    [
        ("HOL", "Holiday", "#40c057", Planning.AvailabilityKind.Away), ("SICK", "Sick leave", "#fa5252", Planning.AvailabilityKind.Away),
        ("TRAIN", "Training", "#7950f2", Planning.AvailabilityKind.Away), ("MEET", "Meeting", "#fab005", Planning.AvailabilityKind.Away),
        ("EXTRA", "Extra shift", "#228be6", Planning.AvailabilityKind.Extra),
    ];

    public static readonly (string Code, string Name)[] DefaultOrderTypes = [("PARTS", "Parts"), ("SERVICES", "Services"), ("CAPITAL", "Capital")];

    /// <summary>Why work is cancelled (0.10.0); the migration gives existing organizations the same list.</summary>
    public static readonly (string Code, string Name)[] DefaultCancelReasons =
    [
        ("DUP", "Duplicate"), ("NOTNEEDED", "No longer needed"), ("ERROR", "Raised in error"), ("OTHER", "Other"),
    ];

    public static readonly (string Code, string Name)[] DefaultPartGroups =
    [
        ("BEAR", "Bearings & seals"), ("ELEC", "Electrical"), ("MECH", "Mechanical"), ("FILT", "Filters"), ("LUBE", "Lubricants"),
        ("HYD", "Hydraulics & pneumatics"), ("CONS", "Consumables"), ("SAFE", "Safety"),
    ];

    public static readonly (string Code, string Name, string Color)[] DefaultCategories =
    [
        ("HVAC", "HVAC & Refrigeration", "#228be6"), ("ELEC", "Electrical", "#fab005"), ("MECH", "Mechanical", "#868e96"),
        ("PLMB", "Plumbing", "#15aabf"), ("FIRE", "Fire & Safety", "#fa5252"), ("PROD", "Production Equipment", "#7950f2"),
        ("VEH", "Vehicles & Mobile Equipment", "#40c057"), ("BLDG", "Building & Facilities", "#fd7e14"), ("IT", "IT & Communications", "#4c6ef5"),
        ("MED", "Medical Equipment", "#e64980"),
    ];

    public static string Slugify(string name)
    {
        var s = NonAlnum().Replace(name.Trim().ToLowerInvariant(), "-").Trim('-');
        return string.IsNullOrEmpty(s) ? "org" : s[..Math.Min(s.Length, 60)];
    }

    /// <summary>
    /// Creates a tenant with default roles and categories. The caller's DbContext must be bound to the new tenant id. With no
    /// <paramref name="adminPassword"/> (0.29.4: an organization CWorks creates) the administrator has no password yet: they are marked
    /// invited and choose one from the e-mailed link; no password history row is written.
    /// </summary>
    /// <param name="slug">The organization's short name, already checked by the caller; null = one made from the name (with -2, -3… when taken).</param>
    /// <param name="mapsOn">Self sign-up passes true (0.42.0); every other caller leaves maps off.</param>
    /// <param name="finish">
    /// Runs inside the creating transaction once the organization is saved (0.29.4: the console sets the plan and queues the invitation);
    /// it saves what it adds, and everything is committed together or not at all.
    /// </param>
    public static async Task<(Tenant Tenant, AppUser Admin)> CreateAsync(
        CmmsDbContext db, IPasswordHasher<AppUser> hasher, Guid tenantId, string orgName, string adminName, string adminEmail, string? adminPassword,
        bool seedCategories = true, string? language = null, CancellationToken ct = default,
        DateTimeOffset? signUpPendingSince = null, string? signUpTokenHash = null, DateTimeOffset? signUpTokenExpires = null,
        string? slug = null, Func<Tenant, AppUser, CancellationToken, Task>? finish = null, bool mapsOn = false)
    {
        slug ??= await FreeSlugAsync(db, orgName, ct);

        return await db.InTransactionAsync(async token =>
        {
        // Sign-up e-mail check (0.29.0): the pending state is saved with the organization itself, never after it.
        var tenant = new Tenant { Id = tenantId, Name = orgName.Trim(), Slug = slug,
            SignUpPendingSince = signUpPendingSince, SignUpTokenHash = signUpTokenHash, SignUpTokenExpires = signUpTokenExpires };
        if (language is not null && Languages.IsSupported(language)) tenant.Settings.DefaultLanguage = language;
        // Maps (0.42.0): on for self sign-up, off for everything else (the console, imports) until the organization switches it on.
        tenant.Settings.Maps.On = mapsOn;
        db.Tenants.Add(tenant);
        var roles = DefaultRoles.Select(r => new Role { TenantId = tenantId, Name = r.Name, Description = r.Description, Permissions = [.. r.Permissions], IsSystem = r.Name == "Administrator" }).ToList();
        db.Roles.AddRange(roles);
        if (seedCategories)
        {
            db.AssetCategories.AddRange(DefaultCategories.Select(c => new AssetCategory { TenantId = tenantId, Code = c.Code, Name = c.Name, Color = c.Color }));
            db.Trades.AddRange(DefaultTrades.Select(t => new FourC.Cmms.Core.People.Trade { TenantId = tenantId, Code = t.Code, Name = t.Name, Color = t.Color }));
            db.FailureCodes.AddRange(DefaultFailureCodes.Select(f => new FourC.Cmms.Core.Work.FailureCode { TenantId = tenantId, Code = f.Code, Name = f.Name }));
            db.PartGroups.AddRange(DefaultPartGroups.Select(g => new FourC.Cmms.Core.Inventory.PartGroup { TenantId = tenantId, Code = g.Code, Name = g.Name }));
            // The standard hazards and permit types (0.40.0), saved with everything else below.
            await FourC.Cmms.Core.Safety.StandardSafetyLists.AddAsync(db, tenantId, token);
        }
        // Cancel reasons are part of how work is cancelled, so every organization gets them (not only those seeding sample lists).
        db.CancelReasons.AddRange(DefaultCancelReasons.Select(r => new FourC.Cmms.Core.Work.CancelReason { TenantId = tenantId, Code = r.Code, Name = r.Name }));
        db.OrderTypes.AddRange(DefaultOrderTypes.Select(o => new FourC.Cmms.Core.Purchasing.OrderType { TenantId = tenantId, Code = o.Code, Name = o.Name }));
        db.ContractTypes.AddRange(DefaultContractTypes.Select(o => new FourC.Cmms.Core.Contracts.ContractType { TenantId = tenantId, Code = o.Code, Name = o.Name }));
        // A starter list of units (0.21.0); the reconcile adds the ones records already use.
        db.Units.AddRange(ReferenceLists.StarterUnits.Select(u => new Inventory.Unit { TenantId = tenantId, Symbol = u.Symbol, Name = u.Name, NameAr = u.NameAr }));
        db.AvailabilityTypes.AddRange(DefaultAvailabilityTypes.Select(a => new Planning.AvailabilityType { TenantId = tenantId, Code = a.Code, Name = a.Name, Color = a.Color, Kind = a.Kind }));
        var admin = NewUser(tenantId, adminName, adminEmail);
        if (adminPassword is null) admin.InvitedAt = DateTimeOffset.UtcNow;
        else
        {
            admin.PasswordHash = hasher.HashPassword(admin, adminPassword);
            admin.PasswordChangedAt = DateTimeOffset.UtcNow;
        }
        db.Users.Add(admin);
        // The first password counts towards "not one of the last N" (0.25.0).
        if (admin.PasswordHash is not null)
            db.PasswordHistories.Add(new Identity.PasswordHistory { TenantId = tenantId, UserId = admin.Id, Hash = admin.PasswordHash, SetAt = admin.PasswordChangedAt!.Value });
        db.UserRoles.Add(new UserRole { UserId = admin.Id, RoleId = roles[0].Id });
        await db.SaveChangesAsync(token);
        if (finish is not null) await finish(tenant, admin, token);
        return (tenant, admin);
        }, ct);
    }

    /// <summary>A short name made from <paramref name="orgName"/> that no organization has: "acme", else "acme-2", "acme-3"…</summary>
    public static async Task<string> FreeSlugAsync(CmmsDbContext db, string orgName, CancellationToken ct)
    {
        var slug = Slugify(orgName);
        var baseSlug = slug; var i = 1;
        while (await db.Tenants.AnyAsync(t => t.Slug == slug, ct)) slug = $"{baseSlug}-{++i}";
        return slug;
    }

    /// <summary>Builds a user record with normalized identity fields (same normalization as ASP.NET Identity).</summary>
    public static AppUser NewUser(Guid tenantId, string fullName, string email)
    {
        var e = email.Trim();
        return new AppUser
        {
            Id = Guid.CreateVersion7(), TenantId = tenantId, UserName = e, NormalizedUserName = e.ToUpperInvariant(), Email = e, NormalizedEmail = e.ToUpperInvariant(),
            FullName = fullName.Trim(), EmailConfirmed = true, SecurityStamp = Guid.NewGuid().ToString("N"), ConcurrencyStamp = Guid.NewGuid().ToString(), LockoutEnabled = true,
        };
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonAlnum();
}

public class IdentityValidationException(string[] errors) : Exception(string.Join(" ", errors))
{
    public string[] Errors { get; } = errors;
}
