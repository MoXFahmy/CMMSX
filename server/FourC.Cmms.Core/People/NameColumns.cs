using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Contracts;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Purchasing;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;

namespace FourC.Cmms.Core.People;

/// <summary>
/// Every column holding a copy of a person's name (0.25.0), for anonymising someone who has left. A column with an id
/// beside it is replaced by that (user) id; a column that only kept the text is replaced where it equals the person's name.
/// A test fails when a new name column appears in neither list.
/// </summary>
public static class NameColumns
{
    public static readonly IReadOnlyList<(Type Entity, string Property, string? IdProperty)> All =
    [
        (typeof(WorkOrder), nameof(WorkOrder.RequestedBy), null),
        (typeof(WorkOrderTask), nameof(WorkOrderTask.DoneBy), null),
        (typeof(WorkOrderTask), nameof(WorkOrderTask.UpdatedByName), nameof(WorkOrderTask.UpdatedById)),
        (typeof(WorkOrderComment), nameof(WorkOrderComment.UserName), nameof(WorkOrderComment.UserId)),
        (typeof(WorkOrderStatusChange), nameof(WorkOrderStatusChange.ChangedByName), nameof(WorkOrderStatusChange.ChangedById)),
        (typeof(WorkOrderGroupComment), nameof(WorkOrderGroupComment.UserName), nameof(WorkOrderGroupComment.UserId)),
        // 0.42.0: the technician's name on a check-in (the id beside it is an employee id, not a user id, so the text is replaced where it matches).
        (typeof(WorkOrderCheckIn), nameof(WorkOrderCheckIn.EmployeeName), null),
        (typeof(WorkOrderCodeCheck), nameof(WorkOrderCodeCheck.ReviewedByName), nameof(WorkOrderCodeCheck.ReviewedById)),
        (typeof(CodeCheckRun), nameof(CodeCheckRun.RequestedByName), nameof(CodeCheckRun.RequestedById)),
        (typeof(WorkRequest), nameof(WorkRequest.RequesterName), null),
        (typeof(WorkRequestComment), nameof(WorkRequestComment.UserName), nameof(WorkRequestComment.UserId)),
        (typeof(RequestFeedback), nameof(RequestFeedback.ByName), nameof(RequestFeedback.UserId)),
        (typeof(MeterReading), nameof(MeterReading.ByName), null),
        (typeof(MeasurementReading), nameof(MeasurementReading.ByName), nameof(MeasurementReading.ById)),
        (typeof(PurchaseOrder), nameof(PurchaseOrder.RequestedBy), null),
        (typeof(PurchaseOrder), nameof(PurchaseOrder.ApprovedByName), nameof(PurchaseOrder.ApprovedById)),
        (typeof(PurchaseOrderSignature), nameof(PurchaseOrderSignature.UserName), nameof(PurchaseOrderSignature.UserId)),
        (typeof(PurchaseRequest), nameof(PurchaseRequest.RequestedByName), nameof(PurchaseRequest.RequestedById)),
        (typeof(NameplateReading), nameof(NameplateReading.RequestedByName), nameof(NameplateReading.RequestedById)),
        // 0.39.0: who asked for an FMEA draft or a manual reading.
        (typeof(FmeaProposal), nameof(FmeaProposal.RequestedByName), nameof(FmeaProposal.RequestedById)),
        (typeof(PurchaseRequest), nameof(PurchaseRequest.DecidedByName), nameof(PurchaseRequest.DecidedById)),
        (typeof(PurchaseRequestComment), nameof(PurchaseRequestComment.UserName), nameof(PurchaseRequestComment.UserId)),
        (typeof(ContractAmendment), nameof(ContractAmendment.CreatedByName), null),
        (typeof(StockCountLine), nameof(StockCountLine.CountedByName), nameof(StockCountLine.CountedById)),
        (typeof(StockTransaction), nameof(StockTransaction.CreatedByName), nameof(StockTransaction.CreatedById)),
        (typeof(Shipment), nameof(Shipment.ShippedByName), nameof(Shipment.ShippedById)),
        (typeof(PartRequest), nameof(PartRequest.RequestedByName), nameof(PartRequest.RequestedById)),
        // 0.38.0: who proposed a change to stock levels, and who approved or rejected it.
        (typeof(StockLevelChange), nameof(StockLevelChange.ProposedByName), nameof(StockLevelChange.ProposedById)),
        (typeof(StockLevelChange), nameof(StockLevelChange.DecidedByName), nameof(StockLevelChange.DecidedById)),
        // 0.40.0: everyone a permit names (the holder is a name only), who locked, checked, removed and signed off each isolation row, who took a
        // gas test, who signed a permit, and who added a safety plan item. A signature's role name is a role, not a person.
        (typeof(Permit), nameof(Permit.RequestedByName), nameof(Permit.RequestedById)),
        (typeof(Permit), nameof(Permit.ApprovedByName), nameof(Permit.ApprovedById)),
        (typeof(Permit), nameof(Permit.IssuedByName), nameof(Permit.IssuedById)),
        (typeof(Permit), nameof(Permit.SuspendedByName), nameof(Permit.SuspendedById)),
        (typeof(Permit), nameof(Permit.ClosedByName), nameof(Permit.ClosedById)),
        (typeof(Permit), nameof(Permit.CancelledByName), nameof(Permit.CancelledById)),
        (typeof(Permit), nameof(Permit.HolderName), null),
        (typeof(WorkOrderIsolation), nameof(WorkOrderIsolation.AppliedByName), nameof(WorkOrderIsolation.AppliedById)),
        (typeof(WorkOrderIsolation), nameof(WorkOrderIsolation.VerifiedByName), nameof(WorkOrderIsolation.VerifiedById)),
        (typeof(WorkOrderIsolation), nameof(WorkOrderIsolation.RemovedByName), nameof(WorkOrderIsolation.RemovedById)),
        (typeof(WorkOrderIsolation), nameof(WorkOrderIsolation.SignedOffByName), nameof(WorkOrderIsolation.SignedOffById)),
        (typeof(PermitGasTest), nameof(PermitGasTest.TakenByName), nameof(PermitGasTest.TakenById)),
        (typeof(PermitSignature), nameof(PermitSignature.SignedByName), nameof(PermitSignature.SignedById)),
        (typeof(PmTaskSafetyItem), nameof(PmTaskSafetyItem.AddedByName), nameof(PmTaskSafetyItem.AddedById)),
        (typeof(AssetSafetyItem), nameof(AssetSafetyItem.AddedByName), nameof(AssetSafetyItem.AddedById)),
        // 0.41.0: who lent a tool out and who took it back.
        (typeof(ToolCheckout), nameof(ToolCheckout.OutByName), nameof(ToolCheckout.OutById)),
        (typeof(ToolCheckout), nameof(ToolCheckout.ReturnedByName), nameof(ToolCheckout.ReturnedById)),
        (typeof(UnitMovement), nameof(UnitMovement.ByName), nameof(UnitMovement.ByUserId)),
        (typeof(Attachment), nameof(Attachment.SignedBy), null),
        (typeof(AiCall), nameof(AiCall.UserName), nameof(AiCall.UserId)),
        (typeof(AiDiagnosis), nameof(AiDiagnosis.CreatedByName), nameof(AiDiagnosis.CreatedById)),
        (typeof(ApiKey), nameof(ApiKey.CreatedByName), nameof(ApiKey.CreatedById)),
        (typeof(FourC.Cmms.Core.Imports.ImportJob), nameof(FourC.Cmms.Core.Imports.ImportJob.UserName), nameof(FourC.Cmms.Core.Imports.ImportJob.UserId)),
        // 0.30.0: who started and signed off an access review (the signed copy is frozen with its own fingerprint, but a person who leaves can still be anonymised).
        (typeof(AccessReview), nameof(AccessReview.StartedByName), nameof(AccessReview.StartedById)),
        (typeof(AccessReview), nameof(AccessReview.SignedOffByName), nameof(AccessReview.SignedOffById)),
        // A client administrator's name, or "CWorks" when an operator asked from the console (0.29.4).
        (typeof(FourC.Cmms.Core.Platform.OrganizationExport), nameof(FourC.Cmms.Core.Platform.OrganizationExport.RequestedBy), null),
    ];

