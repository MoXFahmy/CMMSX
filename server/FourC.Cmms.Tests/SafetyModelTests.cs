using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net.Http.Json;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.40.0 Task 1: the permit, lock-out and hazard tables, the rules the database keeps, the new permissions and numbers, and where the guards sit.</summary>
public class SafetyModelTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly string[] Codes = [Permissions.PermitsManage, Permissions.PermitsApprove, Permissions.PermitsIssue];

    [Fact]
    public void New_enum_values_are_appended()
    {
        Assert.Equal(5, (int)HoldReason.WaitingForPermit);
        Assert.Equal(8, (int)NumberKind.Permit);
        Assert.Equal(7, (int)AiFeature.SafetyPlan);
        Assert.Equal(6, (int)PermitStatus.Cancelled);
        Assert.Equal(99, (int)EnergyType.Other);
    }

    [Fact]
    public void Permits_permissions_go_to_administrator_and_maintenance_manager_only()
    {
        Assert.Equal(["permits.manage", "permits.approve", "permits.issue"], Codes);
        foreach (var (name, _, permissions) in TenantProvisioning.DefaultRoles)
        {
            var holds = name is "Administrator" or "Maintenance Manager";
            foreach (var code in Codes) Assert.True(permissions.Contains(code) == holds, $"{name} {(holds ? "should" : "should not")} hold {code}");
        }
        foreach (var code in Codes)
        {
            var info = Assert.Single(Permissions.All, p => p.Code == code);
            Assert.Equal("Permits and safety", info.Group);
            Assert.DoesNotContain(code, Seats.TechnicianPermissions);
        }
        Assert.Equal("Set up permit types, hazards, isolation points and safety plans", Permissions.All.Single(p => p.Code == Permissions.PermitsManage).Name);
        Assert.Equal("Approve permits", Permissions.All.Single(p => p.Code == Permissions.PermitsApprove).Name);
        Assert.Equal("Issue, suspend, close and re-issue permits", Permissions.All.Single(p => p.Code == Permissions.PermitsIssue).Name);
    }

    /// <summary>The statement the migration runs on existing organizations adds each code once to the two built-in roles, and to no other.</summary>
    [SkippableFact]
    public async Task Grant_sql_adds_the_permit_codes_once_to_existing_roles()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await DbAsync(fx, async db =>
        {
            foreach (var r in await db.Roles.IgnoreQueryFilters().Where(r => r.TenantId == o.Tenant && (r.Name == "Administrator" || r.Name == "Maintenance Manager")).ToListAsync())
                r.Permissions = [.. r.Permissions.Where(p => !Codes.Contains(p))];
            db.Roles.Add(new Role { TenantId = o.Tenant, Name = "Planner", Permissions = [Permissions.WorkOrdersView] });
            await db.SaveChangesAsync();
            return 0;
        });

        for (var i = 0; i < 2; i++) await DbAsync(fx, db => db.Database.ExecuteSqlRawAsync(PermitsPermission.AppendSql));

        var roles = await DbAsync(fx, db => db.Roles.IgnoreQueryFilters().AsNoTracking().Where(r => r.TenantId == o.Tenant).ToListAsync());
        foreach (var name in new[] { "Administrator", "Maintenance Manager" })
            foreach (var code in Codes) Assert.Equal(1, roles.First(r => r.Name == name).Permissions.Count(p => p == code));
        Assert.Equal([Permissions.WorkOrdersView], roles.First(r => r.Name == "Planner").Permissions);
        Assert.All(roles.Where(r => r.Name is not ("Administrator" or "Maintenance Manager")), r => Assert.Empty(r.Permissions.Intersect(Codes)));
    }

    [SkippableFact]
    public async Task Permit_numbers_are_PTW()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var numbers = await InTenantAsync(o.Tenant, async db =>
        {
            var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == o.Tenant)).Settings;
            var (sequence, prefix) = Numbering.For(settings, null, NumberKind.Permit);
            Assert.Equal("permit", Numbering.KindWords(sequence));
            var made = new List<string>();
            for (var i = 0; i < 2; i++)
                made.Add(await Numbering.NextAsync(db, sequence, prefix, 5,
                    n => db.Permits.AnyAsync(p => p.Number == n),
                    p => db.Permits.Where(x => x.Number.StartsWith(p)).Select(x => x.Number).ToListAsync()));
            return made;
        });
        Assert.Equal(["PTW-00001", "PTW-00002"], numbers);
    }

    [SkippableFact]
    public async Task A_work_order_holds_one_live_permit_per_type()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var wo = await WorkOrderAsync(o);
        var type = await PermitTypeAsync(o.Tenant);

        // Two live (Issued) permits of one type on one work order: the second is refused.
        await InTenantAsync(o.Tenant, async db =>
        {
            db.Permits.Add(NewPermit(o, wo, type, PermitStatus.Issued, "PTW-90001"));
            return await db.SaveChangesAsync();
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => InTenantAsync(o.Tenant, async db =>
        {
            db.Permits.Add(NewPermit(o, wo, type, PermitStatus.Issued, "PTW-90002"));
            return await db.SaveChangesAsync();
        }));

        // A closed permit and a live one of the same type sit side by side.
        var wo2 = await WorkOrderAsync(o);
        await InTenantAsync(o.Tenant, async db =>
        {
            db.Permits.Add(NewPermit(o, wo2, type, PermitStatus.Closed, "PTW-90003"));
            db.Permits.Add(NewPermit(o, wo2, type, PermitStatus.Issued, "PTW-90004"));
            return await db.SaveChangesAsync();
        });
        Assert.Equal(2, await DbAsync(fx, db => db.Permits.IgnoreQueryFilters().CountAsync(p => p.TenantId == o.Tenant && p.WorkOrderId == wo2)));
    }

    [SkippableFact]
    public async Task Plan_items_hold_exactly_one_kind()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var asset = await AssetAsync(o);
        var type = await PermitTypeAsync(o.Tenant);
        var hazard = await InTenantAsync(o.Tenant, async db =>
        {
            var h = new Hazard { TenantId = o.Tenant, Code = "SHOCK", Name = "Electric shock", Precautions = "Isolate and test dead" };
            db.Hazards.Add(h);
            await db.SaveChangesAsync();
            return h.Id;
        });

        // A hazard and a permit type on one item, and an item with neither: both refused.
        await Assert.ThrowsAsync<DbUpdateException>(() => InTenantAsync(o.Tenant, async db =>
        {
            db.AssetSafetyItems.Add(new AssetSafetyItem { TenantId = o.Tenant, AssetId = asset, Sequence = 1, HazardId = hazard, PermitTypeId = type });
            return await db.SaveChangesAsync();
        }));
        await Assert.ThrowsAsync<DbUpdateException>(() => InTenantAsync(o.Tenant, async db =>
        {
            db.AssetSafetyItems.Add(new AssetSafetyItem { TenantId = o.Tenant, AssetId = asset, Sequence = 2 });
            return await db.SaveChangesAsync();
        }));

        // One of each kind on its own saves.
        await InTenantAsync(o.Tenant, async db =>
        {
            db.AssetSafetyItems.Add(new AssetSafetyItem { TenantId = o.Tenant, AssetId = asset, Sequence = 3, HazardId = hazard });
            db.AssetSafetyItems.Add(new AssetSafetyItem { TenantId = o.Tenant, AssetId = asset, Sequence = 4, PermitTypeId = type });
            return await db.SaveChangesAsync();
        });
        Assert.Equal(2, await DbAsync(fx, db => db.AssetSafetyItems.IgnoreQueryFilters().CountAsync(i => i.TenantId == o.Tenant)));
    }

    [SkippableFact]
    public async Task A_point_is_on_a_work_order_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var wo = await WorkOrderAsync(o);
        var point = await InTenantAsync(o.Tenant, async db =>
        {
            var p = new IsolationPoint
            {
                TenantId = o.Tenant, SiteId = o.Site, Code = "MCC-1-B4", Where = "Breaker 4, MCC-1",
                EnergyType = EnergyType.Electrical, LockType = LockType.BreakerLock, VerifyMethod = VerifyMethod.TryStart,
            };
            db.IsolationPoints.Add(p);
            await db.SaveChangesAsync();
            return p;
        });
        await InTenantAsync(o.Tenant, async db =>
        {
            db.WorkOrderIsolations.Add(Row(o.Tenant, wo, point));
            return await db.SaveChangesAsync();
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => InTenantAsync(o.Tenant, async db =>
        {
            db.WorkOrderIsolations.Add(Row(o.Tenant, wo, point));
            return await db.SaveChangesAsync();
        }));
        Assert.Equal(1, await DbAsync(fx, db => db.WorkOrderIsolations.IgnoreQueryFilters().CountAsync(r => r.TenantId == o.Tenant)));
    }

    [Fact]
    public void Guards_are_placed()
    {
        Assert.Equal("PmTask", AuditScope.ParentTypeOf(typeof(PmTaskSafetyItem)));
        Assert.Equal("Asset", AuditScope.ParentTypeOf(typeof(AssetSafetyItem)));
        Assert.Equal("WorkOrder", AuditScope.ParentTypeOf(typeof(WorkOrderPermitRequirement)));
        Assert.Equal("WorkOrder", AuditScope.ParentTypeOf(typeof(WorkOrderIsolation)));
        Assert.Equal("Permit", AuditScope.ParentTypeOf(typeof(PermitGasTest)));
        Assert.Equal("Permit", AuditScope.ParentTypeOf(typeof(PermitSignature)));
        foreach (var t in new[] { typeof(Hazard), typeof(PermitType), typeof(IsolationPoint), typeof(Permit) })
            Assert.True(AuditScope.IsRecorded(t), $"{t.Name} is recorded");
        Assert.Contains("Permit", ActivitySites.Parents);
        Assert.Contains("IsolationPoint", ActivitySites.Own);
        Assert.DoesNotContain("Hazard", ActivitySites.Own);
        Assert.DoesNotContain("PermitType", ActivitySites.Own);
        Assert.Contains((typeof(Permit), nameof(Permit.HolderName), (string?)null), NameColumns.All);
        Assert.Contains((typeof(WorkOrderIsolation), nameof(WorkOrderIsolation.AppliedByName), (string?)nameof(WorkOrderIsolation.AppliedById)), NameColumns.All);
    }

    // ---------------- Helpers ----------------

    private static async Task<Guid> WorkOrderAsync(Loop.Org o) =>
        Id(await Ok(await o.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Replace pump seal", siteId = o.Site, type = "Corrective", priority = "Low" })));

    private static async Task<Guid> AssetAsync(Loop.Org o) =>
        Id(await Ok(await o.Admin.PostAsJsonAsync("/api/assets", new { name = "Pump P-101", siteId = o.Site, status = "Active", criticality = "High", warrantyType = "None" })));

    private Task<Guid> PermitTypeAsync(Guid tenant) => InTenantAsync(tenant, async db =>
    {
        var t = new PermitType { TenantId = tenant, Code = $"HW{Guid.NewGuid():N}"[..10], Name = "Hot work", MaxValidityHours = 8 };
        db.PermitTypes.Add(t);
        await db.SaveChangesAsync();
        return t.Id;
    });

    private static Permit NewPermit(Loop.Org o, Guid workOrder, Guid type, PermitStatus status, string number) => new()
    {
        TenantId = o.Tenant, Number = number, WorkOrderId = workOrder, SiteId = o.Site, PermitTypeId = type, Status = status, Round = 1,
        Description = "Weld bracket", RequestedAt = DateTimeOffset.UtcNow, RequestedByName = "Admin", HolderName = "Ahmed",
    };

    private static WorkOrderIsolation Row(Guid tenant, Guid workOrder, IsolationPoint point) => new()
    {
        TenantId = tenant, WorkOrderId = workOrder, IsolationPointId = point.Id, Source = SafetySource.Added, Sequence = 1,
        Code = point.Code, Where = point.Where, EnergyType = point.EnergyType, LockType = point.LockType, VerifyMethod = point.VerifyMethod,
    };

    private async Task<T> InTenantAsync<T>(Guid tenant, Func<CmmsDbContext, Task<T>> work)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant));
        return await work(db);
    }
}
