using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Maps;
using FourC.Cmms.Core.People;

namespace FourC.Cmms.Core.Work;

public enum WorkType { Corrective = 1, Preventive = 2, Breakdown = 3, Inspection = 4, Predictive = 5, Project = 6, Safety = 7, Other = 99 }
public enum WorkPriority { Low = 1, Medium = 2, High = 3, Urgent = 4 }
public enum WorkOrderStatus { Open = 1, InProgress = 2, OnHold = 3, Completed = 4, Closed = 5, Cancelled = 6 }
public enum HoldReason { WaitingForParts = 1, WaitingForApproval = 2, WaitingForAccess = 3, WaitingForContractor = 4, WaitingForPermit = 5, Other = 99 }
/// <summary>Closed = the requester accepted the finished work (0.10.0).</summary>
public enum WorkRequestStatus { New = 1, Approved = 2, Rejected = 3, Cancelled = 4, Closed = 5 }

/// <summary>Failure / cause code used for reliability reporting (legacy failurecause).</summary>
public class FailureCode : TenantEntity, ICodeLookup, IBilingualName, ICatchAllCode
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public string? NameAr { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsCatchAll { get; set; }
}

/// <summary>What people saw (0.14.0): the first of symptom → cause → remedy. Causes are the <see cref="FailureCode"/> list.</summary>
public class Symptom : TenantEntity, ICodeLookup, IBilingualName, ICatchAllCode
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public string? NameAr { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsCatchAll { get; set; }
}

/// <summary>What was done about it (0.14.0): the last of symptom → cause → remedy.</summary>
public class Remedy : TenantEntity, ICodeLookup, IBilingualName, ICatchAllCode
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public string? NameAr { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsCatchAll { get; set; }
}

