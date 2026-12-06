using FourC.Cmms.Api.Features.StockOptimisation;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Settings;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Identity;
using FourC.Cmms.Core.Work;
using FourC.Cmms.Core.Notifications;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

public static class AdminEndpoints
{
    public sealed record UserInput(string FullName, string Email, string? JobTitle, string? Phone, bool IsActive, List<Guid> RoleIds, string? Password, decimal? PurchaseApprovalLimit = null,
        List<Guid>? SiteIds = null, List<Guid>? LocationIds = null, bool Invite = false);
    /// <summary>A role. Home and HiddenModules (0.22.0) are left unchanged when null, so older clients never clear them.</summary>
    public sealed record RoleColumnsInput(List<string>? HiddenColumns, bool ResetMembers = false);
    public sealed record RoleInput(string Name, string? Description, List<string> Permissions, List<HomeCardInput>? Home = null, List<string>? HiddenModules = null);
    public sealed record SettingsInput(string Name, TenantSettings Settings);
    public sealed record ListLabelsInput(Dictionary<string, Dictionary<string, ListLabel>>? ListLabels);
    public sealed record PasswordInput(string Password);

    public static void MapAdminEndpoints(this RouteGroupBuilder api)
    {
        // Active people to pick (a site's request recipients) without the right to manage users. With requestViewers=true only people who can
        // view requests (0.10.0): the pickers for who is told about requests offer nobody who couldn't open them.
        api.MapGet("/users/lookup", async (bool? requestViewers, CmmsDbContext db, CancellationToken ct) =>
        {
            var people = db.Users.AsNoTracking().People().Where(u => u.TenantId == db.CurrentTenantId && u.IsActive);
            if (requestViewers == true)
            {
                var viewers = await EmailOutbox.RequestViewerIdsAsync(db, ct);
                people = people.Where(u => viewers.Contains(u.Id));
            }
            return await people.OrderBy(u => u.FullName).Select(u => new { u.Id, u.FullName, u.Email }).ToListAsync(ct);
        }).WithTags("Users").RequirePermission(Permissions.LocationsManage);

        api.MapSeatEndpoints();
        var users = api.MapGroup("/users").WithTags("Users").RequirePermission(Permissions.UsersManage);

        users.MapGet("/", async (CmmsDbContext db, CancellationToken ct) =>
        {
            var rows = await db.Users.AsNoTracking().Where(u => u.TenantId == db.CurrentTenantId && !u.IsSupportAccount).OrderBy(u => u.FullName) // service accounts stay (the API-keys picker reads them); the support account never does (0.30.1)
                .Select(u => new
                {
                    u.Id, u.FullName, u.Email, u.JobTitle, u.Phone, u.IsActive, u.IsServiceAccount, u.AnonymisedAt, u.LastLoginAt, u.CreatedAt, u.PurchaseApprovalLimit, u.SiteIds, u.LocationIds,
                    Invited = u.PasswordHash == null && !u.IsServiceAccount && u.AnonymisedAt == null, // invited, no password chosen yet (0.29.4)
                    Roles = db.UserRoles.Where(r => r.UserId == u.Id).Select(r => new { r.RoleId, r.Role!.Name }).ToList(),
                }).ToListAsync(ct);
            // Places given to someone that no longer exist (0.9.1): the editor's own view of the tree can't tell "deleted" from "not mine to see", so the server says.
            var given = rows.SelectMany(r => r.LocationIds).Distinct().ToList();
            var alive = given.Count == 0 ? [] : (await db.Locations.AllSites().Where(l => given.Contains(l.Id)).Select(l => l.Id).ToListAsync(ct)).ToHashSet();
            return rows.Select(r => new
            {
                r.Id, r.FullName, r.Email, r.JobTitle, r.Phone, r.IsActive, r.IsServiceAccount, r.AnonymisedAt, r.LastLoginAt, r.CreatedAt, r.PurchaseApprovalLimit, r.SiteIds, r.LocationIds, r.Invited,
                DeletedLocationIds = r.LocationIds.Where(l => !alive.Contains(l)).ToList(), r.Roles,
            });
        });

        users.MapPost("/", async (UserInput input, CmmsDbContext db, UserManager<AppUser> um, IPasswordHasher<AppUser> hasher, EmailOutbox mail, HttpContext http, CancellationToken ct) =>
        {
            var v = await ValidateUserAsync(input, null, db, um, ct);
            // Either an initial password, or an invitation (0.29.4) to choose one: never both.
            var hasPassword = !string.IsNullOrWhiteSpace(input.Password);
            if (input.Invite && hasPassword) v.Add("password", "An invited person chooses their own password. Leave the password empty.");
            else if (!input.Invite && !hasPassword) v.Add("password", "Set an initial password or send an invitation.");
            if (input.Invite && !string.IsNullOrWhiteSpace(input.Email) && input.Email.Contains('@') && !EmailText.IsAddress(input.Email.Trim())) v.Add("email", "Enter a valid email address.");
            if (input.Invite && !input.IsActive) v.Add("isActive", "An invitation can only be sent to an active person.");
            if (input.Invite && !mail.Available) v.Add("invite", "E-mail isn't set up on this server, so invitations can't be sent.");
            var access = await CheckAccessAsync(input, null, db, Access.Of(http) ?? UserAccess.Everything, v, ct);
            if (!v.IsValid) return v.Problem();
            var user = TenantProvisioning.NewUser(db.CurrentTenantId!.Value, input.FullName, input.Email);
            // The organization's password rules (0.25.0).
            if (!input.Invite) foreach (var p in await PasswordRules.ProblemsAsync(db, hasher, user, input.Password!, ct)) v.Add("password", p);
            if (!v.IsValid) return v.Problem();
            // The plan's limits (0.29.4): a person who would put a type over its limit isn't added.
            if (await Seats.PersonProblemAsync(db, null, input.IsActive, input.RoleIds.Distinct().ToList(), ct) is { } seat) throw new DomainException(seat);
            user.JobTitle = input.JobTitle.Clean(); user.Phone = input.Phone.Clean(); user.IsActive = input.IsActive; user.PurchaseApprovalLimit = input.PurchaseApprovalLimit;
            (user.SiteIds, user.LocationIds) = access;
            var now = DateTimeOffset.UtcNow;
            if (input.Invite) user.InvitedAt = now; // no password until the person chooses one from the link
            else
            {
                user.PasswordHash = hasher.HashPassword(user, input.Password!);
                await PasswordRules.RecordAsync(db, user, ct);
            }
            db.Users.Add(user);
            db.UserRoles.AddRange(input.RoleIds.Distinct().Select(r => new UserRole { UserId = user.Id, RoleId = r }));
            if (input.Invite) await QueueLinkAsync(db, mail, user, PasswordLinkPurpose.Invite, now, ct); // saved together with the person
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/users/{user.Id}", new { user.Id });
        });

        users.MapPut("/{id:guid}", async (Guid id, UserInput input, CmmsDbContext db, UserManager<AppUser> um, ITenantContext ctx, HttpContext http, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id && u.TenantId == db.CurrentTenantId, ct);
            if (user is null || user.IsSupportAccount) return Results.NotFound(); // the hidden support account is not a person to edit (0.30.1)
            var editor = Access.Of(http) ?? UserAccess.Everything;
            if (await UserAccessRules.OutsideAsync(db, editor, user, ct) is { } outside) throw new DomainException(outside);
            if (user.AnonymisedAt is not null) throw new DomainException(AnonymiseEndpoints.Closed);
            if (user.IsServiceAccount) throw new DomainException(ServiceAccountEndpoints.EditThere);
            var v = await ValidateUserAsync(input, id, db, um, ct);
            var access = await CheckAccessAsync(input, user, db, editor, v, ct);
            if (id == ctx.UserId && !input.IsActive) v.Add("isActive", "You cannot deactivate your own account.");
            var adminRole = await db.Roles.Where(r => r.IsSystem).Select(r => r.Id).FirstOrDefaultAsync(ct);
            if (id == ctx.UserId && !input.RoleIds.Contains(adminRole) && await db.UserRoles.AnyAsync(r => r.UserId == id && r.RoleId == adminRole, ct))
                v.Add("roleIds", "You cannot remove the Administrator role from yourself.");
            if (!v.IsValid) return v.Problem();
            if (await Seats.PersonProblemAsync(db, id, input.IsActive, input.RoleIds.Distinct().ToList(), ct) is { } seat) throw new DomainException(seat);
            var emailChanged = !string.Equals(user.Email, input.Email.Trim(), StringComparison.OrdinalIgnoreCase);
            user.FullName = input.FullName.Trim(); user.JobTitle = input.JobTitle.Clean(); user.Phone = input.Phone.Clean(); user.IsActive = input.IsActive; user.PurchaseApprovalLimit = input.PurchaseApprovalLimit;
            if (emailChanged)
            {
                user.Email = user.UserName = input.Email.Trim();
                user.NormalizedEmail = user.NormalizedUserName = input.Email.Trim().ToUpperInvariant();
            }
            if (emailChanged || !input.IsActive) await EndSignInAsync(db, user, ct);
            (user.SiteIds, user.LocationIds) = access;
            var existing = await db.UserRoles.Where(r => r.UserId == id).ToListAsync(ct);
            db.UserRoles.RemoveRange(existing.Where(r => !input.RoleIds.Contains(r.RoleId)));
            db.UserRoles.AddRange(input.RoleIds.Distinct().Where(r => existing.All(e => e.RoleId != r)).Select(r => new UserRole { UserId = id, RoleId = r }));
            await db.SaveChangesAsync(ct);
            PermissionService.Invalidate(user.TenantId);
            AccessService.Invalidate(user.Id);
            return Results.Ok(new { user.Id });
        });

