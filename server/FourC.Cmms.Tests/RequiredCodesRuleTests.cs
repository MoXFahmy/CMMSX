using FourC.Cmms.Api.Features.CodeQuality;
using FourC.Cmms.Core.Tenancy;
using FourC.Cmms.Core.Work;

namespace FourC.Cmms.Tests;

/// <summary>Which codes completing work needs (0.31.0), without a database.</summary>
public class RequiredCodesRuleTests
{
    private static readonly Guid Some = Guid.NewGuid();

    [Fact]
    public void Effective_follows_the_old_flag()
    {
        var off = RequiredCodes.Effective(new TenantSettings { RequireFailureCodeForBreakdowns = false });
        Assert.Equal((false, false, false, false), (off.Symptom, off.Cause, off.Remedy, off.WhenAssetWasDown));
        Assert.Empty(off.WorkTypes);

        var on = RequiredCodes.Effective(new TenantSettings { RequireFailureCodeForBreakdowns = true });
        Assert.Equal((false, true, false), (on.Symptom, on.Cause, on.Remedy));
        Assert.Equal([WorkType.Breakdown], on.WorkTypes);

        var own = new RequiredCodesSetting { Symptom = true, WorkTypes = [WorkType.Corrective] };
        Assert.Same(own, RequiredCodes.Effective(new TenantSettings { RequireFailureCodeForBreakdowns = true, RequiredCodes = own }));
    }

    [Fact]
    public void Missing_lists_each_required_code()
    {
        var all = new RequiredCodesSetting { Symptom = true, Cause = true, Remedy = true, WorkTypes = [WorkType.Corrective] };
        Assert.Equal(
            [("symptomId", "Choose a symptom for this work."), ("failureCodeId", "Choose a cause for this work."), ("remedyId", "Choose a remedy for this work.")],
            RequiredCodes.Missing(all, WorkType.Corrective, false, null, null, null));
        Assert.Equal([("remedyId", "Choose a remedy for this work.")], RequiredCodes.Missing(all, WorkType.Corrective, false, Some, Some, null));
        Assert.Empty(RequiredCodes.Missing(all, WorkType.Corrective, false, Some, Some, Some));
        // Breakdown work keeps the older wording for its cause.
        var breakdown = new RequiredCodesSetting { Cause = true, WorkTypes = [WorkType.Breakdown] };
        Assert.Equal([("failureCodeId", "Choose a cause for breakdown work.")], RequiredCodes.Missing(breakdown, WorkType.Breakdown, false, null, null, null));
    }

    [Fact]
    public void Asset_down_applies_to_any_type()
    {
        var r = new RequiredCodesSetting { Cause = true, WhenAssetWasDown = true };
        Assert.Single(RequiredCodes.Missing(r, WorkType.Preventive, true, null, null, null));
        Assert.Empty(RequiredCodes.Missing(r, WorkType.Preventive, false, null, null, null));
        Assert.Empty(RequiredCodes.Missing(new RequiredCodesSetting { Cause = true }, WorkType.Preventive, true, null, null, null));
    }

    [Fact]
    public void Not_required_type_passes()
    {
        var r = new RequiredCodesSetting { Symptom = true, Cause = true, Remedy = true, WorkTypes = [WorkType.Breakdown] };
        Assert.Empty(RequiredCodes.Missing(r, WorkType.Corrective, false, null, null, null));
    }
}
