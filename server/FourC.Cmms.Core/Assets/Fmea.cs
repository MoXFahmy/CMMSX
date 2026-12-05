using System.Text.Json;
using System.Text.Json.Serialization;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Pm;

namespace FourC.Cmms.Core.Assets;

/// <summary>0.39.0: what a recommended task does about a failure mode. RunToFailure and Redesign have no interval and get no PMs (they can still make a template).</summary>
public enum FmeaStrategy { Inspect = 1, ConditionCheck = 2, Service = 3, Replace = 4, Test = 5, RunToFailure = 6, Redesign = 7 }

/// <summary>0.39.0: where a failure mode came from: typed by a person, or added from an AI draft a person ticked.</summary>
public enum FailureModeSource { Manual = 1, AiDraft = 2 }

/// <summary>0.39.0: an AI draft of a category's failure modes, or a reading of an OEM manual into proposed templates.</summary>
public enum FmeaProposalKind { Draft = 1, Manual = 2 }

/// <summary>
/// 0.39.0: where a proposal stands. Queued waits for the worker; Reading is with Claude; Ready has items to check; Failed has a reason
/// (<see cref="FmeaFailures"/>); Closed is done with.
/// </summary>
public enum FmeaProposalStatus { Queued = 1, Reading = 2, Ready = 3, Failed = 4, Closed = 5 }

/// <summary>0.39.0: what one proposed item is: a failure mode with its tasks, or a template with its steps.</summary>
public enum FmeaItemKind { Mode = 1, Template = 2 }

/// <summary>0.39.0: what became of one proposed item: not yet decided, added by a person, or dismissed.</summary>
public enum FmeaItemState { Open = 1, Added = 2, Dismissed = 3 }

/// <summary>
/// 0.39.0: one way assets of a category fail (FMEA), with its effect, causes and current controls, its severity, occurrence and detection
/// ratings (1–10 each, kept by check constraints) and the risk priority number the database works out from them. Organization-wide: no site.
/// </summary>
public class FailureMode : TenantEntity
{
    public Guid AssetCategoryId { get; set; }
    public required string Name { get; set; }
    public string? NameAr { get; set; }
    public string? Effect { get; set; }
    public string? Causes { get; set; }
    public string? Controls { get; set; }
    public byte Severity { get; set; }
    public byte Occurrence { get; set; }
    public byte Detection { get; set; }
    /// <summary>Severity × occurrence × detection, a persisted computed column (lists sort by it in SQL); never written by CMX.</summary>
    public int Rpn { get; private set; }
    public int Sequence { get; set; }
    public bool IsActive { get; set; } = true;
    public FailureModeSource Source { get; set; }
    /// <summary>The cause codes (failure codes) this mode shows up as on breakdowns.</summary>
    public List<FailureModeCode> Codes { get; set; } = [];
    /// <summary>The recommended tasks against it.</summary>
    public List<FailureModeTask> Tasks { get; set; } = [];
}

/// <summary>0.39.0: a cause code linked to a failure mode, once per mode. The link stays when the code is soft-deleted.</summary>
public class FailureModeCode : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid FailureModeId { get; set; }
    public Guid FailureCodeId { get; set; }
}

/// <summary>
/// 0.39.0: a recommended task against a failure mode: what to do, how often and its steps. <see cref="PmTaskId"/> is the work template it
/// became or was linked to; deleting that template clears it.
/// </summary>
public class FailureModeTask : Entity
{
    public Guid FailureModeId { get; set; }
    public int Sequence { get; set; }
    public required string Description { get; set; }
    public string? DescriptionAr { get; set; }
    public FmeaStrategy Strategy { get; set; }
    public int? Frequency { get; set; }
    public FrequencyUnit? Unit { get; set; }
    public Guid? TradeId { get; set; }
    public decimal? EstimatedHours { get; set; }
    /// <summary>The steps (<see cref="FmeaSteps"/>), shaped like a template's step input.</summary>
    public string StepsJson { get; set; } = "[]";
    public Guid? PmTaskId { get; set; }
}

/// <summary>0.39.0: one step of a recommended task, as a template's step input has it.</summary>
public sealed record FmeaStep(string Description, string? DescriptionAr, StepType Type, string? Unit);

/// <summary>0.39.0: reads and writes a recommended task's steps (camelCase JSON, the type by name).</summary>
public static class FmeaSteps
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static List<FmeaStep> Read(string json) =>
        string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<FmeaStep>>(json, Options) ?? [];

    public static string Write(IReadOnlyList<FmeaStep> steps) => JsonSerializer.Serialize(steps, Options);
}

/// <summary>
/// 0.39.0: one press of "Draft with AI" or "Read manual" on a category. The worker asks Claude and stores the checked answer as items;
/// a person adds or dismisses each one. AI writes only proposals and their items.
/// </summary>
public class FmeaProposal : TenantEntity
{
    public Guid AssetCategoryId { get; set; }
    public FmeaProposalKind Kind { get; set; }
    public FmeaProposalStatus Status { get; set; }
    /// <summary>The manual (an attachment on the category) a reading is of. No foreign key: a deleted file is reported, not cascaded.</summary>
    public Guid? AttachmentId { get; set; }
    public Guid? RequestedById { get; set; }
    public string RequestedByName { get; set; } = "";
    /// <summary>When the proposal last went to Reading.</summary>
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? NextTryAt { get; set; }
    public int Attempts { get; set; }
    /// <summary>Why it failed: a <see cref="FmeaFailures"/> key, translated when shown.</summary>
    public string? Error { get; set; }
    public Guid? AiCallId { get; set; }
    /// <summary>The manual's page count as Claude reported it.</summary>
    public int? PageCount { get; set; }
    /// <summary>Claude's checked answer; kept out of the activity log (it holds the manual's quotes).</summary>
    public string? AnswerJson { get; set; }
    public List<FmeaProposalItem> Items { get; set; } = [];
}

/// <summary>0.39.0: one proposed failure mode (with its tasks) or template (with its steps), and what became of it.</summary>
public class FmeaProposalItem : Entity
{
    public Guid FmeaProposalId { get; set; }
    public int Sequence { get; set; }
    public FmeaItemKind Kind { get; set; }
    /// <summary>The validated mode-with-tasks or template-with-steps, as JSON.</summary>
    public string PayloadJson { get; set; } = "";
    public FmeaItemState State { get; set; }
    /// <summary>The failure mode or template made from it.</summary>
    public Guid? CreatedId { get; set; }
}

/// <summary>0.39.0: why a proposal failed: the key stored on the proposal; the view shows its message in the reader's language.</summary>
public static class FmeaFailures
{
    public const string NoAnswer = "NoAnswer", CutOff = "CutOff", TooLong = "TooLong", Unreadable = "Unreadable", Refused = "Refused", UsedUp = "UsedUp", Off = "Off",
        NotSetUp = "NotSetUp", FileMissing = "FileMissing";
}