        // Sends the person a link to choose a password (0.29.4): an invitation if they never set one, otherwise a reset.
        users.MapPost("/{id:guid}/invite", async (Guid id, CmmsDbContext db, EmailOutbox mail, HttpContext http, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id && u.TenantId == db.CurrentTenantId, ct);
            if (user is null || user.IsSupportAccount) return Results.NotFound(); // the hidden support account is not a person to edit (0.30.1)
            if (await UserAccessRules.OutsideAsync(db, Access.Of(http) ?? UserAccess.Everything, user, ct) is { } outside) throw new DomainException(outside);
            if (user.AnonymisedAt is not null) throw new DomainException(AnonymiseEndpoints.Closed);
            if (user.IsServiceAccount) throw new DomainException(ServiceAccountEndpoints.NoPassword);
            if (!user.IsActive) throw new DomainException("An invitation can only be sent to an active person.");
            if (!mail.Available) throw new DomainException("E-mail isn't set up on this server, so invitations can't be sent.");
            if (!EmailText.IsAddress(user.Email?.Trim())) // else nothing would be sent
            {
                var bad = new Validator();
                bad.Add("email", "Enter a valid email address.");
                return bad.Problem();
            }
            var purpose = await SendPasswordLinkAsync(db, mail, user, DateTimeOffset.UtcNow, ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { purpose = purpose.ToString() });
        });

        users.MapPost("/{id:guid}/password", async (Guid id, PasswordInput input, CmmsDbContext db, UserManager<AppUser> um, HttpContext http, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id && u.TenantId == db.CurrentTenantId, ct);
            if (user is null || user.IsSupportAccount) return Results.NotFound(); // the hidden support account is not a person to edit (0.30.1)
            if (await UserAccessRules.OutsideAsync(db, Access.Of(http) ?? UserAccess.Everything, user, ct) is { } outside) throw new DomainException(outside);
            if (user.AnonymisedAt is not null) throw new DomainException(AnonymiseEndpoints.Closed);
            if (user.IsServiceAccount) throw new DomainException(ServiceAccountEndpoints.NoPassword);
            var v = new Validator();
            foreach (var pv in um.PasswordValidators)
                foreach (var e in (await pv.ValidateAsync(um, user, input.Password ?? "")).Errors) v.Add("password", e.Description);
            if (v.IsValid) foreach (var p in await PasswordRules.ProblemsAsync(db, um.PasswordHasher, user, input.Password!, ct)) v.Add("password", p);
            if (!v.IsValid) return v.Problem();
            user.PasswordHash = um.PasswordHasher.HashPassword(user, input.Password!);
            await PasswordRules.RecordAsync(db, user, ct);
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            user.LockoutEnd = null; user.AccessFailedCount = 0;
            await PasswordLinks.EndAllAsync(db, user.Id, DateTimeOffset.UtcNow, ct);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        var roles = api.MapGroup("/roles").WithTags("Roles").RequirePermission(Permissions.UsersManage);
        roles.MapGet("/permissions", () => Permissions.All);
        roles.MapGet("/", async (CmmsDbContext db, CancellationToken ct) =>
        {
            var counts = await db.UserRoles.Where(r => db.Roles.Any(x => x.Id == r.RoleId)).GroupBy(r => r.RoleId).Select(x => new { x.Key, C = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.C, ct);
            var list = await db.Roles.AsNoTracking().OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name).ToListAsync(ct);
            var columns = (await db.RoleListSettings.AsNoTracking().Select(x => new { x.RoleId, x.List }).ToListAsync(ct)).ToLookup(x => x.RoleId, x => x.List);
            return list.Select(r => new
            {
                r.Id, r.Name, r.Description, r.IsSystem, r.Permissions, UserCount = counts.GetValueOrDefault(r.Id),
                Home = r.HomeLayout, r.HiddenModules, DefaultColumns = columns[r.Id].Order().ToList(),
            });
        });
        roles.MapGet("/menu-modules", () => MenuModules.All.Select(m => new { m.Key, m.AnyOf }));
        roles.MapPost("/", async (RoleInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var v = await ValidateRoleAsync(input, null, db, ct);
            if (!v.IsValid) return v.Problem();
            var role = new Role
            {
                Name = input.Name.Trim(), Description = input.Description.Clean(), Permissions = CleanPermissions(input.Permissions),
                HomeLayout = RoleHomes.CleanHome(input.Home), HiddenModules = RoleHomes.CleanModules(input.HiddenModules ?? []),
            };
            db.Roles.Add(role);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/roles/{role.Id}", new { role.Id });
        });
        roles.MapPut("/{id:guid}", async (Guid id, RoleInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            var role = await db.Roles.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (role is null) return Results.NotFound();
            var v = await ValidateRoleAsync(input, id, db, ct);
            if (!v.IsValid) return v.Problem();
            var permissions = role.IsSystem ? Permissions.All.Select(p => p.Code).ToList() : CleanPermissions(input.Permissions);
            if (await Seats.RoleProblemAsync(db, id, permissions, ct) is { } seat) throw new DomainException(seat);
            role.Name = role.IsSystem ? role.Name : input.Name.Trim();
            role.Description = input.Description.Clean();
            role.Permissions = permissions;
            if (input.Home is not null) role.HomeLayout = RoleHomes.CleanHome(input.Home);
            if (input.HiddenModules is not null) role.HiddenModules = RoleHomes.CleanModules(input.HiddenModules);
            await db.SaveChangesAsync(ct);
            PermissionService.Invalidate(role.TenantId);
            return Results.Ok(new { role.Id });
        });
        // A role's default columns on a list (0.22.0), and how many of its people have their own there.
        roles.MapGet("/{id:guid}/columns/{list}", async (Guid id, string list, CmmsDbContext db, CancellationToken ct) =>
        {
            if (!ListKeys.IsValid(list)) throw new DomainException("Unknown list.");
            if (!await db.Roles.AnyAsync(r => r.Id == id, ct)) return Results.NotFound();
            var row = await db.RoleListSettings.AsNoTracking().FirstOrDefaultAsync(x => x.RoleId == id && x.List == list, ct);
            var members = await db.UserListSettings.CountAsync(x => x.List == list && db.UserRoles.Any(r => r.RoleId == id && r.UserId == x.UserId), ct);
            return Results.Ok(new { HiddenColumns = row?.HiddenColumns, MembersWithOwn = members });
        });
        roles.MapPut("/{id:guid}/columns/{list}", async (Guid id, string list, RoleColumnsInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            if (!ListKeys.IsValid(list)) throw new DomainException("Unknown list.");
            var v = ViewEndpoints.ValidateColumns(new Validator(), input.HiddenColumns);
            if (!v.IsValid) return v.Problem();
            if (!await db.Roles.AnyAsync(r => r.Id == id, ct)) return Results.NotFound();
            var cols = ViewEndpoints.Columns(input.HiddenColumns);
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    // The default and the members' reset land together.
                    var reset = await db.InTransactionAsync(async t =>
                    {
                        var row = await db.RoleListSettings.FirstOrDefaultAsync(x => x.RoleId == id && x.List == list, t);
                        if (row is null) db.RoleListSettings.Add(row = new RoleListSetting { RoleId = id, List = list });
                        row.HiddenColumns = cols;
                        await db.SaveChangesAsync(t);
                        return input.ResetMembers
                            ? await db.UserListSettings.Where(x => x.List == list && db.UserRoles.Any(r => r.RoleId == id && r.UserId == x.UserId)).ExecuteDeleteAsync(t)
                            : 0;
                    }, ct);
                    return Results.Ok(new { HiddenColumns = cols, ResetCount = reset });
                }
                // Two quick saves on a list with no row yet: the other one inserted first, so update its row instead.
                catch (DbUpdateException) when (attempt < 3) { db.ChangeTracker.Clear(); }
            }
        });
        roles.MapDelete("/{id:guid}/columns/{list}", async (Guid id, string list, CmmsDbContext db, CancellationToken ct) =>
        {
            if (!ListKeys.IsValid(list)) throw new DomainException("Unknown list.");
            db.RoleListSettings.RemoveRange(await db.RoleListSettings.Where(x => x.RoleId == id && x.List == list).ToListAsync(ct)); // logged (0.25.0)
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // A copy with the same permissions, home, hidden menu items and default columns, and nobody in it (0.22.0).
        roles.MapPost("/{id:guid}/duplicate", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var role = await db.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
            if (role is null) return Results.NotFound();
            var taken = (await db.Roles.Select(r => r.Name).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var name = CopyName(role.Name, taken);
            var copy = new Role
            {
                Name = name, Description = role.Description, Permissions = role.IsSystem ? Permissions.All.Select(p => p.Code).ToList() : [.. role.Permissions],
                HomeLayout = role.HomeLayout, HiddenModules = [.. role.HiddenModules],
            };
            db.Roles.Add(copy);
            foreach (var c in await db.RoleListSettings.AsNoTracking().Where(x => x.RoleId == id).ToListAsync(ct))
                db.RoleListSettings.Add(new RoleListSetting { RoleId = copy.Id, List = c.List, HiddenColumns = [.. c.HiddenColumns] });
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/roles/{copy.Id}", new { copy.Id, copy.Name });
        });
        roles.MapDelete("/{id:guid}", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var role = await db.Roles.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (role is null) return Results.NotFound();
            if (role.IsSystem) throw new DomainException("The Administrator role cannot be deleted.");
            if (await db.UserRoles.AnyAsync(r => r.RoleId == id, ct)) throw new DomainException("This role is assigned to users. Remove it from them first.");
            db.Roles.Remove(role);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        var settings = api.MapGroup("/settings").WithTags("Settings");
        settings.MapGet("/", async (CmmsDbContext db, CancellationToken ct) =>
            await db.Tenants.AsNoTracking().Where(t => t.Id == db.CurrentTenantId).Select(t => new { t.Name, t.Slug, t.Settings }).FirstAsync(ct))
            .RequireAuthorization();
        settings.MapPut("/", async (SettingsInput input, CmmsDbContext db, FourC.Cmms.Api.Features.Ai.IAiClient ai,
            Microsoft.Extensions.Options.IOptions<FourC.Cmms.Api.Features.Ai.AiOptions> aiOptions,
            Microsoft.Extensions.Options.IOptions<FourC.Cmms.Api.Infrastructure.MapOptions> mapOptions, CancellationToken ct) =>
        {
            // A list sent as null means "none"; never store null where generation expects a list.
            input.Settings.PmNonWorkingDays ??= [];
            input.Settings.PmSkipAssetStatuses ??= [];
            input.Settings.TerminologyArabic ??= Terminology.Arabic();
            input.Settings.SlaTargets ??= [];
            input.Settings.CommentRequiredFor = (input.Settings.CommentRequiredFor ?? []).Distinct().ToList();
            if (input.Settings.RequiredCodes is { } required) required.WorkTypes = (required.WorkTypes ?? []).Distinct().ToList();
            input.Settings.EmailRecipients = (input.Settings.EmailRecipients ?? []).ToDictionary(x => x.Key, x => (x.Value ?? []).Distinct().ToList());
            var v = new Validator().Required("name", input.Name, "Organization name", 200)
                .MaxLength("settings.assetNumberPrefix", input.Settings.AssetNumberPrefix, "Asset number prefix", 20)
                .When(input.Settings.AssetNumberPadding is < 1 or > 12, "settings.assetNumberPadding", "Padding must be between 1 and 12.")
                .When(!Languages.IsSupported(input.Settings.DefaultLanguage), "settings.defaultLanguage", "Choose a language CMX has.")
                .When(input.Settings.PmNonWorkingDays.Distinct().Count() >= 7, "settings.pmNonWorkingDays", "Leave at least one working day.")
                .When(!TimeZoneInfo.TryFindSystemTimeZoneById(input.Settings.TimeZone ?? "", out _), "settings.timeZone", "Choose a time zone from the list.")
                .When(input.Settings.DailyCapacityHours is < 1 or > 24, "settings.dailyCapacityHours", "Hours per day must be between 1 and 24.")
                .When(FourC.Cmms.Core.People.WorkingHours.Problem(input.Settings.WorkingHours) is not null, "settings.workingHours",
                    FourC.Cmms.Core.People.WorkingHours.Problem(input.Settings.WorkingHours) ?? "")
                .When(input.Settings.SlaTargets.GroupBy(x => x.Priority).Any(g => g.Count() > 1), "settings.slaTargets", "Set each priority's targets once.")
                .When(input.Settings.SlaTargets.Any(x => !Enum.IsDefined(x.Priority) || OutOfRange(x.RespondMinutes) || OutOfRange(x.CompleteMinutes)),
                    "settings.slaTargets", "Targets must be between 1 minute and 365 days.")
                .When(!Enum.IsDefined(input.Settings.FollowUpDefault) || input.Settings.FollowUpDefault == FourC.Cmms.Core.Pm.FollowUpKind.Default, "settings.followUpDefault",
                    "Choose what a failed step raises.")
                .When(input.Settings.FollowUpDefault == FourC.Cmms.Core.Pm.FollowUpKind.WorkOrder && input.Settings.FollowUpTemplateId is null, "settings.followUpTemplateId",
                    PmEndpoints.NeedsTemplate);
            if (input.Settings.FollowUpTemplateId is { } fut && !await db.PmTasks.AnyAsync(x => x.Id == fut, ct)) v.Add("settings.followUpTemplateId", "Unknown work template.");
            foreach (var type in input.Settings.RequiredCodes?.WorkTypes.Where(x => !Enum.IsDefined(x)) ?? [])
                v.Add("settings.requiredCodes.workTypes", $"Unknown work type: {type}.");
            foreach (var action in input.Settings.CommentRequiredFor.Where(a => !CommentActions.All.Contains(a)))
                v.Add("settings.commentRequiredFor", $"Unknown action: {action}.");
            foreach (var (key, kinds) in input.Settings.EmailRecipients)
            {
                if (!EmailEvents.Grid.TryGetValue(key, out var row)) { v.Add("settings.emailRecipients", $"Unknown e-mail: {key}."); continue; }
                foreach (var kind in kinds.Where(k => !row.Applicable.Contains(k))) v.Add("settings.emailRecipients", $"Unknown recipient: {kind}.");
            }
            foreach (var (k, val) in new[] { ("site", input.Settings.Terminology.Site), ("location", input.Settings.Terminology.Location), ("asset", input.Settings.Terminology.Asset) })
                v.Required($"settings.terminology.{k}", val, "Label", 40);
            // The AI assistant (0.15.0): a limit under the server's ceiling, and switching on needs the server's key.
            var ceiling = Math.Max(0, aiOptions.Value.MonthlyCeiling);
            v.When(input.Settings.AiMonthlyLimit < 0, "settings.aiMonthlyLimit", "The limit can't be below 0.")
             .When(input.Settings.AiMonthlyLimit > ceiling, "settings.aiMonthlyLimit", string.Format("The limit can be at most {0} a month.", ceiling));
            // Nameplate readings (0.32.0) have their own ceiling; the mains frequency is 50 or 60 Hz.
            var readingsCeiling = Math.Max(0, aiOptions.Value.NameplateCeiling);
            v.When(input.Settings.AiNameplateLimit < 0, "settings.aiNameplateLimit", "The limit can't be below 0.")
             .When(input.Settings.AiNameplateLimit > readingsCeiling, "settings.aiNameplateLimit", string.Format("The limit can be at most {0} a month.", readingsCeiling))
             .When(input.Settings.MainsFrequency is not (50 or 60), "settings.mainsFrequency", "The mains frequency is 50 or 60 Hz.");
            // Manual readings (0.39.0) have their own ceiling too.
            var manualCeiling = Math.Max(0, aiOptions.Value.ManualCeiling);
            v.When(input.Settings.AiManualLimit < 0, "settings.aiManualLimit", "The limit can't be below 0.")
             .When(input.Settings.AiManualLimit > manualCeiling, "settings.aiManualLimit", string.Format("The limit can be at most {0} a month.", manualCeiling));
            var t = await db.Tenants.FirstAsync(x => x.Id == db.CurrentTenantId, ct);
            if (input.Settings.AiEnabled && !t.Settings.AiEnabled && !ai.Configured) v.Add("settings.aiEnabled", "AI isn't set up on this server.");
            // Maps (0.42.0): a body without the block saves maps off; turning on needs the server's style, turning off is always allowed.
            var maps = input.Settings.Maps ??= new();
            v.When(maps.CheckInRadiusM is < FourC.Cmms.Core.Maps.CheckInRules.RadiusMin or > FourC.Cmms.Core.Maps.CheckInRules.RadiusMax,
                "settings.maps.checkInRadiusM", FourC.Cmms.Core.Maps.CheckInRules.RadiusRange);
            if (maps.On && !t.Settings.Maps.On && !mapOptions.Value.Available) v.Add("settings.maps.on", FourC.Cmms.Api.Features.Maps.MapSwitch.NotSetUp);
            // Inventory (0.34.0): shares, intervals, daily lines, condition rates and the shipment prefix.
            var inventory = input.Settings.Inventory ??= new();
            inventory.DailyLines ??= [];
            var stores = (await db.Stores.AllSites().AsNoTracking().Select(s => s.Id).ToListAsync(ct)).ToHashSet();
            // A store removed since the page loaded is dropped; one the organization never had is an error.
            foreach (var key in inventory.DailyLines.Keys.Where(k => !stores.Contains(k)).ToList())
                if (t.Settings.Inventory.DailyLines.ContainsKey(key)) inventory.DailyLines.Remove(key); else v.Add("settings.inventory.dailyLines", InventoryLines);
            v.When(inventory.AbcShareA is < 1 or > 98 || inventory.AbcShareB is < 1 or > 98 || inventory.AbcShareA + inventory.AbcShareB > 99, "settings.inventory.abcShares",
                    "The A and B shares are whole percents, together under 100.")
             .When(new[] { inventory.IntervalA, inventory.IntervalB, inventory.IntervalC }.Any(d => d is < 1 or > 730) || inventory.IntervalA > inventory.IntervalB || inventory.IntervalB > inventory.IntervalC,
                    "settings.inventory.intervals", "Count intervals are 1 to 730 days, A no longer than B, B no longer than C.")
             .When(inventory.DailyLines.Values.Any(n => n is < 1 or > 5000), "settings.inventory.dailyLines", InventoryLines)
             .When(inventory.RefurbishedRate is < 0 or > 100 || inventory.UsedRate is < 0 or > 100 || inventory.UsedRate > inventory.RefurbishedRate, "settings.inventory.rates",
                    "Condition rates are 0 to 100 percent, Used no higher than Refurbished.")
             .When(string.IsNullOrWhiteSpace(input.Settings.ShipmentNumberPrefix) || input.Settings.ShipmentNumberPrefix.Trim().Length > 10, "settings.shipmentNumberPrefix",
                    "The shipment number prefix is 1 to 10 characters.");
            if (!v.IsValid) return v.Problem();
            var nameBefore = t.Name;
            t.Name = input.Name.Trim();
            // The logo (0.14.0) changes only through its own upload, whatever a page sends.
            // The older flag follows the new setting: cause asked for on breakdowns.
            if (input.Settings.RequiredCodes is { } codes) input.Settings.RequireFailureCodeForBreakdowns = codes.Cause && codes.WorkTypes.Contains(WorkType.Breakdown);
            input.Settings.LogoVersion = t.Settings.LogoVersion;
            input.Settings.LogoContentType = t.Settings.LogoContentType;
            // The lists' wording (0.21.0) changes only through its own page, whatever this page sends.
            input.Settings.ListLabels = t.Settings.ListLabels ?? [];
            // The security rules (0.25.0) change only through Settings › Security, whatever this page sends.
            input.Settings.Security = t.Settings.Security ?? new();
            // The monthly copy (0.30.0) changes only through Settings › Your data (it also sets the month it starts from), whatever this page sends.
            input.Settings.MonthlyExport = t.Settings.MonthlyExport;
            // The health weights, criticality matrix and replace-or-repair threshold (0.37.0) change only through Settings › Asset health, whatever this page sends.
            input.Settings.Health = t.Settings.Health ?? new();
            // The stock-optimisation settings (0.38.0) change only through Settings › Stock optimisation, whatever this page sends.
            input.Settings.Stock = t.Settings.Stock ?? new();
            // Cycle counting's start day is the day it was first switched on (the organization's day), kept from then on, whatever this page sends.
            var wasOn = t.Settings.Inventory.CycleCounting;
            var before = t.Settings.Inventory;
            var today = OrganizationTime.Today(DateTimeOffset.UtcNow, input.Settings.TimeZone);
            inventory.CycleCountingSince = before.CycleCountingSince ?? (inventory.CycleCounting ? today : null);
            input.Settings.ShipmentNumberPrefix = input.Settings.ShipmentNumberPrefix.Trim();
            var changed = SettingsDiff.Changes(t.Settings, input.Settings);
            if (nameBefore != t.Name) changed["name"] = new { from = nameBefore, to = t.Name };
            if (changed.Count > 0) FourC.Cmms.Core.Auditing.AuditLog.Event(db, "Tenant", t.Id, "SettingsChanged", changed);
            t.Settings = input.Settings;
            // The save and the placing land together: switching on is all or nothing, so a failure leaves it off and a retry starts again.
            await db.InTransactionAsync(async token =>
            {
                await db.SaveChangesAsync(token);
                if (!inventory.CycleCounting) return 0;
                if (!wasOn)
                    // Switching on: class every stock line and give each classed line its first date. (Switching off keeps classes and dates.)
                    await AbcService.RecalculateAsync(db, today, token);
                else
                    foreach (var (cls, was, now) in new[] { (AbcClass.A, before.IntervalA, inventory.IntervalA), (AbcClass.B, before.IntervalB, inventory.IntervalB), (AbcClass.C, before.IntervalC, inventory.IntervalC) })
                        if (was != now) await CycleCounts.ReplaceClassAsync(db, input.Settings, cls, was, today, token);
                return 0;
            }, ct);
            return Results.Ok(new { t.Name, t.Settings });
        }).RequirePermission(Permissions.SettingsManage);

        // The organization's wording for the fixed lists (0.21.0): names, colours, order and hidden values.
        settings.MapPut("/lists", async (ListLabelsInput input, CmmsDbContext db, CancellationToken ct) =>
        {
            if (Lists.Shape(input.ListLabels) is { } shape) return new Validator().When(true, "listLabels", shape).Problem();
            var labels = Lists.Clean(input.ListLabels);
            if (Lists.Problem(labels) is { } problem) return new Validator().When(true, "listLabels", problem).Problem();
            var t = await db.Tenants.FirstAsync(x => x.Id == db.CurrentTenantId, ct);
            var copy = System.Text.Json.JsonSerializer.Deserialize<TenantSettings>(System.Text.Json.JsonSerializer.Serialize(t.Settings))!;
            copy.ListLabels = labels;
            // The lists' wording in the activity log (0.25.0), like the other settings.
            if (SettingsDiff.Changes(t.Settings, copy, keep: "listLabels") is { Count: > 0 } wording)
                FourC.Cmms.Core.Auditing.AuditLog.Event(db, "Tenant", t.Id, "SettingsChanged", wording);
            t.Settings = copy;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { ListLabels = labels });
        }).RequirePermission(Permissions.SettingsManage);

        // The organization's logo (0.14.0), on printed reports and job cards: PNG, JPEG or WebP up to 1 MB, one per organization.
        settings.MapPost("/logo", async (HttpRequest req, CmmsDbContext db, IFileStorage storage, CancellationToken ct) =>
        {
            if (!req.HasFormContentType) throw new DomainException("Upload must be multipart/form-data.");
            var file = (await req.ReadFormAsync(ct)).Files.FirstOrDefault() ?? throw new DomainException(Logos.ChooseImage);
            if (file.Length > Logos.MaxBytes) throw new DomainException(Logos.TooBig);
            byte[] bytes;
            await using (var s = file.OpenReadStream()) { using var m = new MemoryStream(); await s.CopyToAsync(m, ct); bytes = m.ToArray(); }
            var type = Logos.TypeOf(bytes) ?? throw new DomainException(Logos.ChooseImage);
            await using (var m = new MemoryStream(bytes)) await storage.SaveAsync(Logos.Key(db.CurrentTenantId), m, ct);
            var t = await db.Tenants.FirstAsync(x => x.Id == db.CurrentTenantId, ct);
            t.Settings = Logos.With(t.Settings, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), type);
            FourC.Cmms.Core.Auditing.AuditLog.Event(db, "Tenant", t.Id, "SettingsChanged", new Dictionary<string, object?> { ["settings.logo"] = new { to = "New logo" } });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { t.Settings.LogoVersion });
        }).RequirePermission(Permissions.SettingsManage).DisableAntiforgery();
        settings.MapDelete("/logo", async (CmmsDbContext db, IFileStorage storage, CancellationToken ct) =>
        {
            var t = await db.Tenants.FirstAsync(x => x.Id == db.CurrentTenantId, ct);
            if (t.Settings.LogoVersion is not null)
            {
                await storage.DeleteAsync(Logos.Key(db.CurrentTenantId), ct);
                FourC.Cmms.Core.Auditing.AuditLog.Event(db, "Tenant", t.Id, "SettingsChanged", new Dictionary<string, object?> { ["settings.logo"] = new { from = "Logo", to = (string?)null } });
            }
            t.Settings = Logos.With(t.Settings, null, null);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.SettingsManage);
        settings.MapGet("/logo", async (HttpContext http, CmmsDbContext db, IFileStorage storage, CancellationToken ct) =>
        {
            var s = (await db.Tenants.AsNoTracking().FirstAsync(x => x.Id == db.CurrentTenantId, ct)).Settings;
            if (s.LogoVersion is null || await storage.OpenReadAsync(Logos.Key(db.CurrentTenantId), ct) is not { } stream) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, max-age=86400"; // pages ask with ?v={version}, so a new logo is a new address
            return Results.Stream(stream, s.LogoContentType ?? "image/png");
        }).RequireAuthorization();

        settings.MapPost("/sample-data", async (CmmsDbContext db, ITenantContext ctx, IServiceProvider sp,
            Microsoft.Extensions.Options.IOptions<FourC.Cmms.Api.Infrastructure.MapOptions> mapOptions) =>
        {
            // Not tied to the request: if a proxy gives up waiting on a slow database, loading still completes
            // instead of rolling back, and the data is there on the next refresh.
            var ct = CancellationToken.None;
            // The organization's sites before the load, at every site (an administrator limited to some sites still finds the ones this load makes).
            var sitesBefore = (await db.Sites.AllSites().Select(s => s.Id).ToListAsync(ct)).ToHashSet();
            var created = await SampleData.SeedAsync(db, ct: ct);
            var history = await db.InTransactionAsync(tk => SampleOperations.SeedAsync(db, ct: tk), ct);
            // 0.39.0: five failure modes with their tasks, so the FMEA has something to show. Nothing is made when the category already has some.
            await db.InTransactionAsync(tk => SampleFmea.SeedAsync(db, tk), ct);
            // 0.40.0: the standard hazards and permit types, two locks on the sample pump and three permits. Nothing more is made when a permit exists.
            await db.InTransactionAsync(tk => SamplePermits.SeedAsync(db, tk), ct);
            await db.InTransactionAsync(tk => SampleQualifications.SeedAsync(db, tk), ct);
            // 0.42.0: positions on the sample assets, the water main with its leak and coating defect, and maps switched on: an administrator who
            // loads sample data is trying the product. Only on the sites this load made (never on a site the organization already had), and only
            // when it made one; a second load leaves the switch where it was put. The switch is turned on only when the server has a map background.
            var newSites = (await db.Sites.AllSites().Select(s => s.Id).ToListAsync(ct)).Where(id => !sitesBefore.Contains(id)).ToList();
            if (newSites.Count > 0)
            {
                await db.InTransactionAsync(tk => SampleMaps.SeedAsync(db, newSites, tk), ct);
                var tenant = await db.Tenants.FirstAsync(x => x.Id == db.CurrentTenantId, ct);
                if (!tenant.Settings.Maps.On && mapOptions.Value.Available)
                {
                    tenant.Settings.Maps.On = true;
                    await db.SaveChangesAsync(ct);
                }
            }
            await DueBackfill.RunAsync(db, ct);
            // 0.37.0: one asset health calculation, so a new demo shows scores at once. It never fails the load: a run already going, or a failure,
            // is logged and the nightly run catches up.
            await AssetHealthService.TryRecalculateOrgAsync(sp, db.CurrentTenantId!.Value, ctx.UserId, ctx.UserName, ct);
            // 0.38.0: and one stock-level calculation, so the sample stock has recommendations at once. It never fails the load either.
            await StockOptimisationService.TryRecalculateOrgAsync(sp, db.CurrentTenantId!.Value, DateTimeOffset.UtcNow, ct);
            return Results.Ok(new { created, history });
        }).RequirePermission(Permissions.SettingsManage);
    }

    private const string InventoryLines = "A daily number of lines is 1 to 5,000.";

    private static bool OutOfRange(int? minutes) => minutes is < 1 or > 365 * 24 * 60;

    /// <summary>"Name (copy)", then "(copy 2)", "(copy 3)"…, shortened so it fits a role name's 100 characters.</summary>
    internal static string CopyName(string name, ISet<string> taken)
    {
        for (var n = 1; ; n++)
        {
            var suffix = n == 1 ? " (copy)" : $" (copy {n})";
            var candidate = (name.Length + suffix.Length > 100 ? name[..(100 - suffix.Length)].TrimEnd() : name) + suffix;
            if (!taken.Contains(candidate)) return candidate;
        }
    }

    private static List<string> CleanPermissions(List<string>? p) => (p ?? []).Intersect(Permissions.All.Select(x => x.Code)).Distinct().ToList();

    /// <summary>
    /// Ends a person's open sign-ins (a new security stamp) and their unused password links, at once: used when their address changes or they
    /// are made inactive, by editing them or by an access review. The caller saves.
    /// </summary>
    internal static async Task EndSignInAsync(CmmsDbContext db, AppUser user, CancellationToken ct)
    {
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        await PasswordLinks.EndAllAsync(db, user.Id, DateTimeOffset.UtcNow, ct); // links e-mailed to the old address or before the deactivation stop working
    }

    /// <summary>Makes a person (or service account) inactive the way editing them does, and ends their sign-ins. The caller saves.</summary>
    internal static async Task DeactivateAsync(CmmsDbContext db, AppUser user, CancellationToken ct)
    {
        user.IsActive = false;
        await EndSignInAsync(db, user, ct);
    }

    /// <summary>
    /// The person's new site and branch lists (null input keeps what they have). Branches decide the sites (theirs), so the
    /// two never disagree. Someone whose own access is limited can only give access inside it; unchanged lists always pass.
    /// </summary>
    internal static async Task<(List<Guid> Sites, List<Guid> Locations)> CheckAccessAsync(UserInput i, AppUser? current, CmmsDbContext db, UserAccess editor,
        Validator v, CancellationToken ct)
    {
        var sites = (i.SiteIds ?? current?.SiteIds ?? []).Distinct().ToList();
        var locationIds = (i.LocationIds ?? current?.LocationIds ?? []).Distinct().ToList();
        var places = await db.Locations.AllSites().AsNoTracking().Where(l => locationIds.Contains(l.Id)).Select(l => new { l.Id, l.SiteId, l.Path }).ToListAsync(ct);
        // Places deleted since they were given stay listed (the person keeps seeing nothing there); only new ones must exist.
        var missing = locationIds.Where(l => places.All(p => p.Id != l)).ToList();
        if (missing.Any(l => current is null || !current.LocationIds.Contains(l))) v.Add("locationIds", "Unknown location.");
        if (places.Count > 0) sites = places.Select(p => p.SiteId).Distinct().ToList();
        else if (sites.Count > 0 && await db.Sites.AllSites().CountAsync(s => sites.Contains(s.Id), ct) != sites.Count) v.Add("siteIds", "Unknown site.");

        var changed = current is null || !sites.ToHashSet().SetEquals(current.SiteIds) || !locationIds.ToHashSet().SetEquals(current.LocationIds);
        if (changed && editor.Limited)
        {
            if (sites.Count == 0) v.Add("siteIds", "Choose at least one of your sites.");
            else if (sites.Any(s => !editor.SiteIds!.Contains(s))) v.Add("siteIds", "You can only give access to your own sites.");
            else if (editor.Branches is not null && (places.Count == 0 || places.Any(p => !Access.Covers(editor, p.SiteId, p.Path))))
                v.Add("locationIds", "You can only give access to places you can see.");
        }
        return (sites, locationIds);
    }

    /// <summary>
    /// Sends <paramref name="user"/> a link to choose a password (0.29.4): an invitation if they never set one (and they show as invited
    /// again), otherwise a reset. Queued on <paramref name="db"/> (the caller saves); used by the Users page and the console.
    /// </summary>
    internal static async Task<PasswordLinkPurpose> SendPasswordLinkAsync(CmmsDbContext db, EmailOutbox mail, AppUser user, DateTimeOffset now, CancellationToken ct)
    {
        var purpose = user.PasswordHash is null ? PasswordLinkPurpose.Invite : PasswordLinkPurpose.Reset;
        if (purpose == PasswordLinkPurpose.Invite) user.InvitedAt = now;
        await QueueLinkAsync(db, mail, user, purpose, now, ct);
        return purpose;
    }

    /// <summary>A new link for <paramref name="user"/> and the e-mail that carries it, queued on <paramref name="db"/> (the caller saves).</summary>
    private static async Task QueueLinkAsync(CmmsDbContext db, EmailOutbox mail, AppUser user, PasswordLinkPurpose purpose, DateTimeOffset now, CancellationToken ct)
    {
        var tenant = await db.Tenants.FirstAsync(t => t.Id == user.TenantId, ct);
        var token = await PasswordLinks.IssueAsync(db, user, purpose, now, ct);
        await (purpose == PasswordLinkPurpose.Invite ? mail.InvitationAsync(db, tenant, user, token, ct) : mail.PasswordResetAsync(db, tenant, user, token, ct, eventKey: "user.reset.admin"));
    }

    private static async Task<Validator> ValidateUserAsync(UserInput i, Guid? id, CmmsDbContext db, UserManager<AppUser> um, CancellationToken ct)
    {
        var v = new Validator().Required("fullName", i.FullName, "Name", 200).Required("email", i.Email, "Email", 256)
            .MaxLength("jobTitle", i.JobTitle, "Job title", 200).MaxLength("phone", i.Phone, "Phone", 50).When(i.PurchaseApprovalLimit < 0, "purchaseApprovalLimit", "The limit cannot be negative.");
        if (!string.IsNullOrWhiteSpace(i.Email))
        {
            if (!i.Email.Contains('@')) v.Add("email", "Enter a valid email address.");
            else if (await um.FindByEmailAsync(i.Email.Trim()) is { } other && other.Id != id) v.Add("email", "This email is already used by another account.");
        }
        var roleIds = i.RoleIds ?? [];
        if (roleIds.Count == 0) v.Add("roleIds", "Assign at least one role.");
        else if (await db.Roles.CountAsync(r => roleIds.Contains(r.Id), ct) != roleIds.Distinct().Count()) v.Add("roleIds", "Unknown role.");
        if (!string.IsNullOrWhiteSpace(i.Password))
            foreach (var pv in um.PasswordValidators)
                foreach (var e in (await pv.ValidateAsync(um, null!, i.Password)).Errors) v.Add("password", e.Description);
        return v;
    }

    private static async Task<Validator> ValidateRoleAsync(RoleInput i, Guid? id, CmmsDbContext db, CancellationToken ct)
    {
        var v = new Validator().Required("name", i.Name, "Name", 100).MaxLength("description", i.Description, "Description", 500);
        RoleHomes.ValidateHome(v, i.Home);
        RoleHomes.ValidateModules(v, i.HiddenModules);
        // A dashboard card names a dashboard of this organization (0.36.0). One already on the role's home stays, even if the dashboard has since
        // been deleted, so a stale card never stops an administrator saving the role; the card is simply not shown.
        if (v.IsValid && i.Home is not null)
        {
            var named = i.Home.Where(c => c.Type == HomeCardTypes.Dashboard && c.DashboardId is not null).Select(c => c.DashboardId!.Value).Distinct().ToList();
            if (named.Count > 0 && id is { } roleId)
                named = named.Except(RoleHomes.DashboardIds(await db.Roles.AsNoTracking().Where(r => r.Id == roleId).ToListAsync(ct))).ToList();
            if (named.Count > 0 && await db.Dashboards.CountAsync(d => named.Contains(d.Id), ct) != named.Count) v.Add("home", "Choose a dashboard from the list.");
        }
        if (!string.IsNullOrWhiteSpace(i.Name) && await db.Roles.AnyAsync(r => r.Name == i.Name.Trim() && r.Id != id, ct)) v.Add("name", "A role with this name exists.");
        return v;
    }
}

