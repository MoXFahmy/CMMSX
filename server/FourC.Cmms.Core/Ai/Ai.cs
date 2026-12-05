using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Ai;

/// <summary>What an AI action was for (0.15.0).</summary>
/// <remarks>Translation (0.28.0): drafts of missing Arabic texts. Nameplate (0.32.0): readings of nameplate photos, with their own monthly allowance.
/// StockLevels (0.38.0): explanations of recommended stock levels. FmeaDraft and ManualReading (0.39.0): an AI draft of a category's failure modes,
/// and a reading of an OEM manual into proposed templates. SafetyPlan (0.40.0): a suggested safety plan (hazards, isolation points and permits) for
/// a template or an asset. New features are appended: never reorder.</remarks>
public enum AiFeature { Report, Diagnosis, Translation, Nameplate, StockLevels, FmeaDraft, ManualReading, SafetyPlan }

/// <summary>
/// How an AI call ended. Answered and Refused reached Claude and count against the month's allowance; Pending holds a place while
/// Claude answers (so two calls at once can't pass the limit); Failed and OverLimit don't count.
/// </summary>
public enum AiResult { Pending, Answered, Refused, Failed, OverLimit }

/// <summary>One press of an AI button (0.15.0): who, what for, the tokens Claude used and the estimated cost. Kept for the usage page.</summary>
public class AiCall : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid? UserId { get; set; }
    /// <summary>The person's name when they pressed the button.</summary>
    public string UserName { get; set; } = "";
    public AiFeature Feature { get; set; }
    public Guid? WorkOrderId { get; set; }
    public Guid? WorkRequestId { get; set; }
    /// <summary>0.38.0: the part a stock-levels explanation was for.</summary>
    public Guid? PartId { get; set; }
    /// <summary>0.39.0: the category an FMEA draft or a manual reading was for (no foreign key: deleting a category never touches the log).</summary>
    public Guid? AssetCategoryId { get; set; }
    public string Model { get; set; } = "";
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public int CacheReadTokens { get; set; }
    public int CacheWriteTokens { get; set; }
    /// <summary>US dollars, from the server's price table.</summary>
    public decimal EstimatedCost { get; set; }
    public AiResult Result { get; set; }
    public int DurationMs { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>A diagnosis Claude gave for a work order or a request (0.15.0), with the work orders and parts it drew on, already checked.</summary>
public class AiDiagnosis : TenantEntity
{
    public Guid? WorkOrderId { get; set; }
    public Guid? WorkRequestId { get; set; }
    public Guid AssetId { get; set; }
    /// <summary>The answer as JSON: texts, actions, parts (ids and names) and source work orders (ids, numbers and titles).</summary>
    public string AnswerJson { get; set; } = "{}";
    /// <summary>How many past work orders were sent.</summary>
    public int SentCount { get; set; }
    /// <summary>
    /// Ids of the work orders given to the model (0.29.1), so the diagnosis is shown only to people who can see every one of them.
    /// Null = made before 0.29.1: nothing is known, so only people whose access covers the whole organization see it.
    /// </summary>
    public List<Guid>? HistoryWorkOrderIds { get; set; }
    public string CreatedByName { get; set; } = "";
}

/// <summary>A person's thumbs up or down on a diagnosis: one per person, changeable. Stays in CMX.</summary>
public class AiDiagnosisVote : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid DiagnosisId { get; set; }
    public Guid UserId { get; set; }
    public bool Up { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
