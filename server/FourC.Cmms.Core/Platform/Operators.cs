using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Platform;

public enum OperatorRole { Owner = 1, Support = 2 }

/// <summary>
/// A CWorks person who signs in to the operator console (0.29.4). Not tied to any organization: no TenantId and no link to an
/// organization's tables, so it outlives them all.
/// </summary>
public class Operator : Entity
{
    public required string Email { get; set; }
    /// <summary>Upper-case e-mail; unique.</summary>
    public required string NormalizedEmail { get; set; }
    public required string FullName { get; set; }
    public OperatorRole Role { get; set; }
    public string? PasswordHash { get; set; }
    /// <summary>The authenticator secret, protected by data protection; never the plain secret.</summary>
    public string? ProtectedTotpSecret { get; set; }
    public DateTimeOffset? TotpConfirmedAt { get; set; }
    /// <summary>The last 30-second step accepted, so a code can't be used twice.</summary>
    public long? LastTotpStep { get; set; }
    /// <summary>SHA-256 of each unused recovery code (stored as JSON).</summary>
    public List<string> RecoveryCodeHashes { get; set; } = [];
    public string? SetupTokenHash { get; set; }
    public DateTimeOffset? SetupTokenExpires { get; set; }
    public int FailedAttempts { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastSignInAt { get; set; }
}

/// <summary>One sign-in to the console: 8 hours at most, ended after 30 minutes idle or when revoked.</summary>
public class OperatorSession : Entity
{
    public Guid OperatorId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>What an operator did, for the console's activity log. Kept after the organization is gone (no link to it).</summary>
public class OperatorLogEntry : Entity
{
    public DateTimeOffset At { get; set; }
    public Guid? OperatorId { get; set; }
    public required string OperatorName { get; set; }
    public required string Action { get; set; }
    public Guid? ClientId { get; set; }
    public string? ClientName { get; set; }
    /// <summary>What changed, as JSON.</summary>
    public string? Changes { get; set; }
    public string? Reason { get; set; }
}

/// <summary>The record kept when an organization is deleted: what it had, who deleted it, and when its copies are gone.</summary>
public class ClientDeletion : Entity
{
    public Guid ClientId { get; set; }
    public required string ClientName { get; set; }
    public required string Slug { get; set; }
    public DateTimeOffset ClientCreatedAt { get; set; }
    public DateTimeOffset DeletedAt { get; set; }
    public required string DeletedBy { get; set; }
    /// <summary>Row counts per kind, as JSON.</summary>
    public required string Counts { get; set; }
    public Guid? ExportId { get; set; }
    public string? SkippedExportReason { get; set; }
    public DateOnly DatabaseCopiesGoneBy { get; set; }
    public DateOnly LondonFileVersionsGoneBy { get; set; }
    public int FilesNotDeleted { get; set; }
    public DateTimeOffset? IrelandPurgedAt { get; set; }
    public string? IrelandPurgedBy { get; set; }
    /// <summary>0.29.7: when the background deletion finished; null while it runs. Records from before it are complete.</summary>
    public DateTimeOffset? CompletedAt { get; set; }
    public long RowsTotal { get; set; }
    public long RowsDeleted { get; set; }
    /// <summary>
    /// 0.29.7: where the organization kept its files, as a JSON list, read when the deletion started (the rows that name them are gone by the
    /// time the files are removed). Cleared when the deletion completes: a key can hold an uploaded file's name.
    /// </summary>
    public string? FileKeys { get; set; }
    /// <summary>
    /// 0.29.7: the organization's 4CSQL backups still held when the deletion started, as a JSON list of <c>{ key, uploadId }</c> (the id only for an
    /// upload still unfinished), removed through the backup store after the files. Kept apart from <see cref="FileKeys"/>: the backups aren't in the
    /// file storage. Cleared when the deletion completes.
    /// </summary>
    public string? BackupKeys { get; set; }
    /// <summary>
    /// 0.29.7: the organization's time zone when the deletion started (its row is gone by the time the deletion completes), so the dates the
    /// copies are gone by can be counted from the day it completed.
    /// </summary>
    public string? TimeZone { get; set; }
    /// <summary>0.30.0: the deletion certificate's verification code (XXXX-XXXX-XXXX-XXXX), shown on the certificate and checkable by the client.</summary>
    public string? CertificateCode { get; set; }
}
