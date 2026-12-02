using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Work;

/// <summary>A code list whose entries an administrator can tick as catch-alls ("Other", "Unknown"), which the code check flags (0.31.0).</summary>
public interface ICatchAllCode
{
    bool IsCatchAll { get; set; }
}

/// <summary>How sure a code suggestion is (0.31.0).</summary>
public enum SuggestConfidence { Low = 1, Medium = 2, High = 3 }

/// <summary>Flagged by a rule; Confirmed (codes kept) or Changed (codes corrected) by a supervisor; Cleared when recompleted without a flag.</summary>
public enum CodeCheckStatus { Flagged = 1, Confirmed = 2, Changed = 3, Cleared = 4 }

/// <summary>What wrote the row: a completion, the 12-month check, or a supervisor correcting codes on work that was never flagged.</summary>
public enum CodeCheckSource { Completion = 1, PastCheck = 2, Manual = 3 }

/// <summary>Why the codes were flagged (spec §4).</summary>
public enum CodeCheckReason { Missing = 1, UnusualPair = 2, PassedOver = 3, CatchAll = 4, NoNotes = 5 }

/// <summary>
/// The code check of one work order (0.31.0). A row exists only once a rule has fired on the work order or a supervisor has corrected
/// its codes; "unchecked" means "never flagged and never corrected".
/// </summary>
public class WorkOrderCodeCheck : TenantEntity
{
    public Guid WorkOrderId { get; set; }
    public CodeCheckStatus Status { get; set; }
    public List<CodeCheckReason> Reasons { get; set; } = [];
    /// <summary>The codes when flagged, or as reviewed.</summary>
    public Guid? SymptomId { get; set; }
    public Guid? CauseId { get; set; }
    public Guid? RemedyId { get; set; }
    /// <summary>The top suggestion of each kind when flagged, and how sure it was (never its counts).</summary>
    public Guid? SuggestedSymptomId { get; set; }
    public SuggestConfidence? SuggestedSymptomConfidence { get; set; }
    public Guid? SuggestedCauseId { get; set; }
    public SuggestConfidence? SuggestedCauseConfidence { get; set; }
    public Guid? SuggestedRemedyId { get; set; }
    public SuggestConfidence? SuggestedRemedyConfidence { get; set; }
    public CodeCheckSource Source { get; set; }
    public DateTimeOffset FlaggedAt { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public Guid? ReviewedById { get; set; }
    public string? ReviewedByName { get; set; }
}

/// <summary>A past check run (0.31.0): a count of what would be flagged, or the flagging itself.</summary>
public enum CodeCheckRunMode { Count = 1, Apply = 2 }

public enum CodeCheckRunStatus { Queued = 1, Running = 2, Done = 3, Failed = 4 }

/// <summary>
/// One run of the past 12 months check (0.31.0), queued by an administrator and done by the background worker. One runs per organization at
/// a time. <see cref="Counts"/> is the number of jobs per reason, <see cref="Total"/> the jobs with at least one reason.
/// </summary>
public class CodeCheckRun : TenantEntity
{
    public CodeCheckRunMode Mode { get; set; }
    public CodeCheckRunStatus Status { get; set; }
    public Guid? RequestedById { get; set; }
    public string RequestedByName { get; set; } = "";
    public DateTimeOffset RequestedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public int Total { get; set; }
    public Dictionary<CodeCheckReason, int> Counts { get; set; } = [];
    /// <summary>Why a run failed: the exception's type name only, or "Stopped" for a run its server left behind.</summary>
    public string? Error { get; set; }
}
