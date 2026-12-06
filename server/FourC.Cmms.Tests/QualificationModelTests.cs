using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.41.0 Task 1: the qualification, crew type and tool tables, the rules the database keeps, the new columns' empty starts, and where the guards sit.</summary>
public class QualificationModelTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    [Fact]
    public void New_enum_values()
    {
        Assert.Equal(1, (int)QualificationKind.Licence);
        Assert.Equal(2, (int)QualificationKind.Certificate);
        Assert.Equal(3, (int)QualificationKind.Training);
    }

    [SkippableFact]
    public async Task One_open_checkout_per_unit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var (part, store, person) = await SeedAsync(o);

        // Two open checkouts of one unit: the second is refused.
        var unit = await UnitAsync(o, part);
        await InTenantAsync(o.Tenant, async db => { db.ToolCheckouts.Add(Checkout(o, unit, part, store, person)); return await db.SaveChangesAsync(); });
        await Assert.ThrowsAsync<DbUpdateException>(() => InTenantAsync(o.Tenant, async db =>
        {
            db.ToolCheckouts.Add(Checkout(o, unit, part, store, person));
            return await db.SaveChangesAsync();
        }));

        // A returned checkout and an open one of the same unit sit side by side.
        var returned = await UnitAsync(o, part);
        await InTenantAsync(o.Tenant, async db =>
        {
            var back = Checkout(o, returned, part, store, person);
            back.ReturnedAt = DateTimeOffset.UtcNow; back.ReturnedById = o.AdminId; back.ReturnedByName = "Admin"; back.Hours = 1.5m;
            db.ToolCheckouts.AddRange(back, Checkout(o, returned, part, store, person));
            return await db.SaveChangesAsync();
        });

        // So do a lost one and an open one.
        var lost = await UnitAsync(o, part);
        await InTenantAsync(o.Tenant, async db =>
        {
            var gone = Checkout(o, lost, part, store, person);
            gone.LostAt = DateTimeOffset.UtcNow;
            db.ToolCheckouts.AddRange(gone, Checkout(o, lost, part, store, person));
            return await db.SaveChangesAsync();
        });
        Assert.Equal(5, await DbAsync(fx, db => db.ToolCheckouts.IgnoreQueryFilters().CountAsync(c => c.TenantId == o.Tenant)));
    }

    [SkippableFact]
    public async Task A_checkout_needs_a_person_or_a_job()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var (part, store, person) = await SeedAsync(o);
        var unit = await UnitAsync(o, part);

        await Assert.ThrowsAsync<DbUpdateException>(() => InTenantAsync(o.Tenant, async db =>
        {
            db.ToolCheckouts.Add(Checkout(o, unit, part, store, null));
            return await db.SaveChangesAsync();
        }));

        // A person alone, and a job alone, each save.
        var wo = await WorkOrderAsync(o);
        await InTenantAsync(o.Tenant, async db =>
        {
            db.ToolCheckouts.Add(Checkout(o, unit, part, store, person));
            db.ToolCheckouts.Add(Checkout(o, await UnitAsync(o, part), part, store, null, wo));
            return await db.SaveChangesAsync();
        });
    }

    [SkippableFact]
    public async Task Codes_are_unique_among_live_rows()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);

        async Task<Guid> AddQualification() => await InTenantAsync(o.Tenant, async db =>
        {
            var q = new Qualification { TenantId = o.Tenant, Code = "ELIC", Name = "Electrical licence", Kind = QualificationKind.Licence };
            db.Qualifications.Add(q);
            await db.SaveChangesAsync();
            return q.Id;
        });
        var first = await AddQualification();
        await Assert.ThrowsAsync<DbUpdateException>(AddQualification);
        await InTenantAsync(o.Tenant, async db =>
        {
            db.Qualifications.Remove(await db.Qualifications.SingleAsync(q => q.Id == first));
            return await db.SaveChangesAsync();
        });
        await AddQualification();

        async Task<Guid> AddCrewType() => await InTenantAsync(o.Tenant, async db =>
        {
            var t = new CrewType { TenantId = o.Tenant, Code = "ELEC", Name = "Electrical crew" };
            db.CrewTypes.Add(t);
            await db.SaveChangesAsync();
            return t.Id;
        });
        var crew = await AddCrewType();
        await Assert.ThrowsAsync<DbUpdateException>(AddCrewType);
        await InTenantAsync(o.Tenant, async db =>
        {
            db.CrewTypes.Remove(await db.CrewTypes.SingleAsync(t => t.Id == crew));
            return await db.SaveChangesAsync();
        });
        await AddCrewType();
    }

    [SkippableFact]
    public async Task A_tool_cost_line_belongs_to_one_checkout()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var wo = await WorkOrderAsync(o);
        var checkout = Guid.NewGuid(); // no foreign key: a charge can outlive a checkout's row

        await Assert.ThrowsAsync<DbUpdateException>(() => InTenantAsync(o.Tenant, async db =>
        {
            db.WorkOrderCosts.AddRange(Cost(o, wo, checkout), Cost(o, wo, checkout));
            return await db.SaveChangesAsync();
        }));
        await InTenantAsync(o.Tenant, async db =>
        {
            db.WorkOrderCosts.AddRange(Cost(o, wo, null), Cost(o, wo, null), Cost(o, wo, checkout));
            return await db.SaveChangesAsync();
        });
        Assert.Equal(3, await DbAsync(fx, db => db.WorkOrderCosts.IgnoreQueryFilters().CountAsync(c => c.TenantId == o.Tenant && c.WorkOrderId == wo)));
    }

    [SkippableFact]
    public async Task New_columns_start_empty()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        Assert.Null(new PmTask { Code = "T", Name = "T" }.QualificationIds);
        Assert.Empty(new PmTask { Code = "T", Name = "T" }.Tools);
        Assert.False(new PmSchedule { Code = "P", Name = "P" }.AddTeamMembers);
        Assert.Null(new WorkOrder { Number = "W", Title = "W" }.QualificationIds);
        Assert.Null(new PermitType { Code = "C", Name = "N" }.QualificationIds);

        var o = await OrgAsync(fx, emailOn: false);
        var wo = await WorkOrderAsync(o);
        await InTenantAsync(o.Tenant, async db =>
        {
            var type = new PermitType { TenantId = o.Tenant, Code = "QHW", Name = "Hot work", MaxValidityHours = 8 };
            var template = new PmTask { TenantId = o.Tenant, Code = "TPL", Name = "Template" };
            var team = new Team { TenantId = o.Tenant, Code = "TM", Name = "Team" };
            var part = new Part { TenantId = o.Tenant, PartNumber = "P-1", Name = "Part", UnitOfMeasure = "ea" };
            var schedule = new PmSchedule { TenantId = o.Tenant, Code = "PM-Q", Name = "Schedule", SiteId = o.Site, PmTaskId = template.Id, StartDate = Today };
            db.AddRange(type, template, team, part, schedule);
            await db.SaveChangesAsync();
            return 0;
        });
        await InTenantAsync(o.Tenant, async db =>
        {
            Assert.Null((await db.WorkOrders.AsNoTracking().SingleAsync(w => w.Id == wo)).QualificationIds);
            Assert.Null((await db.PermitTypes.AsNoTracking().SingleAsync(t => t.Code == "QHW")).QualificationIds);
            Assert.Null((await db.PmTasks.AsNoTracking().SingleAsync(t => t.Code == "TPL")).QualificationIds);
            var team = await db.Teams.AsNoTracking().SingleAsync(t => t.Code == "TM");
            Assert.Null(team.LeadEmployeeId);
            Assert.Null(team.CrewTypeId);
            var part = await db.Parts.AsNoTracking().SingleAsync(p => p.PartNumber == "P-1");
            Assert.False(part.IsTool);
            Assert.Null(part.ToolRate);
            Assert.False((await db.PmSchedules.AsNoTracking().SingleAsync(x => x.Code == "PM-Q")).AddTeamMembers); // saved and read back
            return 0;
        });
    }

    [Fact]
    public void Guards_are_placed()
    {
        Assert.Equal("PmTask", AuditScope.ParentTypeOf(typeof(PmTaskTool)));
        Assert.Equal("WorkOrder", AuditScope.ParentTypeOf(typeof(WorkOrderTool)));
        foreach (var t in new[] { typeof(Qualification), typeof(EmployeeQualification), typeof(CrewType), typeof(ToolCheckout), typeof(PmTaskTool), typeof(WorkOrderTool) })
            Assert.True(AuditScope.IsRecorded(t), $"{t.Name} is recorded");
        Assert.Contains("ToolCheckout", ActivitySites.Own);
        Assert.DoesNotContain("Qualification", ActivitySites.Own);
        Assert.DoesNotContain("CrewType", ActivitySites.Own);
        Assert.DoesNotContain("EmployeeQualification", ActivitySites.Own);
        Assert.Contains((typeof(ToolCheckout), nameof(ToolCheckout.OutByName), (string?)nameof(ToolCheckout.OutById)), NameColumns.All);
        Assert.Contains((typeof(ToolCheckout), nameof(ToolCheckout.ReturnedByName), (string?)nameof(ToolCheckout.ReturnedById)), NameColumns.All);
    }

    [SkippableFact]
    public async Task Work_order_tools_are_audited()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        Assert.True(typeof(IAuditable).IsAssignableFrom(typeof(WorkOrderTool)));
        var o = await OrgAsync(fx, emailOn: false);
        var (part, store, _) = await SeedAsync(o);
        var wo = await WorkOrderAsync(o);
        await InTenantAsync(o.Tenant, async db =>
        {
            var line = new WorkOrderTool { TenantId = o.Tenant, WorkOrderId = wo, PartId = part, StoreId = store, Quantity = 1, Sequence = 1 };
            db.WorkOrderTools.Add(line);
            await db.SaveChangesAsync();
            Assert.NotEqual(default, line.CreatedAt);
            Assert.Null(line.UpdatedAt);
            line.Quantity = 2;
            await db.SaveChangesAsync();
            Assert.NotNull(line.UpdatedAt);
            return 0;
        });
    }

    [Fact]
    public void No_new_permission()
    {
        Assert.DoesNotContain(Permissions.All, p => p.Code.Contains("qualif", StringComparison.OrdinalIgnoreCase)
            || p.Code.Contains("crew", StringComparison.OrdinalIgnoreCase) || p.Code.Contains("tool", StringComparison.OrdinalIgnoreCase));
        var expected = TenantProvisioning.DefaultRoles.Where(r => r.Name is "Technician" or "Viewer").SelectMany(r => r.Permissions).ToHashSet();
        Assert.Equal(expected, Seats.TechnicianPermissions.ToHashSet());
        Assert.DoesNotContain(Seats.TechnicianPermissions, c => c.Contains("qualif", StringComparison.OrdinalIgnoreCase)
            || c.Contains("crew", StringComparison.OrdinalIgnoreCase) || c.Contains("tool", StringComparison.OrdinalIgnoreCase));
    }

    // ---------------- Helpers ----------------

    private Task<Guid> WorkOrderAsync(Loop.Org o) => InTenantAsync(o.Tenant, async db =>
    {
        var w = new WorkOrder { TenantId = o.Tenant, Number = $"WO-{Guid.NewGuid():N}"[..14], Title = "Check the pump", SiteId = o.Site };
        db.WorkOrders.Add(w);
        await db.SaveChangesAsync();
        return w.Id;
    });

    private Task<(Guid Part, Guid Store, Guid Person)> SeedAsync(Loop.Org o) => InTenantAsync(o.Tenant, async db =>
    {
        var part = new Part { TenantId = o.Tenant, PartNumber = $"TL-{Guid.NewGuid():N}"[..12], Name = "Torque wrench", UnitOfMeasure = "ea", IsSerialTracked = true };
        var store = new Store { TenantId = o.Tenant, Code = $"ST{Guid.NewGuid():N}"[..8], Name = "Crib", SiteId = o.Site };
        var person = new Employee { TenantId = o.Tenant, Code = $"E{Guid.NewGuid():N}"[..8], FullName = "Ali Hassan" };
        db.AddRange(part, store, person);
        await db.SaveChangesAsync();
        return (part.Id, store.Id, person.Id);
    });

    private Task<Guid> UnitAsync(Loop.Org o, Guid part) => InTenantAsync(o.Tenant, async db =>
    {
        var a = new Asset { TenantId = o.Tenant, AssetNumber = $"U-{Guid.NewGuid():N}"[..14], Name = "Torque wrench unit", SiteId = o.Site, PartId = part, SerialNumber = Guid.NewGuid().ToString("N")[..8] };
        db.Assets.Add(a);
        await db.SaveChangesAsync();
        return a.Id;
    });

    private static ToolCheckout Checkout(Loop.Org o, Guid unit, Guid part, Guid store, Guid? person, Guid? workOrder = null) => new()
    {
        TenantId = o.Tenant, UnitId = unit, PartId = part, StoreId = store, SiteId = o.Site, EmployeeId = person, WorkOrderId = workOrder,
        OutAt = DateTimeOffset.UtcNow, OutById = o.AdminId, OutByName = "Admin", DueBackAt = DateTimeOffset.UtcNow.AddHours(8), Rate = 5m,
    };

    private static WorkOrderCost Cost(Loop.Org o, Guid workOrder, Guid? checkout) => new()
    {
        TenantId = o.Tenant, WorkOrderId = workOrder, Description = "Tool: Torque wrench", Quantity = 1.5m, UnitCost = 5m, ToolCheckoutId = checkout,
    };

    private async Task<T> InTenantAsync<T>(Guid tenant, Func<CmmsDbContext, Task<T>> work)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant));
        return await work(db);
    }
}
