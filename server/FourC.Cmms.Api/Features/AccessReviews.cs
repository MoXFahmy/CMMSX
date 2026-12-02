using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Quarterly access reviews (0.30.0, spec §7.2): an administrator who may manage users and sees every site goes through every person and service
/// account, marks each Keep, Changed or Deactivate (done at once), and signs off. The signed review keeps a frozen snapshot of the rows with a
/// SHA-256 fingerprint and a random verification code that the public verify page (<see cref="TrustEndpoints"/>) confirms. The next review falls due
/// three months after the last sign-off, in the organization's own date (R58): <see cref="DueOn"/> is the one place that works it out, for the
/// overview's due date and overdue flag and for the reminder alike.
/// </summary>
public static class AccessReviews
{
    public const string AlreadySigned = "This review is already signed off.";
    public const string NotSigned = "Sign off this review first.";
    public const string OneLeft = "1 more person needs a decision before you can sign off.";
    public const string ManyLeft = "{0} more people need a decision before you can sign off.";
    public const string DecisionChoice = "Choose Keep, Changed or Deactivate.";
    public const string DeactivatedHere = "This person was deactivated in this review. To bring them back, make them active again on the Users page.";
    public const string NoteLabel = "Note";
    public const string Unreadable = "This review's saved data can't be read, so nothing was changed. Contact CWorks.";
    public const string EventKey = "access.review.due";

    public sealed record DecisionInput(string? Decision, string? Note);

    /// <summary>A review as the screens and the API show it. <see cref="Rows"/> is left out of the list.</summary>
    public sealed record ReviewView(Guid Id, DateTimeOffset StartedAt, string StartedByName, bool SignedOff, DateTimeOffset? SignedOffAt, string? SignedOffByName,
        int PeopleCount, int Total, int Decided, string? Fingerprint, string? VerificationCode, string? RewrittenByAnonymisingOn,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<ReviewRow>? Rows = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<ReviewVisit>? SupportVisits = null);

    // ---------------- Due date (R58) ----------------

    /// <summary>The day the next review falls due: <see cref="SecurityOverview.ReviewMonths"/> months after the day of the last sign-off, as that day was in the organization's time zone.</summary>
    public static DateOnly DueOn(DateTimeOffset lastSignedOffAt, string? timeZone) => Sla.LocalDay(lastSignedOffAt, Sla.Zone(timeZone)).AddMonths(SecurityOverview.ReviewMonths);

    // ---------------- Endpoints ----------------

