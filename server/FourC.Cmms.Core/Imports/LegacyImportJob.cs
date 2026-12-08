using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Imports;

public enum LegacyJobKind { Check, Import, TestLink, Sync }

public enum LegacyJobStatus { Queued, Waiting, Starting, Running, Stopping, Done, Failed, Stopped }

/// <summary>A check or import of a 4CSQL backup, or (0.45.0) a test, check, import or nightly sync of the live link, run on the import machine (0.29.7). One open job per organization at a time.</summary>
public class LegacyImportJob : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    /// <summary>The backup this job reads; null for a job that reads the live link (then <see cref="LinkId"/> is set). Exactly one of the two.</summary>
    public Guid? BackupId { get; set; }
    /// <summary>0.45.0: the client's <see cref="LegacyLink"/> this job reads. No foreign key: a job stays as history after its link is removed.</summary>
    public Guid? LinkId { get; set; }
    /// <summary>A sync that may remove records 4CSQL no longer has, past the safety holds, for this sync only.</summary>
    public bool ApplyRemovals { get; set; }
    /// <summary>The last copy before the switch day (it does not wait for the night).</summary>
    public bool Final { get; set; }
    public LegacyJobKind Kind { get; set; }
    public LegacyJobStatus Status { get; set; }
    /// <summary>The operator's name, as shown in the console.</summary>
    public required string StartedBy { get; set; }
    public Guid? OperatorId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>A large import waits for the night window; null = start as soon as it is its turn.</summary>
    public DateTimeOffset? NotBefore { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? HeartbeatAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    /// <summary>When the operator's e-mail about the end was queued.</summary>
    public DateTimeOffset? NotifiedAt { get; set; }
    public string? Stage { get; set; }
    public int Step { get; set; }
    public int Steps { get; set; }
    public long Done { get; set; }
    public long Total { get; set; }
    public string? ReportJson { get; set; }
    /// <summary>The data size the check measured, in MB.</summary>
    public long? MeasuredMb { get; set; }
    public string? Error { get; set; }
    /// <summary>The machine's task (on AWS).</summary>
    public string? TaskArn { get; set; }
}
