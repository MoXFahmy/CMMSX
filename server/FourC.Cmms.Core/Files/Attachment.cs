using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Files;

public class Attachment : Entity, ITenantOwned, IAuditable
{
    public Guid TenantId { get; set; }
    public required string EntityType { get; set; }
    public Guid EntityId { get; set; }
    public required string FileName { get; set; }
    public required string ContentType { get; set; }
    public long Size { get; set; }
    public required string StorageKey { get; set; }
    public string? Description { get; set; }
    public bool IsPrimaryImage { get; set; }
    /// <summary>A signature captured on completion (shown on the work order and printed on the job card).</summary>
    public bool IsSignature { get; set; }
    /// <summary>Who signed (the technician, or the customer/supervisor's name).</summary>
    public string? SignedBy { get; set; }
    /// <summary>A work order photo taken on one of its checklist steps (0.13.0).</summary>
    public Guid? WorkOrderTaskId { get; set; }
    /// <summary>0.32.0: a photo of the asset's nameplate.</summary>
    public bool IsNameplate { get; set; }
    /// <summary>0.32.0: the nameplate reading this photo belongs to (set once readings exist).</summary>
    public Guid? NameplateReadingId { get; set; }
    /// <summary>
    /// 0.40.0: the safety record this picture is part of (<see cref="LockSignOff"/> or <see cref="PermitSignature"/>), null for every other file. Such a
    /// picture can't be deleted (F27), also after the lock it signed off was put on again and no row points to it any more.
    /// </summary>
    public string? SafetyRecord { get; set; }
    /// <summary>The <see cref="SafetyRecord"/> of a lock sign-off's drawn signature.</summary>
    public const string LockSignOff = "lock-sign-off";
    /// <summary>The <see cref="SafetyRecord"/> of a permit's signature (issue, receive, extra, hand-back, close).</summary>
    public const string PermitSignature = "permit-signature";
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedById { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedById { get; set; }
}

public interface IFileStorage
{
    Task SaveAsync(string key, Stream content, CancellationToken ct = default);

    /// <summary>
    /// Saves with object tags (0.30.0: export zips carry <c>cmx-kind=export</c>, which Ireland's lifecycle rule expires). Storage without tags
    /// (local disk, Azure) just saves; S3 sends them.
    /// </summary>
    Task SaveAsync(string key, Stream content, IReadOnlyDictionary<string, string> tags, CancellationToken ct = default) => SaveAsync(key, content, ct);

    Task<Stream?> OpenReadAsync(string key, CancellationToken ct = default);
    Task DeleteAsync(string key, CancellationToken ct = default);
}