public static class DashboardEndpoints
{
    public static void MapDashboardEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/dashboard", async (CmmsDbContext db, CancellationToken ct) =>
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var in90 = today.AddDays(90);
            var assets = db.Assets.Where(AssetEndpoints.NotSpareUnit); // spare units stay off the dashboard (0.24.0)
            var byStatus = await assets.GroupBy(a => a.Status).Select(x => new { Status = x.Key, Count = x.Count() }).ToListAsync(ct);
            var byCriticality = await assets.GroupBy(a => a.Criticality).Select(x => new { Criticality = x.Key, Count = x.Count() }).ToListAsync(ct);
            var byCategory = await assets.GroupBy(a => new { a.CategoryId, Name = Bilingual.Arabic && a.Category!.NameAr != null ? a.Category.NameAr : a.Category!.Name, Color = a.Category.Color })
                .Select(x => new { x.Key.CategoryId, Name = x.Key.Name ?? "Uncategorized", x.Key.Color, Count = x.Count() }).OrderByDescending(x => x.Count).Take(10).ToListAsync(ct);
            var bySite = await assets.GroupBy(a => new { a.SiteId, a.Site!.Name }).Select(x => new { x.Key.SiteId, x.Key.Name, Count = x.Count() }).OrderByDescending(x => x.Count).ToListAsync(ct);
            var expiring = await assets.AsNoTracking().Where(a => a.WarrantyExpiresOn != null && a.WarrantyExpiresOn >= today && a.WarrantyExpiresOn <= in90)
                .OrderBy(a => a.WarrantyExpiresOn).Take(8).Select(a => new { a.Id, a.AssetNumber, Name = Bilingual.Arabic && a.NameAr != null ? a.NameAr : a.Name, a.WarrantyExpiresOn, a.WarrantyType }).ToListAsync(ct);
            var recent = await assets.AsNoTracking().OrderByDescending(a => a.CreatedAt).Take(8)
                .Select(a => new { a.Id, a.AssetNumber, Name = Bilingual.Arabic && a.NameAr != null ? a.NameAr : a.Name, a.Status, a.CreatedAt, SiteName = a.Site!.Name }).ToListAsync(ct);
            var active = new[] { FourC.Cmms.Core.Work.WorkOrderStatus.Open, FourC.Cmms.Core.Work.WorkOrderStatus.InProgress, FourC.Cmms.Core.Work.WorkOrderStatus.OnHold };
            // "Completed (30 days)" is the last 30 days and today by the organization's own dates, as the list its link opens counts them (0.29.1).
            var tz = Downtime.Zone((await SlaQueries.SettingsAsync(db, ct)).TimeZone);
            var completedFrom = Downtime.LocalDay(DateTimeOffset.UtcNow, tz).AddDays(-30);
            var since = DowntimeMath.Midnight(completedFrom, tz);
            var woByStatus = await db.WorkOrders.GroupBy(w => w.Status).Select(x => new { Status = x.Key, Count = x.Count() }).ToListAsync(ct);
            var woByPriority = await db.WorkOrders.Where(w => active.Contains(w.Status)).GroupBy(w => w.Priority).Select(x => new { Priority = x.Key, Count = x.Count() }).ToListAsync(ct);
            var work = new
            {
                Open = woByStatus.Where(x => active.Contains(x.Status)).Sum(x => x.Count),
                // The same rules as the list's Late, Due soon and Not started filters the cards open; old clients read Late as "Overdue".
                Overdue = await SlaQueries.LateWork(db.WorkOrders, DateTimeOffset.UtcNow).CountAsync(ct),
                Late = await SlaQueries.LateWork(db.WorkOrders, DateTimeOffset.UtcNow).CountAsync(ct),
                DueSoon = await SlaQueries.DueSoonAsync(db.WorkOrders, await SlaQueries.SettingsAsync(db, ct), DateTimeOffset.UtcNow, ct),
                // Nobody has acted yet: work orders past their start-by (late requests are on the requests' Late tab).
                ResponseLate = await SlaQueries.LateResponse(db.WorkOrders, DateTimeOffset.UtcNow).CountAsync(ct),
                CompletedLast30 = await db.WorkOrders.CountAsync(w => w.CompletedAt >= since, ct),
                CompletedFrom = completedFrom.ToString("yyyy-MM-dd"), // the date the dashboard's links open the list from
                RequestsAwaiting = await db.WorkRequests.CountAsync(r => r.Status == FourC.Cmms.Core.Work.WorkRequestStatus.New, ct),
                ByStatus = woByStatus, ByPriority = woByPriority,
                Urgent = await db.WorkOrders.AsNoTracking().Where(w => active.Contains(w.Status)).OrderByDescending(w => w.Priority).ThenBy(w => w.DueDate).Take(6)
                    .Select(w => new { w.Id, w.Number, Title = Bilingual.Arabic && w.TitleAr != null ? w.TitleAr : w.Title, w.Priority, w.Status, w.DueDate, AssetNumber = w.Asset!.AssetNumber }).ToListAsync(ct),
            };
            // People who see several sites: the work at each, side by side (each number opens that site's list).
            var visibleSites = await db.Sites.AsNoTracking().OrderBy(s => s.Name).Select(s => new { s.Id, s.Name }).ToListAsync(ct);
            var bySiteWork = new List<object>();
            if (visibleSites.Count > 1)
            {
                var now = DateTimeOffset.UtcNow;
                var openBy = await db.WorkOrders.Where(w => active.Contains(w.Status)).GroupBy(w => w.SiteId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
                var lateBy = await SlaQueries.LateWork(db.WorkOrders, now).GroupBy(w => w.SiteId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
                var doneBy = await db.WorkOrders.Where(w => w.CompletedAt >= since).GroupBy(w => w.SiteId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
                var waitingBy = await db.WorkRequests.Where(r => r.Status == FourC.Cmms.Core.Work.WorkRequestStatus.New).GroupBy(r => r.SiteId)
                    .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
                bySiteWork.AddRange(visibleSites.Select(s => new
                {
                    SiteId = s.Id, s.Name, Open = openBy.GetValueOrDefault(s.Id), Late = lateBy.GetValueOrDefault(s.Id),
                    CompletedLast30 = doneBy.GetValueOrDefault(s.Id), RequestsWaiting = waitingBy.GetValueOrDefault(s.Id),
                }));
            }
            return new
            {
                Work = work,
                BySiteWork = bySiteWork,
                Totals = new
                {
                    Sites = await db.Sites.CountAsync(ct), Locations = await db.Locations.CountAsync(ct), Assets = byStatus.Sum(x => x.Count),
                    CriticalAssets = byCriticality.Where(x => x.Criticality == Criticality.Critical).Sum(x => x.Count),
                    UnderRepair = byStatus.Where(x => x.Status == AssetStatus.UnderRepair).Sum(x => x.Count),
                    WarrantyExpiring90 = await db.Assets.CountAsync(a => a.WarrantyExpiresOn != null && a.WarrantyExpiresOn >= today && a.WarrantyExpiresOn <= in90, ct),
                    AssetValue = await db.Assets.SumAsync(a => a.CurrentValue ?? 0, ct),
                    AssetsDown = await db.DowntimeEvents.CountAsync(e => e.EndedAt == null && db.Assets.Any(a => a.Id == e.AssetId), ct),
                },
                ByStatus = byStatus, ByCriticality = byCriticality, ByCategory = byCategory, BySite = bySite,
                WarrantyExpiring = expiring, RecentAssets = recent,
            };
        }).WithTags("Dashboard").RequirePermission(Permissions.DashboardView);
    }
}

/// <summary>The organization's logo (0.14.0).</summary>
internal static class Logos
{
    public const long MaxBytes = 1024 * 1024;
    public const string ChooseImage = "Choose a PNG, JPEG or WebP image.";
    public const string TooBig = "The logo can be at most 1 MB.";

    public static string Key(Guid? tenantId) => $"{tenantId:N}/tenant/logo";

    /// <summary>The image type from the file's first bytes (not its name): PNG, JPEG or WebP; null for anything else.</summary>
    public static string? TypeOf(byte[] b) =>
        b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 ? "image/png"
        : b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? "image/jpeg"
        : b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P' ? "image/webp"
        : null;

    /// <summary>A copy of the settings with the logo set (a new object, so the JSON column is saved).</summary>
    public static TenantSettings With(TenantSettings s, long? version, string? type)
    {
        var copy = System.Text.Json.JsonSerializer.Deserialize<TenantSettings>(System.Text.Json.JsonSerializer.Serialize(s))!;
        copy.LogoVersion = version; copy.LogoContentType = type;
        return copy;
    }
}