/// <summary>A request for work from anyone in the organization, triaged into a work order (legacy worequest).</summary>
public class WorkRequest : TenantEntity
{
    public required string Number { get; set; }
    public required string Title { get; set; }
    public string? Description { get; set; }
    public Guid SiteId { get; set; }
    public Site? Site { get; set; }
    public Guid? LocationId { get; set; }
    public Location? Location { get; set; }
    public Guid? AssetId { get; set; }
    public Asset? Asset { get; set; }
    public WorkPriority Priority { get; set; } = WorkPriority.Medium;
    public WorkType Type { get; set; } = WorkType.Corrective;
    public WorkRequestStatus Status { get; set; } = WorkRequestStatus.New;
    public string? RequesterName { get; set; }
    public string? RequesterEmail { get; set; }
    public string? RequesterPhone { get; set; }
    public DateOnly? RequiredBy { get; set; }
    /// <summary>Response deadline (from the priority's target); responded = <see cref="DecidedAt"/>.</summary>
    public DateTimeOffset? RespondBy { get; set; }
    /// <summary>0.42.0: the spot where the problem is (WGS 84, both or neither) and, on a linear asset, the stretch of line it covers (km).</summary>
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public decimal? ChainageFromKm { get; set; }
    public decimal? ChainageToKm { get; set; }
    /// <summary>Completion deadline: the target, else the end of the <see cref="RequiredBy"/> day. Carried to the work order on approval.</summary>
    public DateTimeOffset? DueAt { get; set; }
    public bool DueFromTarget { get; set; }
    public string? DecisionNote { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public Guid? DecidedById { get; set; }
    public Guid? WorkOrderId { get; set; }
    /// <summary>The asset stop this request reported ("The asset is down").</summary>
    public Guid? DowntimeEventId { get; set; }
    public Guid? RequestTypeId { get; set; }
    /// <summary>What the requester saw (0.14.0); copied to the work order when the request is approved.</summary>
    public Guid? SymptomId { get; set; }
    public Symptom? Symptom { get; set; }
    public RequestType? RequestType { get; set; }
    /// <summary>A request raised by a failed checklist step (0.13.0): its work order and step.</summary>
    public Guid? SourceWorkOrderId { get; set; }
    public Guid? SourceTaskId { get; set; }
    /// <summary>Users the requester asked to keep informed, on top of the site's and the type's request recipients.</summary>
    public List<Guid> ExtraRecipientIds { get; set; } = [];
    /// <summary>When the work may be done; copied to the work order on approval.</summary>
    public List<AccessWindow> AccessWindows { get; set; } = [];
    /// <summary>Copied from the asset: the work can only be done while it is stopped.</summary>
    public bool OnlyWhenStopped { get; set; }
    /// <summary>The cost centre (0.20.0). On a request: an override for its work order (none = the asset's or location's). On a work
    /// order: whose cost its labour, parts, contractors, other costs and purchase commitments are.</summary>
    public Guid? CostCentreId { get; set; }
    /// <summary>The work order was completed and the requester has not yet accepted or refused it.</summary>
    public DateTimeOffset? AwaitingFeedbackSince { get; set; }
    /// <summary>SHA-256 (hex) of the single-use link's token, for a requester without a login; null when no link is open.</summary>
    public string? FeedbackTokenHash { get; set; }
    public DateTimeOffset? FeedbackTokenExpiresAt { get; set; }
}

public class WorkOrder : TenantEntity
{
    public required string Number { get; set; }
    public required string Title { get; set; }
    /// <summary>0.28.0: the title in Arabic (copied from the PM or template); empty = the title for everyone.</summary>
    public string? TitleAr { get; set; }
    /// <summary>0.28.0: the template's safety notes, copied when the work order is made (before 0.28.0 they were added to the description).</summary>
    public string? SafetyNotes { get; set; }
    public string? SafetyNotesAr { get; set; }
    public string? Description { get; set; }
    public WorkType Type { get; set; } = WorkType.Corrective;
    public WorkPriority Priority { get; set; } = WorkPriority.Medium;
    public WorkOrderStatus Status { get; set; } = WorkOrderStatus.Open;
    public HoldReason? HoldReason { get; set; }
    public Guid SiteId { get; set; }
    public Site? Site { get; set; }
    public Guid? LocationId { get; set; }
    public Location? Location { get; set; }
    public Guid? AssetId { get; set; }
    public Asset? Asset { get; set; }
    public Guid? TradeId { get; set; }
    public Trade? Trade { get; set; }
    /// <summary>The team the work is given to (its members see it on their phones).</summary>
    public Guid? TeamId { get; set; }
    public Team? Team { get; set; }
    public Guid? WorkRequestId { get; set; }
    public Guid? PmScheduleId { get; set; }
    public Guid? PmTaskId { get; set; }
    /// <summary>Target start of the PM occurrence that generated this work order (prevents duplicate generation).</summary>
    public DateOnly? PmDueDate { get; set; }
    public Guid? FailureCodeId { get; set; }
    /// <summary>The cause (0.14.0 screens call the failure code the cause).</summary>
    public FailureCode? FailureCode { get; set; }
    /// <summary>What was seen and what was done (0.14.0).</summary>
    public Guid? SymptomId { get; set; }
    public Symptom? Symptom { get; set; }
    public Guid? RemedyId { get; set; }
    public Remedy? Remedy { get; set; }

    public DateOnly? PlannedStart { get; set; }
    /// <summary>The local day of <see cref="DueAt"/> (organization's time zone), for everything that works by date.</summary>
    public DateOnly? DueDate { get; set; }
    /// <summary>Completion deadline. A date-only due date means the end of that day.</summary>
    public DateTimeOffset? DueAt { get; set; }
    /// <summary>The deadline came from the priority's target (a priority change recomputes it); false when set by hand or by PM.</summary>
    public bool DueFromTarget { get; set; }
    /// <summary>Response deadline for work not raised as a request.</summary>
    public DateTimeOffset? StartBy { get; set; }
    /// <summary>First action: left Open, a step ticked or hours logged (the phone's time for offline work).</summary>
    public DateTimeOffset? RespondedAt { get; set; }
    public decimal? EstimatedHours { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }

