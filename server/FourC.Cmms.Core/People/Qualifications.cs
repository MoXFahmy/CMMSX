using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.People;

// Qualifications and crew types (0.41.0). Enum values are appended only: never reorder (they are stored as numbers).

/// <summary>0.41.0: what kind of paper a qualification is: a licence, a certificate or a training.</summary>
public enum QualificationKind { Licence = 1, Certificate = 2, Training = 3 }

/// <summary>
/// 0.41.0: something a person may need to hold to do certain work (an electrical licence, a confined-space certificate), organization-wide.
/// <see cref="ValidityMonths"/> (1–120, kept by the database) gives a record's default expiry; <see cref="RemindDays"/> (0–180, kept by the
/// database; 0 = no early reminder) is how long before the end the person is told.
/// </summary>
public class Qualification : TenantEntity
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public string? NameAr { get; set; }
    public QualificationKind Kind { get; set; }
    public int? ValidityMonths { get; set; }
    public int RemindDays { get; set; } = 30;
    public bool IsActive { get; set; } = true;
}

/// <summary>
/// 0.41.0: one person's record of one qualification: when it was issued and, when it ends, its last valid day. A renewal is a new record.
/// Files are <see cref="Files.Attachment"/> rows with <c>EntityType = "EmployeeQualification"</c>. <see cref="RemindedFor"/> and
/// <see cref="EndedNotifiedFor"/> hold the expiry date the early reminder and the "ended" message were last sent for.
/// </summary>
public class EmployeeQualification : TenantEntity
{
    public Guid EmployeeId { get; set; }
    public Guid QualificationId { get; set; }
    public string? Number { get; set; }
    public DateOnly IssuedOn { get; set; }
    public DateOnly? ExpiresOn { get; set; }
    public string? IssuedBy { get; set; }
    public string? Notes { get; set; }
    public DateOnly? RemindedFor { get; set; }
    public DateOnly? EndedNotifiedFor { get; set; }
}

/// <summary>0.41.0: a kind of crew (an electrical crew), organization-wide, with the qualifications its members should hold.</summary>
public class CrewType : TenantEntity
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public string? NameAr { get; set; }
    public List<Guid> QualificationIds { get; set; } = [];
    public bool IsActive { get; set; } = true;
}
