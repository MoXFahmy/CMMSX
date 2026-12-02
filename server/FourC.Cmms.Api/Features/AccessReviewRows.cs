using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>An API key as an access review shows it: never its hash or the key itself.</summary>
public sealed record ReviewKey(string Prefix, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, DateTimeOffset? ExpiresAt, bool ReadOnly);

/// <summary>
/// One line of an access review (0.30.0): a person or service account as they were when the review was started or last looked at, and what the
/// reviewer decided. <c>Sites</c> and <c>Branches</c> are names; with <c>AllSites</c> true the person sees every site and <c>Sites</c> is empty.
/// </summary>
public sealed record ReviewRow(Guid PersonId, string Kind, string Name, string? Email, string Type, List<string> Roles, List<string> Sites, List<string> Branches,
    bool AllSites, List<string> TwoStep, DateTimeOffset? LastSignInAt, DateTimeOffset CreatedAt, List<ReviewKey> Keys, string? Decision, string? Note);

/// <summary>What is signed: the rows with who signed and when. Its JSON text is what the fingerprint covers.</summary>
public sealed record ReviewSnapshot(string Organization, string Reviewer, DateTimeOffset StartedAt, DateTimeOffset SignedOffAt, string CmxVersion, List<ReviewRow> Rows,
    List<FourC.Cmms.Api.Features.Support.ReviewVisit> SupportVisits);

/// <summary>A review's saved rows can't be read. Carries nothing from the data.</summary>
public sealed class UnreadableReviewException : Exception;

/// <summary>Building the rows of an access review, keeping the decisions through changes, and the signed snapshot's text and fingerprint.</summary>
public static class AccessReviewRows
{
    public const string Person = "person", ServiceAccount = "service-account";
    public const string Keep = "keep", Changed = "changed", Deactivated = "deactivated";

    /// <summary>The snapshot is written once, compactly, in this form: its exact text is what the fingerprint covers and what the download carries.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    /// <summary>
    /// What <see cref="AccessReview.Rows"/> holds: the working rows, and the date they were last rewritten by anonymising a person (R11), if ever.
    /// Reviews saved by earlier code held the bare array of rows; that reads as the same thing.
    /// </summary>
    public sealed record Stored(List<ReviewRow> Rows, string? RewrittenByAnonymisingOn);

