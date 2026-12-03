using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Assets;

/// <summary>
/// Where a nameplate reading is (0.32.0). Draft is the phone's own (not yet sent); Queued waits for the worker; Reading is with Claude;
/// Ready has a proposal to check; Failed has a reason (<see cref="NameplateFailures"/>). Saved and Discarded are closed.
/// </summary>
public enum NameplateStatus { Draft, Queued, Reading, Ready, Failed, Saved, Discarded }

/// <summary>
/// One press of "Read nameplate" on an asset (0.32.0). The photos are attachments on the asset carrying this reading's id
/// (<c>Attachment.NameplateReadingId</c>), hidden from the asset's attachments until the reading is saved. The reading belongs to the asset:
/// anyone who may record nameplates on it can check and save it; discarding is for the person who pressed or someone who may edit assets.
/// </summary>
public class NameplateReading : TenantEntity
{
    public Guid AssetId { get; set; }
    public NameplateStatus Status { get; set; }
    /// <summary>The phone's id for the press, so a queued reading sent twice is made once; null from the web.</summary>
    public Guid? ClientId { get; set; }
    /// <summary>The proposal (serialized <c>Proposal</c>), null until the reading is Ready.</summary>
    public string? ProposalJson { get; set; }
    /// <summary>Why the reading failed: a <see cref="NameplateFailures"/> key, translated when shown.</summary>
    public string? Failure { get; set; }
    public Guid? AiCallId { get; set; }
    public int Tries { get; set; }
    public DateTimeOffset? NextTryAt { get; set; }
    /// <summary>When the reading last went to Reading.</summary>
    public DateTimeOffset? StartedAt { get; set; }
    public Guid? RequestedById { get; set; }
    public string RequestedByName { get; set; } = "";
    public DateTimeOffset? ReadAt { get; set; }
    /// <summary>Who saved or discarded it, and when; no one when the 30-day clean-up discarded it.</summary>
    public Guid? ClosedById { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
}

/// <summary>Why a nameplate reading failed (0.32.0): the key stored on the reading; the view shows its message in the reader's language.</summary>
public static class NameplateFailures
{
    public const string NoPlate = "NoPlate", Unreadable = "Unreadable", NoAnswer = "NoAnswer", UsedUp = "UsedUp", Off = "Off";
    /// <summary>Claude's API refused the request itself (a photo over its size limit, for example): failed at once, as trying again gets the same answer.</summary>
    public const string Refused = "Refused";
}
