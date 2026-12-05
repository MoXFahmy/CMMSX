using FourC.Cmms.Core.Safety;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.40.0 test rig: safety rows written straight to the database (the permit and lock-out screens come in later tasks). The context sees
/// every organization, so each row is given its work order's organization by hand.
/// </summary>
public static class SafetyRig
{
    private sealed record Owner(Guid TenantId, Guid SiteId);

    private static Task<Owner> OwnerAsync(ApiFixture fx, Guid workOrderId) =>
        DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == workOrderId).Select(w => new Owner(w.TenantId, w.SiteId)).SingleAsync());

    private static Task<Guid> TypeAsync(ApiFixture fx, Guid tenant, string typeCode) =>
        DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == tenant && t.Code == typeCode && !t.IsDeleted).Select(t => t.Id).SingleAsync());

    /// <summary>The work order requires the organization's permit type <paramref name="typeCode"/> (a standard one such as "HOT").</summary>
    public static async Task RequireAsync(ApiFixture fx, Guid workOrderId, string typeCode)
    {
        var owner = await OwnerAsync(fx, workOrderId);
        var type = await TypeAsync(fx, owner.TenantId, typeCode);
        await DbAsync(fx, async db =>
        {
            db.WorkOrderPermitRequirements.Add(new WorkOrderPermitRequirement { TenantId = owner.TenantId, WorkOrderId = workOrderId, PermitTypeId = type, Source = SafetySource.Added });
            return await db.SaveChangesAsync();
        });
    }

    /// <summary>A permit of type <paramref name="typeCode"/> on the work order; numbered PTW-00001, PTW-00002… in its organization unless given.</summary>
    public static async Task<Guid> PermitAsync(ApiFixture fx, Guid workOrderId, string typeCode, PermitStatus status, DateTimeOffset? issuedAt = null,
        DateTimeOffset? validTo = null, string? number = null)
    {
        var owner = await OwnerAsync(fx, workOrderId);
        var type = await TypeAsync(fx, owner.TenantId, typeCode);
        return await DbAsync(fx, async db =>
        {
            var count = await db.Permits.IgnoreQueryFilters().CountAsync(p => p.TenantId == owner.TenantId);
            var permit = new Permit
            {
                TenantId = owner.TenantId, Number = number ?? $"PTW-{count + 1:D5}", WorkOrderId = workOrderId, SiteId = owner.SiteId, PermitTypeId = type, Status = status,
                Round = 1, RequestedAt = (issuedAt ?? DateTimeOffset.UtcNow).AddHours(-1), RequestedByName = "Rig",
                IssuedAt = issuedAt, FirstIssuedAt = issuedAt, ValidTo = validTo, IssuedByName = issuedAt is null ? null : "Rig",
            };
            db.Permits.Add(permit);
            await db.SaveChangesAsync();
            return permit.Id;
        });
    }

    /// <summary>An isolation point of the site, named by <paramref name="code"/>.</summary>
    public static Task<Guid> PointAsync(ApiFixture fx, Guid siteId, string code, Guid? assetId = null) =>
        DbAsync(fx, async db =>
        {
            var tenant = await db.Sites.IgnoreQueryFilters().Where(s => s.Id == siteId).Select(s => s.TenantId).SingleAsync();
            var point = new IsolationPoint
            {
                TenantId = tenant, SiteId = siteId, AssetId = assetId, Code = code, Where = $"Panel {code}", EnergyType = EnergyType.Electrical, LockType = LockType.BreakerLock, VerifyMethod = VerifyMethod.TryStart,
            };
            db.IsolationPoints.Add(point);
            await db.SaveChangesAsync();
            return point.Id;
        });

    /// <summary>A lock-out row on the work order (with its own point on the work order's site), at the given steps of its cycle.</summary>
    public static async Task<Guid> IsolationAsync(ApiFixture fx, Guid workOrderId, string code, DateTimeOffset? applied = null, DateTimeOffset? verified = null,
        DateTimeOffset? removed = null, DateTimeOffset? signedOff = null)
    {
        var owner = await OwnerAsync(fx, workOrderId);
        // A point's code is unique on its site: the same code on two work orders shares the point.
        var point = await DbAsync(fx, db => db.IsolationPoints.IgnoreQueryFilters()
            .Where(p => p.TenantId == owner.TenantId && p.SiteId == owner.SiteId && p.Code == code && !p.IsDeleted).Select(p => (Guid?)p.Id).FirstOrDefaultAsync())
            ?? await PointAsync(fx, owner.SiteId, code);
        return await DbAsync(fx, async db =>
        {
            var sequence = await db.WorkOrderIsolations.IgnoreQueryFilters().CountAsync(i => i.WorkOrderId == workOrderId) + 1;
            var row = new WorkOrderIsolation
            {
                TenantId = owner.TenantId, WorkOrderId = workOrderId, IsolationPointId = point, Source = SafetySource.Added, Sequence = sequence, Code = code, Where = $"Panel {code}",
                EnergyType = EnergyType.Electrical, LockType = LockType.BreakerLock, VerifyMethod = VerifyMethod.TryStart,
                AppliedAt = applied, AppliedByName = applied is null ? null : "Rig", VerifiedAt = verified, VerifiedByName = verified is null ? null : "Rig",
                RemovedAt = removed, RemovedByName = removed is null ? null : "Rig", SignedOffAt = signedOff, SignedOffByName = signedOff is null ? null : "Rig",
            };
            db.WorkOrderIsolations.Add(row);
            await db.SaveChangesAsync();
            return row.Id;
        });
    }

    /// <summary>True when the organization has no row in the seven work tables of 0.40.0 and no checklist step names a hazard.</summary>
    public static Task<bool> WorkTablesEmptyAsync(ApiFixture fx, Guid tenant) =>
        DbAsync(fx, async db =>
            !await db.WorkOrderPermitRequirements.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant)
            && !await db.WorkOrderIsolations.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant)
            && !await db.Permits.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant)
            && !await db.PermitGasTests.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant)
            && !await db.PermitSignatures.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant)
            && !await db.PmTaskSafetyItems.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant)
            && !await db.AssetSafetyItems.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant)
            && !await db.WorkOrderTasks.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant && x.HazardId != null));
}