    /// <summary>Legacy "Action Taken".</summary>
    public string? CompletionNotes { get; set; }
    public string? CauseNotes { get; set; }
    /// <summary>Legacy "Prevention Taken".</summary>
    public string? PreventionNotes { get; set; }
    /// <summary>Legacy "Emp/Req. Name" — who asked for the work when there is no formal request.</summary>
    public string? RequestedBy { get; set; }
    public bool AssetWasDown { get; set; }
    public decimal? DowntimeHours { get; set; }
    /// <summary>The asset stop this work order is about; completing it ends the stop.</summary>
    public Guid? DowntimeEventId { get; set; }
    /// <summary>Why it was cancelled (cleared when it is reopened).</summary>
    public Guid? CancelReasonId { get; set; }
    public CancelReason? CancelReason { get; set; }
    /// <summary>When the work may be done.</summary>
    public List<AccessWindow> AccessWindows { get; set; } = [];
    /// <summary>0.41.0: qualifications the people on this job should hold (a warning, not a block); null = none.</summary>
    public List<Guid>? QualificationIds { get; set; }
    /// <summary>The work can only be done while the asset is stopped (planners book a shutdown).</summary>
    public bool OnlyWhenStopped { get; set; }
    /// <summary>The cost centre (0.20.0). On a request: an override for its work order (none = the asset's or location's). On a work
    /// order: whose cost its labour, parts, contractors, other costs and purchase commitments are.</summary>
    public Guid? CostCentreId { get; set; }
    /// <summary>The due time an overdue e-mail was already sent (or skipped) for; a new due time can be notified again.</summary>
    public DateTimeOffset? OverdueNotifiedFor { get; set; }

    /// <summary>Users told about this work beyond the usual people (from its PM and template, 0.12.0).</summary>
    public List<Guid> RecipientIds { get; set; } = [];
    /// <summary>The group this work order belongs to (one per asset of a group PM occurrence, 0.12.0).</summary>
    public Guid? GroupId { get; set; }
    /// <summary>Follow-up work (0.13.0): the work order and checklist step that raised it.</summary>
    public Guid? SourceWorkOrderId { get; set; }
    public Guid? SourceTaskId { get; set; }
    /// <summary>The service contract the work is done under (0.17.0).</summary>
    public Guid? ContractId { get; set; }
    /// <summary>0.34.0: when the store keeper last marked the job's parts ready. Set by Mark ready and kept; it is cleared only when nothing is staged for the job any more, or all of it is issued. A request made after it shows as Requested on the phone until the keeper marks the job ready again.</summary>
    public DateTimeOffset? PartsReadyAt { get; set; }
    /// <summary>0.42.0: the spot where the work is (WGS 84, both or neither) and, on a linear asset, the stretch of line it covers (km).</summary>
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public decimal? ChainageFromKm { get; set; }
    public decimal? ChainageToKm { get; set; }

