using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Platform;

public enum ExportStatus { Queued = 1, Running = 2, Ready = 3, Failed = 4, Expired = 5 }

/// <summary>A copy of an organization's data prepared for download (0.29.4).</summary>
public class OrganizationExport : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public required string RequestedBy { get; set; }
    public ExportStatus Status { get; set; } = ExportStatus.Queued;
    public string? StorageKey { get; set; }
    public long? Size { get; set; }
    public DateTimeOffset? ReadyAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? DownloadedAt { get; set; }
    public string? Error { get; set; }
    /// <summary>While it is being built: when its server last said it is still working on it (a server that stopped leaves it stale).</summary>
    public DateTimeOffset? HeartbeatAt { get; set; }
}
