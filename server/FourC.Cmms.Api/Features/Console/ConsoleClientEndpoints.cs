using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The console's clients (0.29.4), on the console group (<see cref="OperatorAuth.MapConsole"/>): <c>/clients</c> (the list with live seats
/// and the latest daily usage, a client's page, creating one, its plan, suspending and reactivating, its administrators' links and
/// sign-out, full exports of its data, deleting it, and opening it as CWorks support, 0.30.1), <c>/deletions</c> (the records deleted
/// clients leave) and <c>/log</c> (the operator log). Owners change things; Support reads, resends an administrator's link or signs them
/// out, and opens a client. The console never returns a client's records: only counts, dates, settings, and the administrators' names and
/// e-mail addresses (an export goes to an Owner as a download, never through the console's pages). Every action goes in the operator log;
/// what the client should know (plan, dates, state) also goes in its own activity log, as CWorks.
/// </summary>
public static class ConsoleClientEndpoints
{
    public const string ClientNotFound = "Client not found.";
    public const string AdminNotFound = "Administrator not found.";
    public const string NeedsEndDate = "Choose a new end date, or no end.";
    public const string NoEmail = "E-mail isn't set up on this server, so the invitation can't be sent.";
    public const string EmailTaken = "This e-mail address is already used by another account.";
    public const string SlugTaken = "This short name is already used by another organization.";
    public const string EndsBeforeStart = "Ends on can't be before Starts on.";
    public const string DeleteOnlyStopped = "Only a suspended client, or one due for deletion, can be deleted.";
    public const string DeleteNameMismatch = "The name you typed doesn't match this client's name.";
    public const string ExportFirst = "Export the data first, or tick “Delete without an export” and give a reason.";
    public const string DeletionNotFound = "Deletion record not found.";
    public const string AlreadyPurged = "The Ireland file copies are already marked as purged.";
    /// <summary>The longest reason an operator can give (the operator log's and the deletion record's column).</summary>
    public const int MaxReasonLength = 500;
    public const string ReasonTooLong = "Keep the reason to 500 characters.";
    /// <summary>How recent an export must be for a client to be deleted without giving a reason.</summary>
    public static readonly TimeSpan ExportRecentFor = TimeSpan.FromDays(30);
    /// <summary>How long the London files bucket keeps a deleted file's old versions (infra/aws/cmms.yml, NoncurrentDays).</summary>
    public const int LondonFileVersionDays = 90;
    /// <summary>How long the longest database backup is kept, when <c>Operator:DatabaseBackupDays</c> doesn't say (the monthly snapshot).</summary>
    public const int DefaultDatabaseBackupDays = 365;
    /// <summary>The most operator log entries one request returns.</summary>
    public const int MaxLogEntries = 500;
    /// <summary>The operator log entries a client's page shows.</summary>
    private const int PageLogEntries = 100;
    /// <summary>The support visits a client's page shows (0.30.1).</summary>
    private const int PageVisits = 20;
    /// <summary>The longest reason an operator can give for opening a client (0.30.1): it is shown to the client.</summary>
    public const int MaxVisitReasonLength = 200;
    public const string VisitReasonTooLong = "Keep the reason to 200 characters.";
    public const string ReactivateFirst = "Reactivate the client first.";
    public const string SignUpNotConfirmed = "This organization hasn't confirmed its sign-up.";

    public sealed record NewClientRequest(string? Name, string? Slug, string? DefaultLanguage, PlanKind? Kind, int? OfficeUserLimit, int? TechnicianLimit,
        DateOnly? StartsOn, DateOnly? EndsOn, string? Notes, string? AdminName, string? AdminEmail);
    public sealed record PlanRequest(PlanKind? Kind, int? OfficeUserLimit, int? TechnicianLimit, DateOnly? StartsOn, DateOnly? EndsOn, string? Notes);
    public sealed record SuspendRequest(string? Reason);
    public sealed record PracticeRequest(bool? Practice);
    public sealed record ReactivateRequest(string? Reason, DateOnly? EndsOn, bool NoEnd);
    public sealed record DeleteClientRequest(string? ConfirmName, string? SkipExportReason);
    public sealed record OpenClientInput(string? Reason);

