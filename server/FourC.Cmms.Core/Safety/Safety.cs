using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Safety;

// Permits to work, lock-out and hazards (0.40.0). Enum values are appended only: never reorder (they are stored as numbers, and the live-permit
// index filters on PermitStatus's numbers).

/// <summary>0.40.0: where a permit stands. "Live" is Requested, Approved, Issued or Suspended; "Expired" is never stored (an Issued permit past
/// its <see cref="Permit.ValidTo"/> shows "Expired" until the sweep suspends it).</summary>
public enum PermitStatus { Requested = 1, Approved = 2, Issued = 3, Suspended = 4, Closed = 5, Cancelled = 6 }

/// <summary>0.40.0: the kind of energy an isolation point holds back.</summary>
public enum EnergyType { Electrical = 1, Mechanical = 2, Hydraulic = 3, Pneumatic = 4, Chemical = 5, Thermal = 6, Gravity = 7, Process = 8, Radiation = 9, Other = 99 }

/// <summary>0.40.0: what goes on an isolation point.</summary>
public enum LockType { Padlock = 1, BreakerLock = 2, ValveLock = 3, PlugLock = 4, BlindFlange = 5, Other = 99 }

/// <summary>0.40.0: how a lock is checked once it is on.</summary>
public enum VerifyMethod { TryStart = 1, VoltageTest = 2, PressureGauge = 3, BleedPoint = 4, Visual = 5, Other = 99 }

/// <summary>0.40.0: where an item of a work order's safety plan came from.</summary>
public enum SafetySource { Template = 1, Asset = 2, Added = 3, Request = 4, Ai = 5 }

/// <summary>0.40.0: what a signature on a permit is for: the issue's issuer, receiver and extra roles; the close's hand-back and issuer.</summary>
public enum PermitSignatureRole { Issuer = 1, Receiver = 2, Extra = 3, HandBack = 4, CloseIssuer = 5 }

/// <summary>0.40.0: the answer to one of a permit type's questions at issue.</summary>
public enum PermitAnswer { Yes = 1, No = 2, NotApplicable = 3 }

/// <summary>0.40.0: a gas reading a permit type asks for (in its JSON list): its name, unit and limits.</summary>
public sealed record GasReading(string Name, string? NameAr, string Unit, decimal? Min, decimal? Max);

/// <summary>0.40.0: a question a permit type asks at every issue (in its JSON list).</summary>
public sealed record PermitQuestion(string Text, string? TextAr);

/// <summary>0.40.0: an extra signature a permit type asks for at issue (in its JSON list), such as "Fire watch".</summary>
public sealed record PermitRole(string Name, string? NameAr);

/// <summary>0.40.0: a question as it was asked at the latest issue, with its answer (in the permit's JSON list).</summary>
public sealed record PermitAnswerItem(string Text, string? TextAr, PermitAnswer Answer);

/// <summary>0.40.0: one reading of a gas test, with the limits it was held to (in the test's JSON list).</summary>
public sealed record GasValue(string Name, string Unit, decimal? Min, decimal? Max, decimal Value);

/// <summary>0.40.0: a hazard of the organization's library (organization-wide, no site), with the precautions against it (one per line).</summary>
public class Hazard : TenantEntity
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public string? NameAr { get; set; }
    public string? Precautions { get; set; }
    public string? PrecautionsAr { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>
/// 0.40.0: a kind of permit to work (hot work, confined space…), organization-wide: whether it needs a gas test and which readings, its longest
/// validity (1–168 hours, kept by the database), whether it needs approval, the questions asked at every issue and the extra signatures.
/// </summary>
public class PermitType : TenantEntity
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public string? NameAr { get; set; }
    public bool GasTestRequired { get; set; }
    public List<GasReading> GasReadings { get; set; } = [];
    public int MaxValidityHours { get; set; }
    public bool NeedsApproval { get; set; }
    public List<PermitQuestion> Questions { get; set; } = [];
    public List<PermitRole> ExtraSignatures { get; set; } = [];
    /// <summary>0.41.0: qualifications everyone on a job that requires this permit must hold (blocks the assignment); null = none.</summary>
    public List<Guid>? QualificationIds { get; set; }
    public bool IsActive { get; set; } = true;
    public int Sequence { get; set; }
}

/// <summary>
/// 0.40.0: a place on a site where energy is locked off (a breaker, a valve), with what goes on it and how it is checked. Belongs to one site;
/// its asset and location, when set, are on that site.
/// </summary>
public class IsolationPoint : TenantEntity
{
    public Guid SiteId { get; set; }
    public Guid? AssetId { get; set; }
    public Guid? LocationId { get; set; }
    public required string Code { get; set; }
    public required string Where { get; set; }
    public string? WhereAr { get; set; }
    public EnergyType EnergyType { get; set; }
    public LockType LockType { get; set; }
    public VerifyMethod VerifyMethod { get; set; }
    public string? VerifyNotes { get; set; }
    public string? VerifyNotesAr { get; set; }
    public bool FromAi { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>0.40.0: an item of a work template's safety plan: exactly one of a hazard or a permit type (kept by the database).</summary>
public class PmTaskSafetyItem : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid PmTaskId { get; set; }
    public int Sequence { get; set; }
    public Guid? HazardId { get; set; }
    public Guid? PermitTypeId { get; set; }
    public bool FromAi { get; set; }
    /// <summary>Who added it ("AI suggested · added by {name}").</summary>
    public Guid? AddedById { get; set; }
    public string? AddedByName { get; set; }
}

/// <summary>
/// 0.40.0: an item of an asset's safety plan: exactly one of a hazard, an isolation point or a permit type (kept by the database). An asset
/// transfer leaves the items as they are.
/// </summary>
public class AssetSafetyItem : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid AssetId { get; set; }
    public int Sequence { get; set; }
    public Guid? HazardId { get; set; }
    public Guid? IsolationPointId { get; set; }
    public Guid? PermitTypeId { get; set; }
    public bool FromAi { get; set; }
    /// <summary>Who added it ("AI suggested · added by {name}").</summary>
    public Guid? AddedById { get; set; }
    public string? AddedByName { get; set; }
}