    public List<WorkOrderAssignee> Assignees { get; set; } = [];
    /// <summary>Assets a PM round work order covers, in round order. Empty for all other work orders (they use <see cref="AssetId"/>).</summary>
    public List<WorkOrderAsset> Assets { get; set; } = [];
}

public class WorkOrderAsset
{
    public Guid WorkOrderId { get; set; }
    public Guid AssetId { get; set; }
    public Asset? Asset { get; set; }
    public int Sequence { get; set; }
}

public class WorkOrderAssignee
{
    public Guid WorkOrderId { get; set; }
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    /// <summary>Hours planned for this technician on the job (optional).</summary>
    public decimal? PlannedHours { get; set; }
}

/// <summary>
/// 0.42.0: a technician's check-in at a job, made once when they press the button. It keeps only how far from the job they were (and how
/// good the phone's fix was), never where they were: there is deliberately no latitude or longitude here.
/// </summary>
public class WorkOrderCheckIn : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid WorkOrderId { get; set; }
    public Guid EmployeeId { get; set; }
    public required string EmployeeName { get; set; }
    public DateTimeOffset At { get; set; }
    /// <summary>Metres from the job's point.</summary>
    public int DistanceM { get; set; }
    /// <summary>The phone's accuracy estimate, metres.</summary>
    public short AccuracyM { get; set; }
    /// <summary>Distance minus accuracy was within the organization's check-in radius.</summary>
    public bool Near { get; set; }
    /// <summary>Which point the distance was measured to.</summary>
    public MapPointSource PointSource { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// A part the job needs, planned before anyone goes to the store. While the work order is open, what is not yet issued is
/// reserved in <see cref="StoreId"/> (see <see cref="Inventory.Reservations"/>); the reserved figure itself is never stored.
/// </summary>
public class WorkOrderPart : Entity, ITenantOwned, IAuditable
{
    public Guid TenantId { get; set; }
    public Guid WorkOrderId { get; set; }
    public Guid PartId { get; set; }
    public Inventory.Part? Part { get; set; }
    /// <summary>Where the stock is reserved; null until a store is chosen (reserves nothing).</summary>
    public Guid? StoreId { get; set; }
    public Inventory.Store? Store { get; set; }
    /// <summary>Planned quantity, in the part's unit.</summary>
    public decimal Quantity { get; set; }
    public string? Notes { get; set; }
    /// <summary>0.34.0: how much of the planned quantity is in the staging bin, and who put it there and when.</summary>
    public decimal StagedQuantity { get; set; }
    public DateTimeOffset? StagedAt { get; set; }
    public Guid? StagedById { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedById { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedById { get; set; }
}

public class WorkOrderTask : Entity, ITenantOwned, ILegacyKeyed
{
    public Guid TenantId { get; set; }
    public Guid WorkOrderId { get; set; }
    public int Sequence { get; set; }
    public required string Description { get; set; }
    public string? DescriptionAr { get; set; }
    public bool IsDone { get; set; }
    public DateTimeOffset? DoneAt { get; set; }
    public string? DoneBy { get; set; }
    /// <summary>The asset this step is for, on PM round work orders.</summary>
    public Guid? AssetId { get; set; }
    public string? Reading { get; set; }
    public string? Remarks { get; set; }
    public string? LegacyRef { get; set; }
    // Smart checklists (0.13.0): the step's definition, copied from its template step, and its answer.
    public FourC.Cmms.Core.Pm.StepType Type { get; set; }
    public string? Unit { get; set; }
    public int? Decimals { get; set; }
    public Guid? MeasurementPointId { get; set; }
    /// <summary>The meter a Meter step reads (found when the work order is made, or chosen with the answer).</summary>
    public Guid? MeterId { get; set; }
    public bool PhotoRequired { get; set; }
    public bool BeforeStart { get; set; }
    public FourC.Cmms.Core.Pm.FollowUpKind FollowUp { get; set; }
    public Guid? FollowUpTemplateId { get; set; }
    public FourC.Cmms.Core.Pm.StepAnswer? Answer { get; set; }
    public decimal? Value { get; set; }
    public string? TextValue { get; set; }
    public FourC.Cmms.Core.Pm.MeasureLevel? Level { get; set; }
    public Guid? FollowUpWorkOrderId { get; set; }
    public Guid? FollowUpRequestId { get; set; }
    /// <summary>Last change to the tick, reading or remarks (a phone's queued change to the step loses to a later one).</summary>
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedById { get; set; }
    public string? UpdatedByName { get; set; }
    /// <summary>0.40.0: the hazard of the safety plan this step was copied from, when it is one (no foreign key: a hazard is soft-deleted).</summary>
    public Guid? HazardId { get; set; }
}

public class WorkOrderLabor : Entity, ITenantOwned, IAuditable, ILegacyKeyed
{
    public Guid TenantId { get; set; }
    public Guid WorkOrderId { get; set; }
    public Guid EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public DateOnly WorkDate { get; set; }
    public decimal Hours { get; set; }
    public decimal OvertimeHours { get; set; }
    /// <summary>Rates are snapshotted when logged so later rate changes don't rewrite history.</summary>
    public decimal Rate { get; set; }
    public decimal OvertimeRate { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedById { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedById { get; set; }
    public string? LegacyRef { get; set; }
}

/// <summary>
/// Work done by a contractor company (0.17.0): planned hours set by planners, hours done recorded by technicians. The rate is copied
/// from the company's rate for the category (else the category's default) when the line is added, so later rate changes never alter it.
/// </summary>
public class WorkOrderContractor : Entity, ITenantOwned, IAuditable
{
    public Guid TenantId { get; set; }
    public Guid WorkOrderId { get; set; }
    public Guid SupplierId { get; set; }
    public FourC.Cmms.Core.Purchasing.Supplier? Supplier { get; set; }
    public Guid? ContractorCategoryId { get; set; }
    public FourC.Cmms.Core.Purchasing.ContractorCategory? Category { get; set; }
    /// <summary>A contact of the company, or <see cref="PersonName"/> as free text.</summary>
    public Guid? ContactId { get; set; }
    public string? PersonName { get; set; }
    public decimal PlannedHours { get; set; }
    public decimal HoursDone { get; set; }
    /// <summary>When the hours were done; cost is dated by it (set to the day of recording when not given).</summary>
    public DateOnly? DoneOn { get; set; }
    /// <summary>The planned visit day (0.19.0); none = the work order's day.</summary>
    public DateOnly? PlannedOn { get; set; }
    public decimal Rate { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedById { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedById { get; set; }
}

/// <summary>Non-inventory costs: contractor invoices, rentals, purchases (legacy "direct").</summary>
public class WorkOrderCost : Entity, ITenantOwned, IAuditable
{
    public Guid TenantId { get; set; }
    public Guid WorkOrderId { get; set; }
    public required string Description { get; set; }
    public decimal Quantity { get; set; } = 1;
    public decimal UnitCost { get; set; }
    public string? Vendor { get; set; }
    /// <summary>PO number or other reference (legacy direct issue "PO No").</summary>
    public string? Reference { get; set; }
    /// <summary>0.41.0: the tool checkout this charge comes from (one charge per checkout); no foreign key, so the charge outlives any change to the checkout.</summary>
    public Guid? ToolCheckoutId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedById { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedById { get; set; }
}

public class WorkOrderComment : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid WorkOrderId { get; set; }
    public required string Body { get; set; }
    public Guid? UserId { get; set; }
    public string? UserName { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Every status transition (legacy WOStatusAudit) — drives response/repair-time KPIs.</summary>
public class WorkOrderStatusChange : Entity, ITenantOwned, ILegacyKeyed
{
    public Guid TenantId { get; set; }
    public Guid WorkOrderId { get; set; }
    public WorkOrderStatus? FromStatus { get; set; }
    public WorkOrderStatus ToStatus { get; set; }
    public HoldReason? HoldReason { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
    public Guid? ChangedById { get; set; }
    public string? ChangedByName { get; set; }
    public string? LegacyRef { get; set; }
}

public static class WorkOrderWorkflow
{
    private static readonly Dictionary<WorkOrderStatus, WorkOrderStatus[]> Allowed = new()
    {
        [WorkOrderStatus.Open] = [WorkOrderStatus.InProgress, WorkOrderStatus.OnHold, WorkOrderStatus.Completed, WorkOrderStatus.Cancelled],
        [WorkOrderStatus.InProgress] = [WorkOrderStatus.OnHold, WorkOrderStatus.Completed, WorkOrderStatus.Cancelled, WorkOrderStatus.Open],
        [WorkOrderStatus.OnHold] = [WorkOrderStatus.InProgress, WorkOrderStatus.Open, WorkOrderStatus.Completed, WorkOrderStatus.Cancelled],
        [WorkOrderStatus.Completed] = [WorkOrderStatus.Closed, WorkOrderStatus.InProgress],
        [WorkOrderStatus.Closed] = [WorkOrderStatus.InProgress],
        [WorkOrderStatus.Cancelled] = [WorkOrderStatus.Open],
    };

    public static IReadOnlyList<WorkOrderStatus> NextStatuses(WorkOrderStatus from) => Allowed[from];

    public static bool CanTransition(WorkOrderStatus from, WorkOrderStatus to) => Allowed[from].Contains(to);

    /// <summary>Closing, cancelling and reopening closed/cancelled work need the elevated "close" permission.</summary>
    public static bool RequiresClosePermission(WorkOrderStatus from, WorkOrderStatus to) =>
        to is WorkOrderStatus.Closed or WorkOrderStatus.Cancelled || from is WorkOrderStatus.Closed or WorkOrderStatus.Cancelled;

    public static bool IsActive(WorkOrderStatus s) => s is WorkOrderStatus.Open or WorkOrderStatus.InProgress or WorkOrderStatus.OnHold;
}