    /// <param name="console">The console group from <see cref="OperatorAuth.MapConsole"/>.</param>
    public static void MapConsoleClientEndpoints(this RouteGroupBuilder console)
    {
        var clients = console.MapGroup("/clients");
        clients.MapGet("", ListAsync);
        clients.MapPost("", CreateAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        clients.MapGet("/{id:guid}", PageAsync);
        clients.MapPut("/{id:guid}/plan", PlanAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        clients.MapPut("/{id:guid}/practice", PracticeAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        clients.MapPost("/{id:guid}/suspend", SuspendAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        clients.MapPost("/{id:guid}/reactivate", ReactivateAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        clients.MapPost("/{id:guid}/admins/{userId:guid}/resend-invite", ResendInviteAsync);
        clients.MapPost("/{id:guid}/admins/{userId:guid}/sign-out", SignOutAdminAsync);
        clients.MapPost("/{id:guid}/admins/{userId:guid}/reset-two-step", ResetTwoStepAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        clients.MapPost("/{id:guid}/clear-networks", ClearNetworksAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        clients.MapPost("/{id:guid}/open", OpenAsync); // 0.30.1: Owners and Support both (owner, D3)
        clients.MapPost("/{id:guid}/exports", StartExportAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        clients.MapGet("/{id:guid}/exports/{exportId:guid}/download", DownloadExportAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        clients.MapDelete("/{id:guid}", DeleteClientAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        console.MapGet("/deletions", DeletionsAsync);
        console.MapPost("/deletions/{id:guid}/ireland-purged", IrelandPurgedAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        DeletionCertificates.Map(console); // 0.30.0: the certificate of a finished deletion (any operator reads it; an Owner e-mails it)
        console.MapGet("/log", LogAsync);
    }

    /// <summary>A context bound to one organization that acts as CWorks: what it writes to the client's activity log is CWorks'.</summary>
    private static CmmsDbContext ClientDb(IServiceProvider sp, Guid tenantId) =>
        new(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenantId, null, "CWorks", "CWorks"));

    /// <summary>
    /// The organizations the console works on: all but those whose deletion has started (0.29.7). A client is gone from the console the moment
    /// its deletion starts, though its rows go in the background: it isn't listed, and it can't be opened, changed, reactivated, exported or
    /// deleted again (404, as once it is gone). The Deletions list shows it.
    /// </summary>
    public static IQueryable<Tenant> Clients(CmmsDbContext db) => db.Tenants.Where(t => !db.ClientDeletions.Any(d => d.ClientId == t.Id));

    // ---------------- Reading ----------------

    /// <summary>
    /// Every client (unconfirmed sign-ups and clients being deleted aside), by name: seats counted now against the limits, the latest sign-in,
    /// and the rest from the latest daily usage row (<c>usageDay</c> says which day; null figures before the first).
    /// </summary>
    private static async Task<IResult> ListAsync(HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        await using var platform = OperatorAuth.PlatformDb(sp);
        var tenants = await Clients(platform).AsNoTracking().Where(t => t.SignUpPendingSince == null).OrderBy(t => t.Name)
            .Select(t => new { t.Id, t.Name, t.Slug, t.Kind, t.State, t.EndsOn, t.OfficeUserLimit, t.TechnicianLimit, Setup = t.SetupSince != null }).ToListAsync(ct);
        var lastSignIns = await platform.Users.AsNoTracking().People().GroupBy(u => u.TenantId)
            .Select(g => new { TenantId = g.Key, At = g.Max(u => u.LastLoginAt) }).ToDictionaryAsync(x => x.TenantId, x => x.At, ct);
        var rows = new List<object>(tenants.Count);
        foreach (var t in tenants)
        {
            await using var db = ClientDb(sp, t.Id);
            var seats = await Seats.CountAsync(db, ct);
            var day = await db.UsageDays.AsNoTracking().OrderByDescending(u => u.Day).FirstOrDefaultAsync(ct);
            rows.Add(new
            {
                t.Id, t.Name, t.Slug, t.Kind, t.State, t.EndsOn, t.Setup,
                seats.Office, OfficeLimit = t.OfficeUserLimit, seats.Technicians, TechnicianLimit = t.TechnicianLimit, seats.Requesters,
                OverLimit = (t.OfficeUserLimit is { } office && seats.Office > office) || (t.TechnicianLimit is { } technicians && seats.Technicians > technicians),
                ActivePeople30 = day?.ActivePeople30, LastSignInAt = lastSignIns.GetValueOrDefault(t.Id), StorageBytes = day?.StorageBytes,
                WorkOrders30 = day?.WorkOrders30, AiActionsMonth = day?.AiActionsMonth, AiCostMonth = day?.AiCostMonth, UsageDay = day?.Day,
            });
        }
        return Results.Ok(rows);
    }

    /// <summary>
    /// One client: plan, dates, state, usage measured now, its administrators (active people in the Administrators group, users.manage or settings.manage: names and addresses
    /// only), twelve months of history, its exports and the operator log for it.
    /// </summary>
    private static async Task<IResult> PageAsync(Guid id, HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        var now = DateTimeOffset.UtcNow;
        await using var db = ClientDb(sp, id);
        var t = await Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        var usage = await ClientUsage.MeasureAsync(sp.GetRequiredService<DbContextOptions<CmmsDbContext>>(), id, now, ct);
        var adminIds = await EmailOutbox.UserIdsWithAnyPermissionAsync(db, TwoStepRules.AdministratorPermissions, ct);
        var admins = await db.Users.AsNoTracking().People().Where(u => u.TenantId == id && adminIds.Contains(u.Id) && u.IsActive && u.AnonymisedAt == null)
            .OrderBy(u => u.FullName).Select(u => new { u.Id, u.FullName, u.Email, Invited = u.PasswordHash == null, LastSignInAt = u.LastLoginAt }).ToListAsync(ct);
        var history = await HistoryAsync(db, now, ct);
        var exports = await db.OrganizationExports.AsNoTracking().OrderByDescending(e => e.RequestedAt).Take(20)
            .Select(e => new { e.Id, e.RequestedAt, e.RequestedBy, e.Status, e.Size, e.ReadyAt, e.ExpiresAt, e.DownloadedAt }).ToListAsync(ct);
        var log = await LogRowsAsync(db, id, PageLogEntries, ct);
        var visits = await db.SupportVisits.AsNoTracking().OrderByDescending(v => v.StartedAt).Take(PageVisits)
            .Select(v => new { v.OperatorName, v.StartedAt, v.EndedAt, v.EndedHow, v.Reason }).ToListAsync(ct);
        return Results.Ok(new
        {
            t.Id, t.Name, t.Slug, t.Kind, t.State, t.StartsOn, t.EndsOn, Notes = t.PlanNotes, t.Settings.DefaultLanguage, t.SuspendedManually, t.StateChangedAt, t.SetupSince, t.WentLiveAt, t.Practice,
            ReadOnlyUntil = t.Kind == PlanKind.Internal ? null : SubscriptionRules.ReadOnlyUntil(t.EndsOn), DeletionDueOn = SubscriptionRules.DeletionDueOn(t.SuspendedOn),
            OfficeLimit = t.OfficeUserLimit, TechnicianLimit = t.TechnicianLimit, Usage = usage, Admins = admins, History = history, Exports = exports, Log = log,
            Visits = visits,
        });
    }

    /// <summary>
    /// The last twelve UTC months, oldest first: users (office users and technicians) from each month's last daily row, null for a month
    /// without one, and the work orders created that month, counted now in one query (0.46.3: it was twelve, each able to time out).
    /// SQL Server's DATEDIFF counts months between datetimeoffset values in UTC, so a work order lands in the UTC month it was made.
    /// </summary>
    private static async Task<List<object>> HistoryAsync(CmmsDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var utc = now.UtcDateTime;
        var first = new DateOnly(utc.Year, utc.Month, 1).AddMonths(-11);
        var days = await db.UsageDays.AsNoTracking().Where(u => u.Day >= first).Select(u => new { u.Day, u.OfficeUsers, u.Technicians }).ToListAsync(ct);
        var from = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var to = from.AddMonths(12);
        var counts = await db.WorkOrders.AsNoTracking()
            .Where(w => w.CreatedAt >= from && w.CreatedAt < to)
            .GroupBy(w => EF.Functions.DateDiffMonth(from, w.CreatedAt))
            .Select(g => new { Index = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Index, x => x.Count, ct);
        var months = new List<object>(12);
        for (var i = 0; i < 12; i++)
        {
            var month = first.AddMonths(i);
            var next = month.AddMonths(1);
            var last = days.Where(d => d.Day >= month && d.Day < next).MaxBy(d => d.Day);
            months.Add(new { Month = month.ToString("yyyy-MM", CultureInfo.InvariantCulture), Users = last is null ? (int?)null : last.OfficeUsers + last.Technicians, WorkOrders = counts.GetValueOrDefault(i) });
        }
        return months;
    }

    /// <summary>The operator log, newest first: everything, or one client's; <c>take</c> entries (100 when not given, 500 at most).</summary>
    private static async Task<IResult> LogAsync(Guid? clientId, int? take, HttpContext http, CancellationToken ct)
    {
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        return Results.Ok(await LogRowsAsync(db, clientId, Math.Clamp(take ?? PageLogEntries, 1, MaxLogEntries), ct));
    }

    private static async Task<List<object>> LogRowsAsync(CmmsDbContext db, Guid? clientId, int take, CancellationToken ct)
    {
        var q = db.OperatorLogEntries.AsNoTracking();
        if (clientId is { } client) q = q.Where(e => e.ClientId == client);
        var entries = await q.OrderByDescending(e => e.At).ThenByDescending(e => e.Id).Take(take).ToListAsync(ct);
        return entries.Select(e => (object)new
        {
            e.Id, e.At, e.OperatorName, e.Action, e.ClientId, e.ClientName,
            Changes = e.Changes is null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(e.Changes), e.Reason,
        }).ToList();
    }

    // ---------------- Creating a client ----------------

    /// <summary>
    /// A new organization with its usual starting lists and roles, the plan, and its first administrator, who has no password and is
    /// e-mailed an invitation (in the organization's language) to choose one. The organization, the plan, the link, the e-mail and the
    /// log entry are saved together. Refused when e-mail can't be sent: the invitation would reach nobody.
    /// </summary>
    private static async Task<IResult> CreateAsync(NewClientRequest req, HttpContext http, IPasswordHasher<AppUser> hasher, EmailOutbox outbox, ILoggerFactory logs,
        CancellationToken ct)
    {
        var name = req.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 200) return OperatorAuth.Problem("Enter the organization's name (up to 200 characters).");
        var slug = string.IsNullOrWhiteSpace(req.Slug) ? null : req.Slug.Trim();
        if (slug is not null && TenantProvisioning.Slugify(slug) != slug)
            return OperatorAuth.Problem("Use lowercase letters, numbers and single dashes for the short name (up to 60 characters).");
        if (req.DefaultLanguage is not (Languages.English or Languages.Arabic)) return OperatorAuth.Problem("Choose English or Arabic.");
        if (PlanProblem(req.Kind, req.OfficeUserLimit, req.TechnicianLimit, req.StartsOn, req.EndsOn, req.Notes) is { } plan) return OperatorAuth.Problem(plan);
        var adminName = req.AdminName?.Trim();
        if (string.IsNullOrEmpty(adminName) || adminName.Length > 200) return OperatorAuth.Problem("Enter the administrator's name (up to 200 characters).");
        var adminEmail = req.AdminEmail?.Trim();
        if (!EmailText.IsAddress(adminEmail)) return OperatorAuth.Problem("Enter a valid e-mail address for the administrator.");
        if (!outbox.Available) return OperatorAuth.Problem(NoEmail);

        var sp = http.RequestServices;
        ConsoleOperator me;
        await using (var platform = OperatorAuth.PlatformDb(sp))
        {
            if (await TakenAsync(platform, slug, adminEmail!, ct) is { } taken) return OperatorAuth.Problem(taken);
            // Chosen here, not by the provisioning, so a short name taken at the same moment is recognised below as the one this used.
            slug ??= await TenantProvisioning.FreeSlugAsync(platform, name, ct);
            me = await OperatorAuth.CurrentAsync(platform, http.User, ct);
        }
        var now = DateTimeOffset.UtcNow;
        var tenantId = Guid.CreateVersion7();
        var notes = Clean(req.Notes);
        try
        {
            await using var db = ClientDb(sp, tenantId);
            await TenantProvisioning.CreateAsync(db, hasher, tenantId, name, adminName, adminEmail!, adminPassword: null, language: req.DefaultLanguage, ct: ct, slug: slug,
                finish: async (tenant, admin, tk) =>
                {
                    tenant.Kind = req.Kind!.Value;
                    tenant.OfficeUserLimit = req.OfficeUserLimit;
                    tenant.TechnicianLimit = req.TechnicianLimit;
                    tenant.StartsOn = req.StartsOn;
                    tenant.EndsOn = req.EndsOn;
                    tenant.PlanNotes = notes;
                    var token = await PasswordLinks.IssueAsync(db, admin, PasswordLinkPurpose.Invite, now, tk);
                    await outbox.InvitationAsync(db, tenant, admin, token, tk);
                    OperatorLog.Add(db, me.FullName, me.Id, "ClientCreated", tenantId, tenant.Name, new
                    {
                        slug = tenant.Slug, kind = tenant.Kind.ToString(), officeUserLimit = tenant.OfficeUserLimit, technicianLimit = tenant.TechnicianLimit,
                        startsOn = tenant.StartsOn, endsOn = tenant.EndsOn, notes, defaultLanguage = req.DefaultLanguage, adminId = admin.Id, adminName = admin.FullName,
                    });
                    await db.SaveChangesAsync(tk);
                });
        }
        catch (DbUpdateException)
        {
            // Taken by someone else a moment ago (the short name and the address are unique).
            await using var platform = OperatorAuth.PlatformDb(sp);
            if (await TakenAsync(platform, slug, adminEmail!, ct) is { } taken) return OperatorAuth.Problem(taken);
            throw;
        }
        // Dates already near or past: the state follows them at once rather than at the next hourly run. The client is saved by now, so a
        // failure here is logged (the id and the exception type only) and the hourly cycle brings the state up to date.
        try { await Subscriptions.ApplyAsync(sp, tenantId, now, me.FullName, me.Id, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logs.CreateLogger(nameof(ConsoleClientEndpoints)).LogError("Client {TenantId} created; its state wasn't brought up to date ({Error})", tenantId, ex.GetType().Name);
        }
        return Results.Ok(new { id = tenantId });
    }

    /// <summary>Why the short name or the administrator's address can't be used, or null.</summary>
    private static async Task<string?> TakenAsync(CmmsDbContext platform, string? slug, string adminEmail, CancellationToken ct)
    {
        var normalized = adminEmail.ToUpperInvariant();
        if (await platform.Users.AnyAsync(u => u.NormalizedEmail == normalized || u.NormalizedUserName == normalized, ct)) return EmailTaken;
        if (slug is not null && await platform.Tenants.AnyAsync(t => t.Slug == slug, ct)) return SlugTaken;
        return null;
    }

    // ---------------- The plan ----------------

    /// <summary>What is wrong with a plan, or null.</summary>
    private static string? PlanProblem(PlanKind? kind, int? officeLimit, int? technicianLimit, DateOnly? startsOn, DateOnly? endsOn, string? notes)
    {
        if (kind is not { } k || !Enum.IsDefined(k)) return "Choose Trial, Paid or Internal.";
        if (officeLimit is < 1) return "The office users limit is at least 1 (empty for no limit).";
        if (technicianLimit is < 0) return "The technicians limit can't be negative (empty for no limit).";
        if (startsOn is { } s && endsOn is { } e && e < s) return EndsBeforeStart;
        if (k == PlanKind.Trial && endsOn is null) return "A trial needs an end date.";
        if (Clean(notes)?.Length > 2000) return "Keep the notes to 2,000 characters.";
        return null;
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Adds <c>field: { from, to }</c> to <paramref name="changes"/> when the value changes.</summary>
    private static void Track<T>(Dictionary<string, object?> changes, string field, T from, T to)
    {
        if (!EqualityComparer<T>.Default.Equals(from, to)) changes[field] = new { from, to };
    }

    /// <summary>
    /// The whole plan, replaced: kind, limits (empty = none), dates (no Ends on = no end) and CWorks' notes. Lowering a limit below what is
    /// used is allowed (nobody loses access; the client shows as over limit). What changed goes in the operator log, and, without the notes,
    /// in the client's activity log as CWorks. A new Ends on starts its reminders afresh; then the state follows the dates (a manual
    /// suspension holds whatever they say).
    /// </summary>
    private static async Task<IResult> PlanAsync(Guid id, PlanRequest req, HttpContext http, CancellationToken ct)
    {
        if (PlanProblem(req.Kind, req.OfficeUserLimit, req.TechnicianLimit, req.StartsOn, req.EndsOn, req.Notes) is { } problem) return OperatorAuth.Problem(problem);
        var sp = http.RequestServices;
        var now = DateTimeOffset.UtcNow;
        await using var db = ClientDb(sp, id);
        var t = await Clients(db).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var kind = req.Kind!.Value;
        var notes = Clean(req.Notes);
        var changes = new Dictionary<string, object?>();
        Track(changes, "kind", t.Kind.ToString(), kind.ToString());
        Track(changes, "officeUserLimit", t.OfficeUserLimit, req.OfficeUserLimit);
        Track(changes, "technicianLimit", t.TechnicianLimit, req.TechnicianLimit);
        Track(changes, "startsOn", t.StartsOn, req.StartsOn);
        Track(changes, "endsOn", t.EndsOn, req.EndsOn);
        var clientChanges = new Dictionary<string, object?>(changes); // the notes are CWorks' own
        Track(changes, "notes", t.PlanNotes, notes);
        if (changes.Count > 0)
        {
            if (t.EndsOn != req.EndsOn) Subscriptions.EndsOnChanged(t);
            t.Kind = kind;
            t.OfficeUserLimit = req.OfficeUserLimit;
            t.TechnicianLimit = req.TechnicianLimit;
            t.StartsOn = req.StartsOn;
            t.EndsOn = req.EndsOn;
            t.PlanNotes = notes;
            if (clientChanges.Count > 0) AuditLog.Event(db, "Tenant", id, "PlanChanged", clientChanges);
            OperatorLog.Add(db, me.FullName, me.Id, "PlanChanged", id, t.Name, changes);
            if (!await SavedAsync(db, id, ct)) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        }
        var state = await Subscriptions.ApplyAsync(sp, id, now, me.FullName, me.Id, ct);
        return Results.Ok(new { ok = true, state });
    }

    // ---------------- Practice copy ----------------

    public const string PracticeNeedsAnswer = "Say whether this client is a practice copy.";
    public const string ShadowNoPractice = "A client in shadow sync can't be a practice copy.";

    /// <summary>
    /// Marks the client as a practice copy, or not (an Owner; <c>{ practice }</c>, D20): a practice copy sends no e-mail, no push and no order to a
    /// supplier, and is otherwise a normal organization. Refused for a client in shadow sync (400). Saying what already is changes nothing and logs
    /// nothing. Logs <c>PracticeMarked</c> or <c>PracticeUnmarked</c>, and the gate forgets the client at once.
    /// </summary>
    private static async Task<IResult> PracticeAsync(Guid id, PracticeRequest? req, HttpContext http, CancellationToken ct)
    {
        if (req?.Practice is not { } practice) return OperatorAuth.Problem(PracticeNeedsAnswer);
        var sp = http.RequestServices;
        await using var db = ClientDb(sp, id);
        var t = await Clients(db).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        if (practice && t.ShadowSince is not null) return OperatorAuth.Problem(ShadowNoPractice);
        if (t.Practice != practice)
        {
            var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
            t.Practice = practice;
            OperatorLog.Add(db, me.FullName, me.Id, practice ? "PracticeMarked" : "PracticeUnmarked", id, t.Name);
            if (!await SavedAsync(db, id, ct)) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
            SubscriptionGate.Invalidate(sp.GetRequiredService<IMemoryCache>(), id);
        }
        return Results.Ok(new { ok = true, practice });
    }

    // ---------------- Suspending and reactivating ----------------

    /// <summary>
    /// Saves a change to a client read a moment ago, under its row lock. False, with nothing saved, when the client has been deleted since (its
    /// row is gone) or its deletion has started since (0.29.7: its row stays while its rows go, and nothing may change it, least of all bring it
    /// back): the deletion's claim and this save take the same row lock, so one of them waits for the other. Any other failure fails the request.
    /// </summary>
    internal static async Task<bool> SavedAsync(CmmsDbContext db, Guid clientId, CancellationToken ct)
    {
        var saved = await db.InTransactionAsync(async tk =>
        {
            var held = await db.Database.SqlQuery<Guid>($"SELECT [Id] AS [Value] FROM [Tenants] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {clientId}").ToListAsync(tk);
            // A statement of its own, after the lock, so it sees a deletion started while this request waited for the row.
            if (held.Count == 0 || await db.ClientDeletions.AnyAsync(d => d.ClientId == clientId, tk)) return false;
            await db.SaveChangesAsync(acceptAllChangesOnSuccess: false, tk); // accepted once committed: a retry saves the same changes again
            return true;
        }, ct);
        if (saved) db.ChangeTracker.AcceptAllChanges();
        return saved;
    }

    private static string? ReasonProblem(string? reason) =>
        Clean(reason) is not { } r ? "Give a reason." : r.Length > MaxReasonLength ? ReasonTooLong : null;

    /// <summary>
    /// Suspends the client now, with a reason, until someone reactivates it (new dates don't lift it): from the organization's today, or
    /// from the day its dates already suspended it (deletion falls due 90 days after that day either way). Its people are signed out
    /// everywhere and can't sign in; the state change goes in both logs.
    /// </summary>
    private static async Task<IResult> SuspendAsync(Guid id, SuspendRequest req, HttpContext http, CancellationToken ct)
    {
        if (ReasonProblem(req.Reason) is { } problem) return OperatorAuth.Problem(problem);
        var sp = http.RequestServices;
        var now = DateTimeOffset.UtcNow;
        await using var db = ClientDb(sp, id);
        var t = await Clients(db).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        if (t.SuspendedManually) return OperatorAuth.Problem("This client is already suspended.");
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        t.SuspendedManually = true;
        // Already suspended by its dates: that day stays, so deletion doesn't fall due later than it would have.
        t.SuspendedOn ??= SubscriptionRules.Today(t.Settings.TimeZone, now);
        OperatorLog.Add(db, me.FullName, me.Id, "ClientSuspended", id, t.Name, new { suspendedOn = t.SuspendedOn }, Clean(req.Reason));
        if (!await SavedAsync(db, id, ct)) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        var state = await Subscriptions.ApplyAsync(sp, id, now, me.FullName, me.Id, ct);
        return Results.Ok(new { ok = true, state });
    }

    /// <summary>
    /// Brings back a client that is suspended (by hand or by its dates) or read-only, with a reason. It always comes back with a future end
    /// or none: when Ends on has passed, a new future date or "no end" is needed. Clears the manual suspension, sets the new Ends on (its
    /// reminders start afresh), and the state follows the dates.
    /// </summary>
    private static async Task<IResult> ReactivateAsync(Guid id, ReactivateRequest req, HttpContext http, CancellationToken ct)
    {
        if (ReasonProblem(req.Reason) is { } problem) return OperatorAuth.Problem(problem);
        var sp = http.RequestServices;
        var now = DateTimeOffset.UtcNow;
        await using var db = ClientDb(sp, id);
        var t = await Clients(db).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        if (!t.SuspendedManually && t.State < SubscriptionState.ReadOnly) return OperatorAuth.Problem("This client isn't suspended or read-only.");
        var endsOn = req.NoEnd ? null : req.EndsOn ?? t.EndsOn;
        if (endsOn is { } end && end <= SubscriptionRules.Today(t.Settings.TimeZone, now)) return OperatorAuth.Problem(NeedsEndDate);
        if (endsOn is null && t.Kind == PlanKind.Trial) return OperatorAuth.Problem("A trial needs an end date.");
        if (t.StartsOn is { } starts && endsOn is { } ends && ends < starts) return OperatorAuth.Problem(EndsBeforeStart);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var changes = new Dictionary<string, object?>();
        Track(changes, "endsOn", t.EndsOn, endsOn);
        if (changes.Count > 0)
        {
            AuditLog.Event(db, "Tenant", id, "PlanChanged", changes);
            Subscriptions.EndsOnChanged(t);
            t.EndsOn = endsOn;
        }
        t.SuspendedManually = false;
        OperatorLog.Add(db, me.FullName, me.Id, "ClientReactivated", id, t.Name, changes, Clean(req.Reason));
        if (!await SavedAsync(db, id, ct)) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        var state = await Subscriptions.ApplyAsync(sp, id, now, me.FullName, me.Id, ct);
        return Results.Ok(new { ok = true, state });
    }

    // ---------------- Administrators ----------------

    /// <summary>One of the client's administrators (an active person in the Administrators group: users.manage or settings.manage, as <see cref="TwoStepRules"/> reads it), tracked; null when they aren't one.</summary>
    private static async Task<AppUser?> AdminAsync(CmmsDbContext db, Guid tenantId, Guid userId, CancellationToken ct)
    {
        if (!(await EmailOutbox.UserIdsWithAnyPermissionAsync(db, TwoStepRules.AdministratorPermissions, ct)).Contains(userId)) return null;
        return await db.Users.People().FirstOrDefaultAsync(u => u.Id == userId && u.TenantId == tenantId && u.IsActive && u.AnonymisedAt == null, ct);
    }

    /// <summary>
    /// A fresh link for an administrator, as from the client's own Users page: an invitation (7 days) if they never chose a password, a
    /// reset (1 hour) if they did. Their earlier links stop working. Not while the organization is suspended.
    /// </summary>
    private static async Task<IResult> ResendInviteAsync(Guid id, Guid userId, HttpContext http, EmailOutbox outbox, CancellationToken ct)
    {
        await using var db = ClientDb(http.RequestServices, id);
        var tenant = await Clients(db).FirstOrDefaultAsync(t => t.Id == id, ct);
        if (tenant is null) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        if (await AdminAsync(db, id, userId, ct) is not { } user) return OperatorAuth.Problem(AdminNotFound, StatusCodes.Status404NotFound);
        if (!outbox.Available) return OperatorAuth.Problem(NoEmail);
        if (!EmailText.IsAddress(user.Email?.Trim())) return OperatorAuth.Problem("This administrator's e-mail address can't receive mail.");
        if (!await PasswordLinks.UsableAsync(db, user, ct)) return OperatorAuth.Problem("No link can be sent while this organization is suspended.");
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var purpose = await AdminEndpoints.SendPasswordLinkAsync(db, outbox, user, DateTimeOffset.UtcNow, ct);
        OperatorLog.Add(db, me.FullName, me.Id, "AdminLinkSent", id, tenant.Name, new { userId, fullName = user.FullName, purpose = purpose.ToString() });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { purpose = purpose.ToString() });
    }

    /// <summary>
    /// Signs an administrator out everywhere: every device's session ends, the security stamp changes, older sign-ins are refused, and
    /// any password link already e-mailed stops working.
    /// </summary>
    private static async Task<IResult> SignOutAdminAsync(Guid id, Guid userId, HttpContext http, IMemoryCache cache, CancellationToken ct)
    {
        await using var db = ClientDb(http.RequestServices, id);
        var tenant = await Clients(db).AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (tenant is null) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        if (await AdminAsync(db, id, userId, ct) is not { } user) return OperatorAuth.Problem(AdminNotFound, StatusCodes.Status404NotFound);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var now = DateTimeOffset.UtcNow;
        await DeviceEndpoints.EndSignInsAsync(db, cache, user, now, ct);
        OperatorLog.Add(db, me.FullName, me.Id, "AdminSignedOut", id, tenant.Name, new { userId, fullName = user.FullName });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { ok = true });
    }

    /// <summary>The name an administrator's e-mail gives for a reset made here.</summary>
    public const string SupportActor = "CWorks support";

    /// <summary>
    /// Resets an administrator's two-step sign-in (0.30.0, R50), for a client whose administrator lost their phone: everything the organization's
    /// own "sign out everywhere and reset two-step" does (every session ends, links e-mailed stop working, a half-way sign-in can't finish,
    /// authenticator, recovery codes and passkeys are gone) and the person is e-mailed that CWorks support did it. Their password stays and nothing
    /// is forced: their next sign-in with it lands on two-step setup if the organization requires it, else goes straight in. Only an administrator
    /// of that client (the Administrators group rule); the client's activity log shows CWorks did it, the operator log shows which operator.
    /// </summary>
    private static async Task<IResult> ResetTwoStepAsync(Guid id, Guid userId, HttpContext http, IMemoryCache cache, EmailOutbox mail, CancellationToken ct)
    {
        await using var db = ClientDb(http.RequestServices, id);
        var tenant = await Clients(db).AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (tenant is null) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        if (await AdminAsync(db, id, userId, ct) is not { } user) return OperatorAuth.Problem(AdminNotFound, StatusCodes.Status404NotFound);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        await DeviceEndpoints.EndSignInsAsync(db, cache, user, DateTimeOffset.UtcNow, ct);
        AuditLog.Event(db, "AppUser", userId, "SignedOutEverywhere"); // as the organization's own force-out writes it
        TwoStepUser.Clear(user);
        await SignInGate.ClearPasskeysAsync(db, userId, ct);
        AuditLog.Event(db, "AppUser", userId, "TwoStepReset");
        await mail.TwoStepNoticeAsync(db, tenant, user, TwoStepNotice.ResetByAdmin, SupportActor, ct);
        OperatorLog.Add(db, me.FullName, me.Id, "ResetClientAdminTwoStep", id, tenant.Name, new { userId, fullName = user.FullName });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { ok = true });
    }

    /// <summary>
    /// Empties a client's allowed networks (0.30.0, R41), for a client whose list locks its own people out: office users can come in from
    /// anywhere again, at once (the cached rule is forgotten here; other servers within 60 seconds). The keys tick goes with the list, as when the
    /// organization saves an empty one. The client's activity log gets the same <c>SettingsChanged</c> line its own save writes (as CWorks); an
    /// already empty list changes and logs nothing.
    /// </summary>
    private static async Task<IResult> ClearNetworksAsync(Guid id, HttpContext http, IMemoryCache cache, CancellationToken ct)
    {
        await using var db = ClientDb(http.RequestServices, id);
        var tenant = await Clients(db).FirstOrDefaultAsync(t => t.Id == id, ct);
        if (tenant is null) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var settings = tenant.Settings;
        var security = settings.Security;
        if (security.AllowedNetworks.Count > 0)
        {
            var changes = new Dictionary<string, object?> { ["security.allowedNetworks"] = new { from = string.Join(", ", security.AllowedNetworks), to = "" } };
            if (security.NetworksCoverApiKeys) changes["security.networksCoverApiKeys"] = new { from = true, to = false };
            security.AllowedNetworks = [];
            security.NetworksCoverApiKeys = false;
            tenant.Settings = settings;
            db.Entry(tenant).Property(t => t.Settings).IsModified = true;
            AuditLog.Event(db, "Tenant", id, "SettingsChanged", changes);
            OperatorLog.Add(db, me.FullName, me.Id, "ClearClientNetworks", id, tenant.Name, new { cleared = changes.Count });
            if (!await SavedAsync(db, id, ct)) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        }
        OrgNetworks.Invalidate(cache, id);
        return Results.Ok(new { ok = true });
    }

    // ---------------- Support visits ----------------

    /// <summary>
    /// Open client (0.30.1, spec §6.2): this browser goes into the client app as the organization's hidden support account, with full
    /// administrator access, and every change it makes there shows as "CWorks (operator)". Refused for a sign-up not yet confirmed and for a
    /// client that is switched off, suspended or due for deletion (one being deleted is gone: 404). A visit this console session already has
    /// open elsewhere ends first (the browser holds one client sign-in). The visit goes in the operator log (<c>ClientOpened</c>, with the
    /// optional reason) and the client's activity log (<c>SupportVisitStarted</c>, under the operator's name); the sign-in gate then starts
    /// its session and writes the client cookie.
    /// </summary>
    private static async Task<IResult> OpenAsync(Guid id, [Microsoft.AspNetCore.Mvc.FromBody] OpenClientInput? req, HttpContext http, IMemoryCache cache, CancellationToken ct)
    {
        var sp = http.RequestServices;
        await using var db = ClientDb(sp, id);
        var tenant = await Clients(db).AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (tenant is null) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        if (tenant.SignUpPendingSince != null) return OperatorAuth.Problem(SignUpNotConfirmed);
        if (!tenant.IsActive || tenant.State >= SubscriptionState.Suspended) return OperatorAuth.Problem(ReactivateFirst);
        var reason = Clean(req?.Reason);
        if (reason is { Length: > MaxVisitReasonLength }) return OperatorAuth.Problem(VisitReasonTooLong);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var consoleSession = Guid.Parse(http.User.FindFirstValue(OperatorAuth.SessionClaim)!);
        await using (var platform = OperatorAuth.PlatformDb(sp))
            await SupportVisits.EndAsync(platform, cache, platform.SupportVisits.IgnoreQueryFilters().Where(v => v.OperatorSessionId == consoleSession),
                SupportVisitEnds.OpenedAnother, ct);
        var account = await SupportAccounts.EnsureAsync(db, id, ct);
        var visit = new SupportVisit
        {
            TenantId = id, OperatorId = me.Id, OperatorName = me.FullName, OperatorSessionId = consoleSession, StartedAt = DateTimeOffset.UtcNow, Reason = reason,
        };
        db.SupportVisits.Add(visit);
        OperatorLog.Add(db, me.FullName, me.Id, "ClientOpened", id, tenant.Name, null, reason);
        AuditLog.Event(db, "AppUser", account.Id, "SupportVisitStarted", new { operatorName = me.FullName, reason }, id, account.Id, SupportAccounts.ActorName(me.FullName));
        if (!await SavedAsync(db, id, ct)) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        await SupportVisits.OpenOrEndAsync(sp, cache, visit.Id, () => SignInGate.StartSupportVisitAsync(http, account, visit, ct));
        try { await SupportNotice.QueueAsync(db, sp.GetRequiredService<EmailOutbox>(), tenant, me.FullName, reason, visit.StartedAt, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The visit stands; ids only, never an address.
            sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(SupportNotice)).LogError("Support visit e-mail failed for {TenantId} ({Error})", id, ex.GetType().Name);
        }
        return Results.Ok(new { ok = true });
    }

    // ---------------- Exports ----------------

    /// <summary>
    /// Starts a full export of the client's data (<see cref="OrganizationExports"/>), or returns the one already queued or being built (a copy from the last 24 hours holds a new one back: 409). Any
    /// state will do: a suspended client's data is exported before it is deleted. The client's activity log shows CWorks asked; the operator
    /// log names the operator.
    /// </summary>
    private static async Task<IResult> StartExportAsync(Guid id, HttpContext http, CancellationToken ct)
    {
        await using var db = ClientDb(http.RequestServices, id);
        var t = await Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var asked = await OrganizationExports.RequestAsync(db, OrganizationExports.CWorks, ct,
            created: export => OperatorLog.Add(db, me.FullName, me.Id, "ExportRequested", id, t.Name, new { exportId = export.Id }));
        if (asked.WaitUntil is not null) // the console is English only
            return Results.Problem(title: asked.Words(t.Settings.TimeZone), statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["code"] = OrganizationExports.CooldownCode });
        if (asked.Export is not { } e) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound); // deleted a moment ago
        return Results.Ok(new { e.Id, e.RequestedAt, e.RequestedBy, e.Status, e.Size, e.ReadyAt, e.ExpiresAt, e.DownloadedAt });
    }

    /// <summary>Downloads one of the client's ready exports (refused as <see cref="OrganizationExports.OpenAsync"/> says); both logs record it.</summary>
    private static async Task<IResult> DownloadExportAsync(Guid id, Guid exportId, HttpContext http, IFileStorage storage, CancellationToken ct)
    {
        await using var db = ClientDb(http.RequestServices, id);
        var t = await Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var download = await OrganizationExports.OpenAsync(db, storage, exportId, DateTimeOffset.UtcNow, ct,
            downloaded: export => OperatorLog.Add(db, me.FullName, me.Id, "ExportDownloaded", id, t.Name, new { exportId = export.Id }));
        if (download.Content is not { } content) return OperatorAuth.Problem(download.Refusal!, download.Status);
        http.Response.Headers.CacheControl = "no-store"; // a full copy of the client's data: never kept by a browser or proxy
        return Results.File(content, "application/zip", download.FileName);
    }

    // ---------------- Deleting ----------------

    /// <summary>
    /// Starts deleting a suspended client (or one due for deletion) for good, once the Owner has typed its name (trimmed, any letter case) and
    /// either an export finished in the last <see cref="ExportRecentFor"/> exists or a reason for deleting without one is given. Its sessions are
    /// ended again (suspension ended them already). Then, in one transaction: the claim, which checks under the organization's row lock that it is
    /// still suspended or due for deletion and still as it was read (its manual suspension and Ends on: a reactivation in flight makes it a 409)
    /// and that no deletion of it has started (a delete that got there first, finished or not, makes it a 404); what it has, counted, and where its
    /// files are, listed; and the deletion record (not completed yet) with the operator log entry <c>ClientDeletionStarted</c> (with any reason
    /// given). It answers 202 with the record's id at once: <see cref="ClientDeletionWorker"/> removes the rows in small batches, then the files
    /// (its export zips with them, as intended; a file the storage refuses is counted on the record, never an error), then completes the record
    /// and writes <c>ClientDeleted</c>. From the start the console treats the client as gone (<see cref="Clients"/>). The record keeps the name,
    /// short name, created date and counts, never a record of the client's, and says when the database copies and London's file versions are
    /// gone. Ireland's copies wait for the AWS administrator's purge (<c>deploy/aws/dr-purge-org.sh</c>). 0.29.7: refused while a 4CSQL check or
    /// import of the client is waiting or running (an import writing into a client being deleted would fight the eraser), with
    /// <see cref="LegacyImportTexts.StopBeforeDelete"/>.
    /// </summary>
    private static async Task<IResult> DeleteClientAsync(Guid id, [Microsoft.AspNetCore.Mvc.FromBody] DeleteClientRequest? req, HttpContext http,
        ClientDeletionWorker worker, IMemoryCache cache, IConfiguration config, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        var t = await Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        if (t.State is not (SubscriptionState.Suspended or SubscriptionState.DueForDeletion)) return OperatorAuth.Problem(DeleteOnlyStopped);
        if (!string.Equals(req?.ConfirmName?.Trim(), t.Name.Trim(), StringComparison.OrdinalIgnoreCase)) return OperatorAuth.Problem(DeleteNameMismatch);
        var reason = Clean(req?.SkipExportReason);
        if (reason?.Length > MaxReasonLength) return OperatorAuth.Problem(ReasonTooLong);
        var recent = now - ExportRecentFor;
        var exportId = await db.OrganizationExports.IgnoreQueryFilters().Where(e => e.TenantId == id && e.ReadyAt != null && e.ReadyAt >= recent)
            .OrderByDescending(e => e.ReadyAt).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
        if (exportId is null && reason is null) return OperatorAuth.Problem(ExportFirst);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);

        var today = SubscriptionRules.Today(t.Settings.TimeZone, now);
        var deletion = new ClientDeletion
        {
            ClientId = id, ClientName = t.Name, Slug = t.Slug, ClientCreatedAt = t.CreatedAt, DeletedAt = now, DeletedBy = me.FullName,
            Counts = "{}", ExportId = exportId, SkippedExportReason = exportId is null ? reason : null,
            // Counted from today for now; ClientDeletionWorker moves both on to the day the deletion completes, in this time zone.
            DatabaseCopiesGoneBy = today.AddDays(config.GetValue("Operator:DatabaseBackupDays", DefaultDatabaseBackupDays)),
            LondonFileVersionsGoneBy = today.AddDays(LondonFileVersionDays), TimeZone = t.Settings.TimeZone,
        };
        await Sessions.RevokeAsync(db, cache, db.UserSessions.IgnoreQueryFilters().Where(s => s.TenantId == id), ct);
        var (manual, endsOn) = (t.SuspendedManually, t.EndsOn);
        bool started;
        try
        {
            started = await db.InTransactionAsync(async tk =>
            {
                db.ChangeTracker.Clear(); // a retry starts from nothing: what a failed attempt added isn't added twice
                // The claim: still stopped, and still as it was read (a reactivation saves SuspendedManually and Ends on before the state follows).
                if (await db.Tenants
                        .Where(x => x.Id == id && (x.State == SubscriptionState.Suspended || x.State == SubscriptionState.DueForDeletion)
                            && x.SuspendedManually == manual && x.EndsOn == endsOn)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false), tk) != 1)
                    return false;
                // Holding the row now, in a statement of its own (so it sees a deletion another request saved while this one waited): none yet.
                if (await db.ClientDeletions.AnyAsync(d => d.ClientId == id, tk)) return false;
                // 0.29.7: no 4CSQL check or import of the client waiting or running, also read under the row lock (queuing one takes the same lock).
                // Thrown, so the claim is rolled back and the refusal saves nothing.
                if (await db.LegacyImportJobs.IgnoreQueryFilters().AnyAsync(j => j.TenantId == id && LegacyImportRules.OpenStatuses.Contains(j.Status), tk))
                    throw new ImportStillOpenException();
                // What there is to delete, read under the row lock: an export asked for before this point is counted and its file listed; one asked
                // for after it is refused (OrganizationExports.RequestAsync).
                var counts = await OrganizationEraser.CountsAsync(db, id, tk);
                deletion.Counts = JsonSerializer.Serialize(counts);
                deletion.RowsTotal = counts.Values.Sum(n => (long)n);
                deletion.FileKeys = JsonSerializer.Serialize(await OrganizationEraser.StorageKeysAsync(db, id, tk));
                deletion.BackupKeys = JsonSerializer.Serialize(await ClientBackups.ToRemoveAsync(db, id, tk), JsonSerializerOptions.Web);
                db.ClientDeletions.Add(deletion);
                OperatorLog.Add(db, me.FullName, me.Id, ClientDeletionWorker.StartedAction, id, t.Name, new { deletionId = deletion.Id, exportId }, reason);
                await db.SaveChangesAsync(tk);
                return true;
            }, ct);
        }
        // A queued or waiting job could wait all day for its turn: the Owner stops it rather than waits.
        catch (ImportStillOpenException) { return OperatorAuth.Problem(LegacyImportTexts.StopBeforeDelete); }
        // Not started: changed meanwhile (409), or deleted or being deleted by someone else (404); unless a retry after a lost reply found its
        // own deletion already saved.
        if (!started && !await db.ClientDeletions.AnyAsync(d => d.Id == deletion.Id, ct))
            return await Clients(db).AnyAsync(x => x.Id == id, ct)
                ? OperatorAuth.Problem(DeleteOnlyStopped, StatusCodes.Status409Conflict)
                : OperatorAuth.Problem(ClientNotFound, StatusCodes.Status404NotFound);
        SubscriptionGate.Invalidate(cache, id);
        worker.Wake();
        return Results.Accepted(value: new { deletionId = deletion.Id });
    }

    /// <summary>A deletion's claim met a 4CSQL check or import still waiting or running: thrown inside its transaction so nothing is saved.</summary>
    private sealed class ImportStillOpenException : Exception;

    /// <summary>
    /// Every deletion record, newest first, for any operator: names, dates, counts and where the copies stand, never a client's records (nor the
    /// file list a running deletion works from). One still running has no <c>completedAt</c>; <c>rowsDeleted</c> of <c>rowsTotal</c> says how far it is.
    /// </summary>
    private static async Task<IResult> DeletionsAsync(HttpContext http, CancellationToken ct)
    {
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        var rows = await db.ClientDeletions.AsNoTracking().OrderByDescending(d => d.DeletedAt).Select(d => new
        {
            d.Id, d.ClientId, d.ClientName, d.Slug, d.ClientCreatedAt, d.DeletedAt, d.DeletedBy, d.Counts, d.ExportId, d.SkippedExportReason,
            d.DatabaseCopiesGoneBy, d.LondonFileVersionsGoneBy, d.FilesNotDeleted, d.IrelandPurgedAt, d.IrelandPurgedBy, d.CompletedAt, d.RowsTotal, d.RowsDeleted,
        }).ToListAsync(ct);
        return Results.Ok(rows.Select(d => new
        {
            d.Id, d.ClientId, d.ClientName, d.Slug, d.ClientCreatedAt, d.DeletedAt, d.DeletedBy, Counts = JsonSerializer.Deserialize<JsonElement>(d.Counts),
            d.ExportId, d.SkippedExportReason, d.DatabaseCopiesGoneBy, d.LondonFileVersionsGoneBy, d.FilesNotDeleted, d.IrelandPurgedAt, d.IrelandPurgedBy,
            d.CompletedAt, d.RowsTotal, d.RowsDeleted,
        }));
    }

    /// <summary>
    /// The AWS administrator has run the Ireland purge for a deleted client: an Owner marks it, once (the first date stays), and the operator log
    /// records it.
    /// </summary>
    private static async Task<IResult> IrelandPurgedAsync(Guid id, HttpContext http, CancellationToken ct)
    {
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        var d = await db.ClientDeletions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return OperatorAuth.Problem(DeletionNotFound, StatusCodes.Status404NotFound);
        if (d.IrelandPurgedAt is not null) return OperatorAuth.Problem(AlreadyPurged);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var now = DateTimeOffset.UtcNow;
        var marked = await db.InTransactionAsync(async tk =>
        {
            db.ChangeTracker.Clear();
            if (await db.ClientDeletions.Where(x => x.Id == id && x.IrelandPurgedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.IrelandPurgedAt, now).SetProperty(x => x.IrelandPurgedBy, me.FullName), tk) == 0)
                return false; // marked by someone else a moment ago
            OperatorLog.Add(db, me.FullName, me.Id, "IrelandPurged", d.ClientId, d.ClientName, new { deletionId = id });
            await db.SaveChangesAsync(tk);
            return true;
        }, ct);
        return marked ? Results.Ok(new { ok = true }) : OperatorAuth.Problem(AlreadyPurged);
    }
}
