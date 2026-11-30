using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Imports;

public enum LegacyBackupStatus { Uploading, Ready, Removed }

/// <summary>A 4CSQL SQL Server backup (.bak) an operator uploaded for an organization being set up (0.29.7).</summary>
public class LegacyBackup : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    /// <summary>Where the file is kept (the imports bucket, or the local imports folder).</summary>
    public required string StorageKey { get; set; }
    public required string FileName { get; set; }
    public long Bytes { get; set; }
    /// <summary>The multipart upload in progress; null once it finished.</summary>
    public string? UploadId { get; set; }
    public LegacyBackupStatus Status { get; set; }
    /// <summary>The operator's name, as shown in the console.</summary>
    public required string UploadedBy { get; set; }
    public Guid? OperatorId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? ReadyAt { get; set; }
    public DateTimeOffset? RemovedAt { get; set; }
}
