using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Imports;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The console's routes for a client's live 4CSQL link (0.45.0), under <c>/api/operator/clients/{id}/data-import/link</c>: what the section shows,
/// saving the details, using another client's link (a practice copy), and removing it. Any operator reads; only Owners change anything. The
/// details go straight to <see cref="ILegacyLinkSecrets"/>: no table, log line, operator-log entry or answer ever holds the server, login or
/// password, and a refusal never repeats what was sent.
/// </summary>
public static class LegacyLinkEndpoints
{
    private const int DefaultPort = 1433;
    private const int MaxServer = 253;
    private const int MaxName = 128;

    /// <param name="imports">The client's data-import group (<see cref="LegacyImportEndpoints.MapLegacyImportEndpoints"/>).</param>
    public static void MapLegacyLinkEndpoints(this RouteGroupBuilder imports)
    {
        imports.MapGet("/link", ShowAsync);
        imports.MapPut("/link", SaveAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        imports.MapPut("/link/shared", ShareAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
        imports.MapDelete("/link", RemoveAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
    }

    private sealed record SaveRequest(string? Server, int? Port, string? Database, string? Login, string? Password);
    private sealed record ShareRequest(Guid? FromClientId);

    /// <summary>The newest test of the link as the section shows it; <c>facts</c> (the report the machine wrote) only for an Owner.</summary>
    private sealed record TestView(Guid Id, LegacyJobStatus Status, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt, string? Error,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Facts = null);

    private static bool IsOwner(HttpContext http) => http.User.HasClaim(OperatorAuth.RoleClaim, nameof(OperatorRole.Owner));

    /// <summary>A text field of the details: trimmed, 1 to <paramref name="max"/> characters, no control characters; null when it isn't.</summary>
    private static string? Field(string? value, int max) =>
        value?.Trim() is { Length: > 0 } v && v.Length <= max && !v.Any(char.IsControl) ? v : null;

    /// <summary>The details as sent, checked (each refusal a fixed text that repeats nothing); the port is 1433 when it isn't sent.</summary>
    private static (LegacyLinkDetails? Details, string? Problem) Check(SaveRequest req)
    {
        if (Field(req.Server, MaxServer) is not { } server) return (null, LegacyImportTexts.EnterServer);
        var port = req.Port ?? DefaultPort;
        if (port is < 1 or > 65535) return (null, LegacyImportTexts.EnterPort);
        if (Field(req.Database, MaxName) is not { } database) return (null, LegacyImportTexts.EnterDatabase);
        if (Field(req.Login, MaxName) is not { } login) return (null, LegacyImportTexts.EnterLogin);
        if (string.IsNullOrEmpty(req.Password) || req.Password.Length > MaxName) return (null, LegacyImportTexts.EnterPassword);
        return (new LegacyLinkDetails(server, port, database, login, req.Password), null);
    }

    /// <summary>
    /// Where the details point, as a keyed hash (R35): lowercase hex HMAC-SHA-256, keyed with <see cref="SecurityKeys.LinkTargetKey"/>, of the
    /// trimmed, lowercased server, the port and the trimmed, lowercased database. The login and password are not part of it. Kept on the row
    /// only to compare; never shown, logged or sent anywhere.
    /// </summary>
    internal static string TargetHash(byte[] key, LegacyLinkDetails details) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(string.Join('|',
            details.Server.Trim().ToLowerInvariant(), details.Port.ToString(CultureInfo.InvariantCulture), details.Database.Trim().ToLowerInvariant()))));

    // ---------------- Reading ----------------

    /// <summary>
    /// What the section shows of the client's link: whether one is saved, when and by whom, whose it uses (a practice copy), the newest test of it
    /// (with its facts for an Owner only) and when it was last used by a check, import or sync that ended. Never any of the details.
    /// </summary>
    internal static async Task<object> LinkViewAsync(CmmsDbContext db, LegacyLink? link, bool owner, CancellationToken ct)
    {
        if (link is null) return new { Saved = false, SavedAt = (DateTimeOffset?)null, SavedBy = (string?)null, SharedFrom = (object?)null, LastTest = (TestView?)null, LastUsedAt = (DateTimeOffset?)null };
        object? sharedFrom = link.SharedFromTenantId is { } from
            ? await db.Tenants.AsNoTracking().Where(t => t.Id == from).Select(t => new { t.Id, t.Name }).FirstOrDefaultAsync(ct)
            : null;
        var test = await db.LegacyImportJobs.AsNoTracking().Where(j => j.LinkId == link.Id && j.Kind == LegacyJobKind.TestLink)
            .OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id).FirstOrDefaultAsync(ct);
        var lastUsed = await db.LegacyImportJobs.AsNoTracking()
            .Where(j => j.LinkId == link.Id && j.Kind != LegacyJobKind.TestLink && j.FinishedAt != null).MaxAsync(j => j.FinishedAt, ct);
        return new
        {
            Saved = true, SavedAt = (DateTimeOffset?)link.SavedAt, SavedBy = (string?)link.SavedBy, SharedFrom = sharedFrom,
            LastTest = test is null ? null : new TestView(test.Id, test.Status, test.CreatedAt, test.FinishedAt, test.Error, owner ? FactsOf(test.ReportJson) : null),
            LastUsedAt = lastUsed,
        };
    }