    public static void MapAccessReviewEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/settings/security/access-reviews").WithTags("Settings").RequirePermission(Permissions.UsersManage);
        g.MapGet("/", ListAsync);
        g.MapPost("/", StartAsync);
        g.MapGet("/{id:guid}", GetAsync);
        g.MapPut("/{id:guid}/rows/{personId:guid}", DecideAsync);
        g.MapPost("/{id:guid}/sign-off", SignOffAsync);
        g.MapGet("/{id:guid}/json", DownloadAsync);
    }

    private static ReviewView View(AccessReview r, AccessReviewRows.Stored stored, List<ReviewRow>? rows = null, List<ReviewVisit>? visits = null) => new(
        r.Id, r.StartedAt, r.StartedByName, r.SignedOffAt is not null, r.SignedOffAt, r.SignedOffByName,
        r.SignedOffAt is not null ? r.PeopleCount : stored.Rows.Count, stored.Rows.Count, stored.Rows.Count(x => x.Decision is not null),
        r.Fingerprint, r.VerificationCode, stored.RewrittenByAnonymisingOn, rows, visits);

    /// <summary>The review's rows, or null when they can't be read; then only the review's and organization's ids are logged, never any content.</summary>
    private static AccessReviewRows.Stored? ReadOrLog(ILoggerFactory logs, AccessReview r)
    {
        if (AccessReviewRows.TryRead(r.Rows) is { } stored) return stored;
        LogUnreadable(logs.CreateLogger(nameof(AccessReviews)), r);
        return null;
    }

    private static void LogUnreadable(ILogger log, AccessReview r) => log.LogWarning("Access review rows can't be read: review {ReviewId} of {TenantId}", r.Id, r.TenantId);

    private static IResult NotFound() => Results.Problem(title: Translator.T("Not found."), statusCode: StatusCodes.Status404NotFound);

    private static IResult Refusal(string text) => Results.Problem(title: Translator.T(text), statusCode: StatusCodes.Status400BadRequest);

    /// <summary>An open review shows the people as they are now with the decisions made so far; a signed one shows what was signed.</summary>
    private static async Task<ReviewView> PresentAsync(CmmsDbContext db, PermissionService perms, AccessReview r, CancellationToken ct)
    {
        var stored = AccessReviewRows.Read(r.Rows);
        if (r.SignedOffAt is not null) return View(r, stored, stored.Rows, SignedVisits(r));
        var rows = AccessReviewRows.Merge(await AccessReviewRows.BuildAsync(db, perms, ct), stored.Rows);
        return View(r, stored with { Rows = rows }, rows, await VisitsAsync(db, r, DateTimeOffset.UtcNow, ct));
    }

    /// <summary>
    /// The CWorks support visits of the review's period (0.30.1): from the previous signed-off review's sign-off (else 90 days before this review
    /// began) to <paramref name="to"/> (now, or the sign-off).
    /// </summary>
    private static async Task<List<ReviewVisit>> VisitsAsync(CmmsDbContext db, AccessReview r, DateTimeOffset to, CancellationToken ct)
    {
        var before = await db.AccessReviews.AsNoTracking().Where(x => x.Id != r.Id && x.SignedOffAt != null && x.SignedOffAt < to).MaxAsync(x => x.SignedOffAt, ct);
        return await SupportNotice.ReviewVisitsAsync(db, before ?? r.StartedAt.AddDays(-SupportNotice.FirstReviewDays), to, ct);
    }

    /// <summary>What was signed: the visits frozen in the snapshot (none for a review signed before 0.30.1 or whose snapshot can't be read).</summary>
    private static List<ReviewVisit> SignedVisits(AccessReview r)
    {
        try
        {
            if (r.Snapshot is null || JsonNode.Parse(r.Snapshot) is not JsonObject root || root["supportVisits"] is not JsonArray visits) return [];
            return visits.Deserialize<List<ReviewVisit>>(AccessReviewRows.Json) ?? [];
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException) { return []; }
    }

    private static async Task<IResult> ListAsync(HttpContext http, CmmsDbContext db, CancellationToken ct)
    {
        if (SecurityOverview.Limited(http)) return SecurityOverview.Refused();
        var all = await db.AccessReviews.AsNoTracking().OrderByDescending(r => r.StartedAt).ToListAsync(ct);
        return Results.Ok(all.Select(r => View(r, AccessReviewRows.TryRead(r.Rows) ?? new AccessReviewRows.Stored([], null))));
    }

    private static async Task<IResult> GetAsync(Guid id, HttpContext http, CmmsDbContext db, PermissionService perms, ILoggerFactory logs, CancellationToken ct)
    {
        if (SecurityOverview.Limited(http)) return SecurityOverview.Refused();
        var review = await db.AccessReviews.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (review is null) return NotFound();
        return ReadOrLog(logs, review) is null ? Refusal(Unreadable) : Results.Ok(await PresentAsync(db, perms, review, ct));
    }

    /// <summary>
    /// Runs <paramref name="work"/> with the organization's row held, so two requests on the same review (a second start, two decisions, a
    /// decision and the sign-off) wait for each other instead of overwriting one another.
    /// </summary>
    private static Task<T> LockedAsync<T>(CmmsDbContext db, Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        var tenantId = db.CurrentTenantId ?? throw new InvalidOperationException("No organization in context.");
        return db.InTransactionAsync(async tk =>
        {
            db.ChangeTracker.Clear(); // a retry starts again from what is saved
            await db.Database.SqlQuery<Guid>($"SELECT [Id] AS [Value] FROM [Tenants] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {tenantId}").ToListAsync(tk);
            return await work(tk);
        }, ct);
    }

    /// <summary>Starts a review of everyone now, or returns the one already open (so there is one at a time).</summary>
    private static async Task<IResult> StartAsync(HttpContext http, CmmsDbContext db, PermissionService perms, ITenantContext ctx, ILoggerFactory logs, CancellationToken ct)
    {
        if (SecurityOverview.Limited(http)) return SecurityOverview.Refused();
        var tenantId = db.CurrentTenantId!.Value;
        var (review, created) = await LockedAsync<(AccessReview, bool)>(db, async tk =>
        {
            if (await db.AccessReviews.Where(r => r.SignedOffAt == null).OrderByDescending(r => r.StartedAt).FirstOrDefaultAsync(tk) is { } open) return (open, false);
            var rows = await AccessReviewRows.BuildAsync(db, perms, tk);
            var started = new AccessReview
            {
                TenantId = tenantId, StartedAt = DateTimeOffset.UtcNow, StartedById = ctx.UserId ?? Guid.Empty, StartedByName = ctx.UserName ?? "",
                Rows = AccessReviewRows.Write(new AccessReviewRows.Stored(rows, null)), PeopleCount = rows.Count,
            };
            db.AccessReviews.Add(started);
            AuditLog.Event(db, "AccessReview", started.Id, "AccessReviewStarted", new { people = rows.Count });
            await db.SaveChangesAsync(tk);
            return (started, true);
        }, ct);
        if (ReadOrLog(logs, review) is null) return Refusal(Unreadable);
        var view = await PresentAsync(db, perms, review, ct);
        return created ? Results.Created($"/api/settings/security/access-reviews/{review.Id}", view) : Results.Ok(view);
    }

    private static async Task<IResult> DecideAsync(Guid id, Guid personId, DecisionInput input, HttpContext http, CmmsDbContext db, PermissionService perms,
        ITenantContext ctx, IMemoryCache cache, ILoggerFactory logs, CancellationToken ct)
    {
        if (SecurityOverview.Limited(http)) return SecurityOverview.Refused();
        var decision = input.Decision?.Trim().ToLowerInvariant();
        var note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        var v = new Validator()
            .When(decision is not (AccessReviewRows.Keep or AccessReviewRows.Changed or "deactivate"), "decision", DecisionChoice)
            .MaxLength("note", note, NoteLabel, 500)
            .When(decision == "deactivate" && personId == ctx.UserId, "decision", "You cannot deactivate your own account.");
        if (!v.IsValid) return v.Problem();

        return await LockedAsync<IResult>(db, async tk =>
        {
            var review = await db.AccessReviews.FirstOrDefaultAsync(r => r.Id == id, tk);
            if (review is null) return NotFound();
            if (review.SignedOffAt is not null) return Refusal(AlreadySigned);
            if (ReadOrLog(logs, review) is not { } stored) return Refusal(Unreadable); // never saved over
            var rows = AccessReviewRows.Merge(await AccessReviewRows.BuildAsync(db, perms, tk), stored.Rows);
            if (rows.FirstOrDefault(r => r.PersonId == personId) is not { } row) return NotFound();
            if (row.Decision == AccessReviewRows.Deactivated) return Refusal(DeactivatedHere);

            var name = decision == "deactivate" ? AccessReviewRows.Deactivated : decision!;
            if (decision == "deactivate")
            {
                var user = await db.Users.FirstOrDefaultAsync(u => u.Id == personId && u.TenantId == db.CurrentTenantId, tk);
                if (user is null) return NotFound();
                await AdminEndpoints.DeactivateAsync(db, user, tk);
                // Their open sign-ins end now, not when the security stamp is next checked (as when an administrator signs a person out everywhere).
                await Sessions.RevokeAsync(db, cache, db.UserSessions.Where(s => s.UserId == user.Id), tk);
                AuditLog.Event(db, "AppUser", user.Id, "AccessReviewDeactivated", new { review = id });
            }
            rows[rows.IndexOf(row)] = row with { Decision = name, Note = note };
            review.Rows = AccessReviewRows.Write(stored with { Rows = rows });
            AuditLog.Event(db, "AccessReview", id, "AccessReviewRowDecided", new { person = row.Name, decision = name });
            await db.SaveChangesAsync(tk);
            if (decision == "deactivate")
            {
                PermissionService.Invalidate(review.TenantId);
                AccessService.Invalidate(personId);
            }
            return Results.Ok(View(review, stored with { Rows = rows }, rows));
        }, ct);
    }

    private static async Task<IResult> SignOffAsync(Guid id, HttpContext http, CmmsDbContext db, PermissionService perms, ITenantContext ctx, ILoggerFactory logs, CancellationToken ct)
    {
        if (SecurityOverview.Limited(http)) return SecurityOverview.Refused();
        return await LockedAsync<IResult>(db, async tk =>
        {
            var review = await db.AccessReviews.FirstOrDefaultAsync(r => r.Id == id, tk);
            if (review is null) return NotFound();
            if (review.SignedOffAt is not null) return Refusal(AlreadySigned);
            if (ReadOrLog(logs, review) is not { } stored) return Refusal(Unreadable); // never saved over
            var rows = AccessReviewRows.Merge(await AccessReviewRows.BuildAsync(db, perms, tk), stored.Rows);
            var left = rows.Count(r => r.Decision is null);
            if (left > 0) return Refusal(left == 1 ? OneLeft : string.Format(CultureInfo.InvariantCulture, ManyLeft, left));

            var now = DateTimeOffset.UtcNow;
            var organization = await db.Tenants.AsNoTracking().Where(t => t.Id == review.TenantId).Select(t => t.Name).FirstAsync(tk);
            var reviewer = ctx.UserName ?? "";
            var visits = await VisitsAsync(db, review, now, tk);
            var (snapshot, fingerprint) = AccessReviewRows.Sign(new ReviewSnapshot(organization, reviewer, review.StartedAt, now, AppRelease.Number, rows, visits));
            review.SignedOffAt = now;
            review.SignedOffById = ctx.UserId;
            review.SignedOffByName = reviewer;
            review.Snapshot = snapshot;
            review.Fingerprint = fingerprint;
            review.VerificationCode = VerificationCodes.New();
            review.PeopleCount = rows.Count;
            review.Rows = AccessReviewRows.Write(new AccessReviewRows.Stored(AccessReviewRows.Ordered(rows), null));
            AuditLog.Event(db, "AccessReview", id, "AccessReviewSignedOff", new { people = rows.Count });
            await db.SaveChangesAsync(tk);
            return Results.Ok(View(review, AccessReviewRows.Read(review.Rows), AccessReviewRows.Read(review.Rows).Rows, visits));
        }, ct);
    }

    /// <summary>
    /// The signed review as a file: <c>{ "snapshot": …, "fingerprint": "…", "verificationCode": "…" }</c>, the snapshot written exactly as signed (so
    /// its text can be hashed and compared with the fingerprint). After a person in it was anonymised the snapshot has their name rewritten, so it no
    /// longer hashes to the fingerprint; the file then says so with <c>rewrittenByAnonymisingOn</c> (R11).
    /// </summary>
    private static async Task<IResult> DownloadAsync(Guid id, HttpContext http, CmmsDbContext db, CancellationToken ct)
    {
        if (SecurityOverview.Limited(http)) return SecurityOverview.Refused();
        var review = await db.AccessReviews.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (review is null) return NotFound();
        if (review.SignedOffAt is null || review.Snapshot is null) return Refusal(NotSigned);
        var rewritten = AccessReviewRows.TryRead(review.Rows)?.RewrittenByAnonymisingOn;
        // The organization's time zone rides beside the signed snapshot (outside what the fingerprint covers), so the printed page shows the same days as the verify page (R70).
        var zone = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == db.CurrentTenantId, ct)).Settings.TimeZone;
        var json = new StringBuilder().Append("{\"snapshot\":").Append(review.Snapshot)
            .Append(",\"fingerprint\":\"").Append(review.Fingerprint).Append("\",\"verificationCode\":\"").Append(review.VerificationCode).Append('"')
            .Append(",\"timeZone\":").Append(System.Text.Json.JsonSerializer.Serialize(zone ?? "UTC"));
        if (rewritten is not null) json.Append(",\"rewrittenByAnonymisingOn\":\"").Append(rewritten).Append('"');
        json.Append('}');
        http.Response.Headers.CacheControl = "no-store";
        return Results.File(Encoding.UTF8.GetBytes(json.ToString()), "application/json", $"access-review-{review.SignedOffAt:yyyy-MM-dd}.json");
    }

    // ---------------- Reminders ----------------

    /// <summary>
    /// The daily reminder: for each organization with a signed-off review whose due date (<see cref="DueOn"/>) is today or past and which has
    /// not been reminded for that due date, one system e-mail <c>access.review.due</c> to the active people who hold <c>settings.manage</c>, and the
    /// date is remembered (<see cref="SecuritySettings.AccessReviewReminderSentFor"/>) in the same save, so a failure sends nothing and tries again. An
    /// organization that never signed a review hears nothing (D1). Does nothing while e-mail isn't set up (the reminder stays due). A failure in one
    /// organization is logged by its id and the exception's type only.
    /// </summary>
    public static async Task RemindAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)
    {
        var options = sp.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var outbox = sp.GetRequiredService<EmailOutbox>();
        if (!outbox.Available) return;
        List<Guid> ids;
        await using (var root = new CmmsDbContext(options, new FixedTenantContext(null)))
            ids = await root.AccessReviews.IgnoreQueryFilters().AsNoTracking().Where(r => r.SignedOffAt != null).Select(r => r.TenantId).Distinct().ToListAsync(ct);
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(AccessReviews));
        foreach (var id in ids)
        {
            try { await RemindAsync(options, outbox, id, now, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError("Access review reminder failed for {TenantId} ({Error})", id, ex.GetType().Name);
            }
        }
    }

    private static async Task RemindAsync(DbContextOptions<CmmsDbContext> options, EmailOutbox outbox, Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId, source: "Job"));
        // The marker is saved with the organization's whole settings, so they are read with the organization's row held: an administrator's change
        // saved meanwhile is read first and kept, never written back over with what was read before it (D5).
        await LockedAsync(db, async tk =>
        {
            var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, tk);
            // An organization that is switched off, suspended, still waiting for its sign-up e-mail check or being deleted hears nothing.
            if (tenant is null || !tenant.IsActive || tenant.State >= SubscriptionState.Suspended || tenant.SignUpPendingSince is not null
                || await db.ClientDeletions.AnyAsync(d => d.ClientId == tenantId, tk)) return false;
            if (await db.AccessReviews.Where(r => r.SignedOffAt != null).MaxAsync(r => r.SignedOffAt, tk) is not { } last) return false;
            var zone = tenant.Settings.TimeZone;
            var due = DueOn(last, zone);
            if (OrganizationTime.Today(now, zone) < due || tenant.Settings.Security.AccessReviewReminderSentFor is { } sent && sent >= due) return false;

            var recipients = await EmailOutbox.UsersAsync(db, await EmailOutbox.UserIdsWithAnyPermissionAsync(db, [Permissions.SettingsManage], tk), tk);
            await outbox.AccessReviewDueAsync(db, tenant, recipients, due, tk);
            var settings = tenant.Settings;
            settings.Security.AccessReviewReminderSentFor = due;
            tenant.Settings = settings;
            db.Entry(tenant).Property(t => t.Settings).IsModified = true;
            await db.SaveChangesAsync(tk);
            return true;
        }, ct);
    }

    // ---------------- Anonymising (R11) ----------------

    /// <summary>
    /// Rewrites a person's name and e-mail address in the organization's access reviews: the starter's and signer's names kept beside each review,
    /// and the names and addresses inside the working rows and the signed snapshots. The stored fingerprint and verification code are never touched,
    /// so the verify page still says what was signed; a review that was rewritten says so with the date (<c>rewrittenByAnonymisingOn</c> in the rows,
    /// shown beside the download). Returns how many reviews change; with <paramref name="apply"/> false nothing is changed. Names are matched as text
    /// only when no one else has the same name (<paramref name="names"/> is empty then), the person's own rows by their id.
    /// </summary>
    internal static async Task<int> AnonymiseAsync(CmmsDbContext db, Guid tenantId, Guid? userId, IReadOnlyCollection<string> names, IReadOnlyCollection<string> emails,
        string placeholder, DateOnly today, bool apply, ILogger log, CancellationToken ct)
    {
        var reviews = await (apply ? db.AccessReviews : db.AccessReviews.AsNoTracking()).Where(r => r.TenantId == tenantId).ToListAsync(ct);
        var changed = 0;
        foreach (var r in reviews)
        {
            // The columns beside the review (StartedByName, SignedOffByName) are rewritten by the generic name pass before this runs; here they only
            // decide whether the review is marked as rewritten. Everything inside is matched by the person's id: rows by personId, the snapshot's
            // reviewer by SignedOffById, so a shared or changed name never leaves them behind.
            var touched = userId is { } uid && (r.StartedById == uid || r.SignedOffById == uid);
            var signer = userId is { } sid && r.SignedOffById == sid;

            AccessReviewRows.Stored? stored = null;
            try { stored = AccessReviewRows.Read(r.Rows); }
            catch (UnreadableReviewException) { LogUnreadable(log, r); } // never overwritten: its rows stay as they are
            var rowsChanged = false;
            string? rewrittenRows = null;
            if (stored is not null)
            {
                var rows = stored.Rows.Select(x => x.PersonId == userId ? x with { Name = placeholder, Email = x.Email is null ? null : AuditScope.Masked } : x).ToList();
                rewrittenRows = AnonymiseEndpoints.Rewrite(AccessReviewRows.Write(stored with { Rows = rows }), own: false, names, emails, placeholder);
                rowsChanged = rewrittenRows != AccessReviewRows.Write(stored);
            }
            var snapshot = r.Snapshot is null ? null : AnonymiseEndpoints.Rewrite(SnapshotWithIds(r.Snapshot, userId, signer, placeholder), own: false, names, emails, placeholder);
            var snapshotChanged = snapshot is not null && !JsonNode.DeepEquals(JsonNode.Parse(r.Snapshot!), JsonNode.Parse(snapshot));
            if (!touched && !rowsChanged && !snapshotChanged) continue;
            changed++;
            if (!apply) continue;
            // Even when only the names beside the review changed, the file says it was rewritten.
            if (rewrittenRows is not null)
                r.Rows = AccessReviewRows.Write(AccessReviewRows.Read(rewrittenRows) with { RewrittenByAnonymisingOn = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
            if (snapshot is not null) r.Snapshot = snapshot;
        }
        return changed;
    }

    /// <summary>The snapshot keeps each row's id, and the reviewer is the one who signed (by id): the person's own row has its name and address replaced by id, whatever else they were known by.</summary>
    private static string SnapshotWithIds(string snapshot, Guid? userId, bool signer, string placeholder)
    {
        if (userId is not { } uid) return snapshot;
        try
        {
            if (JsonNode.Parse(snapshot) is not JsonObject root || root["rows"] is not JsonArray rows) return snapshot;
            if (signer && root["reviewer"] is not null) root["reviewer"] = placeholder;
            foreach (var row in rows.OfType<JsonObject>())
            {
                if (row["personId"]?.GetValue<string>() != uid.ToString()) continue;
                row["name"] = placeholder;
                if (row["email"] is not null) row["email"] = AuditScope.Masked;
            }
            return root.ToJsonString();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException) { return snapshot; }
    }
}