/// <summary>0.40.0: a kind of permit a work order needs before it starts, once per type.</summary>
public class WorkOrderPermitRequirement : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid WorkOrderId { get; set; }
    public Guid PermitTypeId { get; set; }
    public SafetySource Source { get; set; }
}

/// <summary>
/// 0.40.0: an isolation point on a work order, once per point, with a copy of the point as it was when added and its lock's cycle: on (with
/// the lock's number), checked, off and signed off. Two phones can change one row, so it carries its own row version.
/// </summary>
public class WorkOrderIsolation : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid WorkOrderId { get; set; }
    public Guid IsolationPointId { get; set; }
    public SafetySource Source { get; set; }
    public int Sequence { get; set; }
    public required string Code { get; set; }
    public required string Where { get; set; }
    public string? WhereAr { get; set; }
    public EnergyType EnergyType { get; set; }
    public LockType LockType { get; set; }
    public VerifyMethod VerifyMethod { get; set; }
    public string? LockNumber { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }
    public Guid? AppliedById { get; set; }
    public string? AppliedByName { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public Guid? VerifiedById { get; set; }
    public string? VerifiedByName { get; set; }
    public DateTimeOffset? RemovedAt { get; set; }
    public Guid? RemovedById { get; set; }
    public string? RemovedByName { get; set; }
    public DateTimeOffset? SignedOffAt { get; set; }
    public Guid? SignedOffById { get; set; }
    public string? SignedOffByName { get; set; }
    /// <summary>The drawn sign-off signature (an attachment of the work order; no foreign key).</summary>
    public Guid? SignOffAttachmentId { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

/// <summary>
/// 0.40.0: a permit to work ("PTW-00001") for a work order, of one type, at the work order's site. A work order holds one live permit per
/// type (kept by the database). <see cref="Round"/> counts its issues; <see cref="Answers"/> are the latest round's.
/// </summary>
public class Permit : TenantEntity
{
    public required string Number { get; set; }
    public Guid WorkOrderId { get; set; }
    /// <summary>Copied from the work order.</summary>
    public Guid SiteId { get; set; }
    public Guid PermitTypeId { get; set; }
    public PermitStatus Status { get; set; }
    public string? Description { get; set; }
    public int Round { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public Guid? RequestedById { get; set; }
    public string RequestedByName { get; set; } = "";
    public DateTimeOffset? ApprovedAt { get; set; }
    public Guid? ApprovedById { get; set; }
    public string? ApprovedByName { get; set; }
    public DateTimeOffset? IssuedAt { get; set; }
    public DateTimeOffset? FirstIssuedAt { get; set; }
    public DateTimeOffset? ValidTo { get; set; }
    public Guid? IssuedById { get; set; }
    public string? IssuedByName { get; set; }
    public DateTimeOffset? SuspendedAt { get; set; }
    public Guid? SuspendedById { get; set; }
    public string? SuspendedByName { get; set; }
    public string? SuspendReason { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public Guid? ClosedById { get; set; }
    public string? ClosedByName { get; set; }
    public string? CloseNote { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public Guid? CancelledById { get; set; }
    public string? CancelledByName { get; set; }
    public string? CancelReason { get; set; }
    /// <summary>The holder: an employee (maybe a contractor's), a contractor company, or only a name.</summary>
    public Guid? HolderEmployeeId { get; set; }
    public Guid? HolderCompanyId { get; set; }
    public string HolderName { get; set; } = "";
    public string? HolderPhone { get; set; }
    public List<PermitAnswerItem> Answers { get; set; } = [];
    /// <summary>The <see cref="ValidTo"/> the "ends in 30 minutes" notice went out for (sent once per validity).</summary>
    public DateTimeOffset? EndingNotifiedFor { get; set; }
    public int TimesSuspended { get; set; }
    public int TimesExpired { get; set; }
}

/// <summary>0.40.0: a gas test on a permit: when and by whom, the instrument, each reading with its limits, and whether all were within them.</summary>
public class PermitGasTest : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid PermitId { get; set; }
    public DateTimeOffset TakenAt { get; set; }
    public Guid? TakenById { get; set; }
    public string TakenByName { get; set; } = "";
    public string? Instrument { get; set; }
    public List<GasValue> Readings { get; set; } = [];
    public bool Passed { get; set; }
}

/// <summary>0.40.0: a drawn signature on a permit in one round: its role (and the extra role's name), the signer's name and the time.</summary>
public class PermitSignature : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid PermitId { get; set; }
    public int Round { get; set; }
    public PermitSignatureRole Role { get; set; }
    public string? RoleName { get; set; }
    public string SignedByName { get; set; } = "";
    public Guid? SignedById { get; set; }
    public DateTimeOffset SignedAt { get; set; }
    /// <summary>The drawn signature (an attachment with EntityType "Permit"; no foreign key).</summary>
    public Guid? AttachmentId { get; set; }
}
