using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Identity;

public enum AccessReviewDecision { Keep = 1, Changed = 2, Deactivated = 3 }

/// <summary>
/// A periodic review of who can do what (0.30.0): an administrator goes through every person's roles and sites, then signs it off.
/// The signed review keeps a frozen copy and a fingerprint of it, with a code anyone can check.
/// </summary>
public class AccessReview : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public Guid StartedById { get; set; }
    public required string StartedByName { get; set; }
    public DateTimeOffset? SignedOffAt { get; set; }
    public Guid? SignedOffById { get; set; }
    public string? SignedOffByName { get; set; }
    /// <summary>One row per person with what was decided, as JSON.</summary>
    public required string Rows { get; set; }
    /// <summary>The people, roles and sites as they were at sign-off, as JSON.</summary>
    public string? Snapshot { get; set; }
    /// <summary>SHA-256 (hex) of the signed content.</summary>
    public string? Fingerprint { get; set; }
    /// <summary>XXXX-XXXX-XXXX-XXXX, set at sign-off.</summary>
    public string? VerificationCode { get; set; }
    public int PeopleCount { get; set; }
}