    /// <summary>
    /// Columns that look like a name copy but aren't one to replace here: the activity log's own user name (rewritten with
    /// the log), the sign-in's user name (replaced when the account is closed), an outside contractor's person, and the names of
    /// CWorks operators on the console's deletion records (0.29.4), which belong to no organization's people.
    /// </summary>
    public static readonly IReadOnlyList<(Type Entity, string Property)> NotPeople =
    [
        (typeof(AuditEntry), nameof(AuditEntry.UserName)),
        (typeof(AppUser), nameof(AppUser.UserName)),
        (typeof(AppUser), nameof(AppUser.NormalizedUserName)),
        (typeof(WorkOrderContractor), nameof(WorkOrderContractor.PersonName)),
        // 0.41.0: the body that issued a qualification (a ministry, a training company), not a person of the organization; the anonymise run clears it
        // from the person's own records.
        (typeof(EmployeeQualification), nameof(EmployeeQualification.IssuedBy)),
        (typeof(FourC.Cmms.Core.Platform.ClientDeletion), nameof(FourC.Cmms.Core.Platform.ClientDeletion.DeletedBy)),
        (typeof(FourC.Cmms.Core.Platform.ClientDeletion), nameof(FourC.Cmms.Core.Platform.ClientDeletion.IrelandPurgedBy)),
        // 0.29.7: CWorks operators' names on the console's 4CSQL backups and jobs, not the client's people.
        (typeof(FourC.Cmms.Core.Imports.LegacyBackup), nameof(FourC.Cmms.Core.Imports.LegacyBackup.UploadedBy)),
        (typeof(FourC.Cmms.Core.Imports.LegacyImportJob), nameof(FourC.Cmms.Core.Imports.LegacyImportJob.StartedBy)),
        // 0.45.0: the operators on the live link (who saved it, who started shadow sync).
        (typeof(FourC.Cmms.Core.Imports.LegacyLink), nameof(FourC.Cmms.Core.Imports.LegacyLink.SavedBy)),
        (typeof(FourC.Cmms.Core.Imports.LegacyLink), nameof(FourC.Cmms.Core.Imports.LegacyLink.ShadowStartedByName)),
    ];
}