    /// <summary>The stored rows. Unreadable data throws <see cref="UnreadableReviewException"/>: it is never treated as "no rows", which a later save would write over.</summary>
    public static Stored Read(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Array
                ? new Stored(doc.RootElement.Deserialize<List<ReviewRow>>(Json) ?? [], null)
                : doc.RootElement.Deserialize<Stored>(Json) ?? throw new UnreadableReviewException();
        }
        catch (JsonException) { throw new UnreadableReviewException(); }
    }

    /// <summary>The stored rows, or null when they can't be read (the caller refuses to change the review).</summary>
    public static Stored? TryRead(string json)
    {
        try { return Read(json); }
        catch (UnreadableReviewException) { return null; }
    }

    public static string Write(Stored stored) => JsonSerializer.Serialize(stored, Json);

    public static string DecisionName(AccessReviewDecision d) => d switch { AccessReviewDecision.Keep => Keep, AccessReviewDecision.Changed => Changed, _ => Deactivated };

    /// <summary>Everyone the organization has now: active people (invited ones too) and active service accounts, with what they can reach.</summary>
    public static async Task<List<ReviewRow>> BuildAsync(CmmsDbContext db, PermissionService perms, CancellationToken ct)
    {
        var tenantId = db.CurrentTenantId ?? throw new InvalidOperationException("No organization in context.");
        var users = await db.Users.AsNoTracking().Where(u => u.TenantId == tenantId && u.IsActive && u.AnonymisedAt == null && !u.IsSupportAccount)
            .Select(u => new { u.Id, u.FullName, u.Email, u.IsServiceAccount, u.CreatedAt, u.LastLoginAt, u.SiteIds, u.LocationIds, u.TwoStepEnabledAt, u.ProtectedTotpSecret, u.RecoveryCodeHashes })
            .ToListAsync(ct);
        var ids = users.Select(u => u.Id).ToList();
        var roleNames = await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var roleLinks = (await db.UserRoles.AsNoTracking().Where(ur => ids.Contains(ur.UserId)).Select(ur => new { ur.UserId, ur.RoleId }).ToListAsync(ct))
            .ToLookup(l => l.UserId, l => l.RoleId);
        var sites = await db.Sites.AllSites().AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var places = await db.Locations.AllSites().AsNoTracking().ToDictionaryAsync(l => l.Id, l => l.Name, ct);
        var passkeys = (await db.Set<IdentityUserPasskey<Guid>>().AsNoTracking().Where(p => ids.Contains(p.UserId)).Select(p => p.UserId).Distinct().ToListAsync(ct)).ToHashSet();
        var keys = (await db.ApiKeys.AsNoTracking().Where(k => k.RevokedAt == null).OrderBy(k => k.CreatedAt).ToListAsync(ct))
            .ToLookup(k => k.ServiceAccountId, k => new ReviewKey(k.Prefix, k.CreatedAt, k.LastUsedAt, k.ExpiresAt, k.ReadOnly));

        var rows = new List<ReviewRow>(users.Count);
        foreach (var u in users)
        {
            // The methods behind SignInGate.HasTwoStepAsync: an authenticator, recovery codes, a passkey.
            var twoStep = new List<string>();
            if (u.ProtectedTotpSecret is not null) twoStep.Add("authenticator");
            if (passkeys.Contains(u.Id)) twoStep.Add("passkey");
            if (u.RecoveryCodeHashes.Count > 0) twoStep.Add("recovery-codes");
            var type = Seats.Classify(await perms.GetAsync(u.Id)).ToString().ToLowerInvariant();
            rows.Add(new ReviewRow(u.Id, u.IsServiceAccount ? ServiceAccount : Person, u.FullName, u.IsServiceAccount ? null : u.Email, type,
                [.. roleLinks[u.Id].Select(r => roleNames.GetValueOrDefault(r)).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)],
                [.. u.SiteIds.Select(s => sites.GetValueOrDefault(s)).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)],
                [.. u.LocationIds.Select(l => places.GetValueOrDefault(l)).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)],
                u.SiteIds.Count == 0, twoStep, u.LastLoginAt, u.CreatedAt, u.IsServiceAccount ? [.. keys[u.Id]] : [], null, null));
        }
        return Ordered(rows);
    }

    /// <summary>By name, then id: the order of the screens and of the signed snapshot.</summary>
    public static List<ReviewRow> Ordered(IEnumerable<ReviewRow> rows) => [.. rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.PersonId)];

    /// <summary>
    /// The people as they are now, with the decisions made so far. Someone who joined since the review began needs a decision too; someone who
    /// left (or was made inactive elsewhere) drops out, except people this review deactivated, who stay as they were when decided.
    /// </summary>
    public static List<ReviewRow> Merge(List<ReviewRow> live, List<ReviewRow> stored)
    {
        var before = stored.ToDictionary(r => r.PersonId);
        var merged = live.Select(r => before.TryGetValue(r.PersonId, out var old) && old.Decision != Deactivated ? r with { Decision = old.Decision, Note = old.Note } : r).ToList();
        var liveIds = live.Select(r => r.PersonId).ToHashSet();
        merged.AddRange(stored.Where(r => r.Decision == Deactivated && !liveIds.Contains(r.PersonId)));
        return Ordered(merged);
    }

    /// <summary>The snapshot's JSON text (compact, camelCase, rows by name then id) and its fingerprint: lower-case hex SHA-256 of that text's UTF-8 bytes.</summary>
    public static (string Snapshot, string Fingerprint) Sign(ReviewSnapshot snapshot)
    {
        var text = JsonSerializer.Serialize(snapshot with { Rows = Ordered(snapshot.Rows) }, Json);
        return (text, Fingerprint(text));
    }

    public static string Fingerprint(string snapshotText) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshotText))).ToLowerInvariant();
}
