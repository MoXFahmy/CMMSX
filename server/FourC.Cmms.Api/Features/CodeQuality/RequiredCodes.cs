using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Core.Work;

namespace FourC.Cmms.Api.Features.CodeQuality;

/// <summary>Which codes completing work needs (0.31.0): the organization's rule, and what a job is still missing under it.</summary>
public static class RequiredCodes
{
    public const string NeedSymptom = "Choose a symptom for this work.";
    public const string NeedBreakdownCause = "Choose a cause for breakdown work.";
    public const string NeedCause = "Choose a cause for this work.";
    public const string NeedRemedy = "Choose a remedy for this work.";

    /// <summary>The organization's rule; an organization that never saved one gets what its older "cause on breakdowns" flag says.</summary>
    public static RequiredCodesSetting Effective(TenantSettings s) => s.RequiredCodes ?? new RequiredCodesSetting
    {
        Cause = s.RequireFailureCodeForBreakdowns,
        WorkTypes = s.RequireFailureCodeForBreakdowns ? [WorkType.Breakdown] : [],
    };

    /// <summary>The fields (as the web and phone name them) that must still be filled, with their messages; empty when the rule doesn't apply or all are set.</summary>
    public static List<(string Field, string Message)> Missing(RequiredCodesSetting r, WorkType type, bool assetWasDown, Guid? symptomId, Guid? causeId, Guid? remedyId)
    {
        var missing = new List<(string Field, string Message)>();
        if (!r.WorkTypes.Contains(type) && !(r.WhenAssetWasDown && assetWasDown)) return missing;
        if (r.Symptom && symptomId is null) missing.Add(("symptomId", NeedSymptom));
        if (r.Cause && causeId is null) missing.Add(("failureCodeId", type == WorkType.Breakdown ? NeedBreakdownCause : NeedCause));
        if (r.Remedy && remedyId is null) missing.Add(("remedyId", NeedRemedy));
        return missing;
    }
}