    /// <summary>A test's report as the machine wrote it; null when there is none or it isn't JSON.</summary>
    internal static JsonElement? FactsOf(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { using var doc = JsonDocument.Parse(json); return doc.RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    private static async Task<IResult> ShowAsync(Guid id, HttpContext http, CancellationToken ct)
    {
        await using var db = LegacyImportEndpoints.ClientDb(http.RequestServices, id);
        if (!await ConsoleClientEndpoints.Clients(db).AsNoTracking().AnyAsync(x => x.Id == id, ct)) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        var link = await db.LegacyLinks.AsNoTracking().FirstOrDefaultAsync(ct);
        return Results.Ok(await LinkViewAsync(db, link, IsOwner(http), ct));
    }

    // ---------------- Changing ----------------

    /// <summary>
    /// Saves the client's own link (an Owner; <c>{ server, port, database, login, password }</c>, port 1433 when it isn't sent): the details go to
    /// the secrets store, the row keeps the secret's name, who saved it and when (a new save asks for a new check). A client that used another's
    /// link now has its own. While shadow sync is on (R35) the link takes a new login or password but not another server, port or database:
    /// that save is refused before anything is written or logged. Logs <c>LegacyLinkSaved</c> the first time and <c>LegacyLinkChanged</c>
    /// after, with no details.
    /// </summary>
    private static async Task<IResult> SaveAsync(Guid id, SaveRequest req, HttpContext http, CancellationToken ct)
    {
        var (details, problem) = Check(req);
        if (details is null) return OperatorAuth.Problem(problem!);
        var sp = http.RequestServices;
        var secrets = sp.GetRequiredService<ILegacyLinkSecrets>();
        await using var db = LegacyImportEndpoints.ClientDb(sp, id);
        var t = await ConsoleClientEndpoints.Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var link = await db.LegacyLinks.FirstOrDefaultAsync(ct);
        var target = TargetHash(sp.GetRequiredService<SecurityKeys>().LinkTargetKey, details);
        // R35: shadow sync copies from the database the link points at, so during it the target stays; a row saved before the target was kept
        // (no hash) can't be compared and is taken.
        if (t.ShadowSince is not null && link?.TargetHash is { } saved && !string.Equals(saved, target, StringComparison.Ordinal))
            return OperatorAuth.Problem(LegacyImportTexts.ShadowSameTarget);

        var name = await secrets.SaveAsync(id, details, ct);
        if (link is null)
        {
            link = new LegacyLink { TenantId = id, SecretName = name, TargetHash = target, SavedAt = DateTimeOffset.UtcNow, SavedBy = me.FullName, SavedById = me.Id };
            db.LegacyLinks.Add(link);
        }
        else
        {
            link.SecretName = name;
            link.TargetHash = target;
            link.SharedFromTenantId = null;
            link.SavedAt = DateTimeOffset.UtcNow;
            link.SavedBy = me.FullName;
            link.SavedById = me.Id;
        }
        var first = db.Entry(link).State == EntityState.Added;
        OperatorLog.Add(db, me.FullName, me.Id, first ? "LegacyLinkSaved" : "LegacyLinkChanged", id, t.Name);
        try
        {
            if (!await ConsoleClientEndpoints.SavedAsync(db, id, ct))
            {
                // The client is being deleted. Its worker may already have deleted the secret before this save wrote it again, so the secret
                // just written is deleted whatever the row said before (the worker's own delete is idempotent).
                await secrets.DeleteAsync(name, ct);
                return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
            }
        }
        catch (DbUpdateException e) when (Unique.Violated(e))
        {
            return OperatorAuth.Problem(LegacyImportTexts.LinkChangedMeanwhile, StatusCodes.Status409Conflict);
        }
        return Results.NoContent();
    }

    /// <summary>
    /// Makes a practice copy use another client's link (an Owner; <c>{ fromClientId }</c>, D4): only a practice client can, and only of a client
    /// that has a link of its own. The row copies that link's secret name (and keeps no target hash: the source's row has it); no second secret is
    /// made. A link of its own that the copy had goes, with its secret (and any copy that shared it). Refused while the client's shadow sync is on.
    /// Logs <c>LegacyLinkShared</c>.
    /// </summary>
    private static async Task<IResult> ShareAsync(Guid id, ShareRequest req, HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        var secrets = sp.GetRequiredService<ILegacyLinkSecrets>();
        await using var db = LegacyImportEndpoints.ClientDb(sp, id);
        var t = await ConsoleClientEndpoints.Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        if (t.ShadowSince is not null) return OperatorAuth.Problem(LegacyImportTexts.StopShadowFirst); // its link must not move under the sync
        if (!t.Practice) return OperatorAuth.Problem(LegacyImportTexts.NeedsPractice);
        if (req.FromClientId is not { } from || from == id) return OperatorAuth.Problem(LegacyImportTexts.LinkFromSelf);
        // The source: a client that is not being deleted and has a link of its own.
        var source = await ConsoleClientEndpoints.Clients(db).AsNoTracking().Where(x => x.Id == from)
            .Join(db.LegacyLinks.IgnoreQueryFilters().AsNoTracking().Where(l => l.SharedFromTenantId == null), x => x.Id, l => l.TenantId,
                (x, l) => new { x.Id, x.Name, l.SecretName }).FirstOrDefaultAsync(ct);
        if (source is null) return OperatorAuth.Problem(LegacyImportTexts.NoOwnLink);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var link = await db.LegacyLinks.FirstOrDefaultAsync(ct);

        var removed = new List<(Guid Id, string Name)>();
        if (link is { SharedFromTenantId: null }) removed = await LegacyLinkRemoval.RemoveOwnedAsync(db, secrets, id, link.SecretName, ct); // its own goes first
        if (link is null)
        {
            link = new LegacyLink { TenantId = id, SecretName = source.SecretName, SharedFromTenantId = source.Id, SavedAt = DateTimeOffset.UtcNow, SavedBy = me.FullName, SavedById = me.Id };
            db.LegacyLinks.Add(link);
        }
        else
        {
            link.SecretName = source.SecretName;
            link.TargetHash = null;
            link.SharedFromTenantId = source.Id;
            link.SavedAt = DateTimeOffset.UtcNow;
            link.SavedBy = me.FullName;
            link.SavedById = me.Id;
        }
        OperatorLog.Add(db, me.FullName, me.Id, "LegacyLinkShared", id, t.Name, new { fromClientId = source.Id, fromClientName = source.Name });
        foreach (var (sharerId, sharerName) in removed)
            OperatorLog.Add(db, me.FullName, me.Id, "LegacyLinkRemoved", sharerId, sharerName, new { because = "the link it used was replaced", ownerId = id, ownerName = t.Name });
        try
        {
            if (!await ConsoleClientEndpoints.SavedAsync(db, id, ct)) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        }
        catch (DbUpdateException e) when (Unique.Violated(e))
        {
            return OperatorAuth.Problem(LegacyImportTexts.LinkChangedMeanwhile, StatusCodes.Status409Conflict);
        }
        return Results.NoContent();
    }

    /// <summary>
    /// Removes the client's link (an Owner), D4: a link that owns its secret deletes the secret and every row that shared it (each logged for its own
    /// client); one that only shares leaves the secret. Refused (400) while shadow sync is on for the client, or for a client that shares its secret.
    /// Logs <c>LegacyLinkRemoved</c>.
    /// </summary>
    private static async Task<IResult> RemoveAsync(Guid id, HttpContext http, CancellationToken ct)
    {
        var sp = http.RequestServices;
        var secrets = sp.GetRequiredService<ILegacyLinkSecrets>();
        await using var db = LegacyImportEndpoints.ClientDb(sp, id);
        var t = await ConsoleClientEndpoints.Clients(db).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        var link = await db.LegacyLinks.FirstOrDefaultAsync(ct);
        if (link is null) return OperatorAuth.Problem(LegacyImportTexts.NoLink, StatusCodes.Status404NotFound);
        if (t.ShadowSince is not null) return OperatorAuth.Problem(LegacyImportTexts.StopShadowFirst);
        if (link.SharedFromTenantId is null)
        {
            // Two queries, so the lift on the links (rows of other organizations) never reaches the clients' own query.
            var sharerIds = await db.LegacyLinks.IgnoreQueryFilters().AsNoTracking().Where(l => l.SharedFromTenantId == id).Select(l => l.TenantId).ToListAsync(ct);
            if (sharerIds.Count > 0 && await db.Tenants.AsNoTracking().AnyAsync(x => sharerIds.Contains(x.Id) && x.ShadowSince != null, ct))
                return OperatorAuth.Problem(LegacyImportTexts.StopShadowFirst);
        }
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);

        var sharers = new List<(Guid Id, string Name)>();
        if (link.SharedFromTenantId is null) sharers = await LegacyLinkRemoval.RemoveOwnedAsync(db, secrets, id, link.SecretName, ct);
        db.LegacyLinks.Remove(link);
        OperatorLog.Add(db, me.FullName, me.Id, "LegacyLinkRemoved", id, t.Name, sharers.Count == 0 ? null : new { alsoRemovedFor = sharers.Select(s => s.Name).ToList() });
        foreach (var (sharerId, sharerName) in sharers)
            OperatorLog.Add(db, me.FullName, me.Id, "LegacyLinkRemoved", sharerId, sharerName, new { because = "the link it used was removed", ownerId = id, ownerName = t.Name });
        if (!await ConsoleClientEndpoints.SavedAsync(db, id, ct)) return OperatorAuth.Problem(ConsoleClientEndpoints.ClientNotFound, StatusCodes.Status404NotFound);
        return Results.NoContent();
    }
}
