using System.Net;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Ai;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Auditing;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Pm;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net.Http.Json;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.39.0 Task 1: the failure mode tables, the RPN and rating rules the database keeps, the audit placement, the new permission and AI features, and what deleting a template unlinks.</summary>
public class FmeaModelTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    // ---------------- The database's own rules ----------------

    [SkippableFact]
    public async Task Rpn_is_computed_by_sql()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var mode = await InTenantAsync(o.Tenant, async db =>
        {
            var m = Mode(o.Tenant, category, severity: 9, occurrence: 7, detection: 4);
            db.FailureModes.Add(m);
            await db.SaveChangesAsync();
            return m.Id;
        });
        var stored = await DbAsync(fx, db => db.FailureModes.IgnoreQueryFilters().AsNoTracking().SingleAsync(m => m.Id == mode));
        Assert.Equal(252, stored.Rpn);
    }

    [SkippableFact]
    public async Task Ratings_outside_1_to_10_are_refused_by_the_database()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        foreach (var severity in new byte[] { 0, 11 })
            await Assert.ThrowsAsync<DbUpdateException>(() => InTenantAsync(o.Tenant, async db =>
            {
                db.FailureModes.Add(Mode(o.Tenant, category, severity: severity, occurrence: 5, detection: 5));
                return await db.SaveChangesAsync();
            }));
        // Occurrence and detection are held to the same range.
        await Assert.ThrowsAsync<DbUpdateException>(() => InTenantAsync(o.Tenant, async db =>
        {
            db.FailureModes.Add(Mode(o.Tenant, category, severity: 5, occurrence: 0, detection: 5));
            return await db.SaveChangesAsync();
        }));
        await Assert.ThrowsAsync<DbUpdateException>(() => InTenantAsync(o.Tenant, async db =>
        {
            db.FailureModes.Add(Mode(o.Tenant, category, severity: 5, occurrence: 5, detection: 11));
            return await db.SaveChangesAsync();
        }));
        Assert.Equal(0, await DbAsync(fx, db => db.FailureModes.IgnoreQueryFilters().CountAsync(m => m.TenantId == o.Tenant)));
    }

    [SkippableFact]
    public async Task A_cause_code_is_linked_once_per_mode()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        var (mode, code) = await InTenantAsync(o.Tenant, async db =>
        {
            var c = new FailureCode { TenantId = o.Tenant, Code = "BRG", Name = "Bearing wear" };
            var m = Mode(o.Tenant, category, 6, 5, 4);
            m.Codes.Add(new FailureModeCode { TenantId = o.Tenant, FailureCodeId = c.Id });
            db.FailureCodes.Add(c);
            db.FailureModes.Add(m);
            await db.SaveChangesAsync();
            return (m.Id, c.Id);
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => InTenantAsync(o.Tenant, async db =>
        {
            db.FailureModeCodes.Add(new FailureModeCode { TenantId = o.Tenant, FailureModeId = mode, FailureCodeId = code });
            return await db.SaveChangesAsync();
        }));
        Assert.Equal(1, await DbAsync(fx, db => db.FailureModeCodes.IgnoreQueryFilters().CountAsync(x => x.FailureModeId == mode)));
    }

    // ---------------- The activity log ----------------

    [SkippableFact]
    public async Task Failure_modes_are_audited_with_codes_and_tasks_as_children()
    {
        Assert.Equal("FailureMode", AuditScope.ParentTypeOf(typeof(FailureModeTask)));
        Assert.Equal("FailureMode", AuditScope.ParentTypeOf(typeof(FailureModeCode)));
        Assert.True(AuditScope.IsRecorded(typeof(FailureMode)));
        Assert.True(AuditScope.IsRecorded(typeof(FailureModeTask)));
        Assert.True(AuditScope.IsRecorded(typeof(FailureModeCode)));
        Assert.True(AuditScope.IsRecorded(typeof(FmeaProposal)));
        Assert.False(AuditScope.IsRecorded(typeof(FmeaProposalItem)));
        var m = Guid.NewGuid();
        Assert.Equal(("FailureMode", m), AuditScope.ParentOf(new FailureModeTask { FailureModeId = m, Description = "Check" }));
        Assert.Equal(("FailureMode", m), AuditScope.ParentOf(new FailureModeCode { FailureModeId = m }));

        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant);
        const string marker = "FMEA-ANSWER-MARKER-7713";
        var proposal = await InTenantAsync(o.Tenant, async db =>
        {
            var p = new FmeaProposal { TenantId = o.Tenant, AssetCategoryId = category, Kind = FmeaProposalKind.Draft, Status = FmeaProposalStatus.Queued, RequestedByName = "Admin" };
            db.FmeaProposals.Add(p);
            await db.SaveChangesAsync();
            return p.Id;
        });
        await InTenantAsync(o.Tenant, async db =>
        {
            var p = await db.FmeaProposals.SingleAsync(x => x.Id == proposal);
            p.AnswerJson = $$"""{"modes":[{"name":"{{marker}}"}]}""";
            return await db.SaveChangesAsync();
        });
        Assert.Contains(marker, await DbAsync(fx, db => db.FmeaProposals.IgnoreQueryFilters().Where(x => x.Id == proposal).Select(x => x.AnswerJson).SingleAsync()));
        var entries = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == o.Tenant && a.EntityType == nameof(FmeaProposal)).ToListAsync());
        Assert.Contains(entries, e => e.EntityId == proposal && e.Action == "Created"); // the proposal itself is recorded
        Assert.DoesNotContain(entries, e => (e.Changes ?? "").Contains(marker) || (e.Changes ?? "").Contains(nameof(FmeaProposal.AnswerJson)));
    }

    [SkippableFact]
    public async Task Activity_labels_name_modes_and_proposals_by_their_category()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var category = await CategoryAsync(o.Tenant, "PMP");
        var (mode, draft, manual) = await InTenantAsync(o.Tenant, async db =>
        {
            var m = Mode(o.Tenant, category, 5, 5, 5);
            var d = new FmeaProposal { TenantId = o.Tenant, AssetCategoryId = category, Kind = FmeaProposalKind.Draft, Status = FmeaProposalStatus.Ready };
            var r = new FmeaProposal { TenantId = o.Tenant, AssetCategoryId = category, Kind = FmeaProposalKind.Manual, Status = FmeaProposalStatus.Queued };
            db.AddRange(m, d, r);
            await db.SaveChangesAsync();
            db.FailureModes.Remove(m); // a deleted mode keeps its name in the log
            await db.SaveChangesAsync();
            return (m.Id, d.Id, r.Id);
        });
        // Another organization's mode is never named here.
        var other = await OrgAsync(fx, emailOn: false);
        var theirs = await InTenantAsync(other.Tenant, async db =>
        {
            var m = Mode(other.Tenant, await CategoryAsync(other.Tenant, "PMP"), 5, 5, 5);
            db.FailureModes.Add(m);
            await db.SaveChangesAsync();
            return m.Id;
        });

        var labels = await InTenantAsync(o.Tenant, db => ActivityLabels.ResolveAsync(db,
            [("FailureMode", mode), ("FailureMode", theirs), ("FmeaProposal", draft), ("FmeaProposal", manual), ("AssetCategory", category)], CancellationToken.None));
        Assert.Equal("PMP · Bearing seizes", labels[("FailureMode", mode)]);
        Assert.False(labels.ContainsKey(("FailureMode", theirs)));
        Assert.Equal("PMP · AI draft", labels[("FmeaProposal", draft)]);
        Assert.Equal("PMP · Manual reading", labels[("FmeaProposal", manual)]);
        Assert.Equal("Category", labels[("AssetCategory", category)]);
    }

    // ---------------- Permission and AI features ----------------

    [Fact]
    public void Fmea_manage_goes_to_administrator_and_maintenance_manager_only()
    {
        Assert.Equal("fmea.manage", Permissions.FmeaManage);
        var codes = Permissions.All.Select(p => p.Code).ToList();
        var listed = Permissions.All.Single(p => p.Code == Permissions.FmeaManage);
        Assert.Equal(("Assets", "Manage failure modes and strategies"), (listed.Group, listed.Name));
        // Listed after the assets entries, before the next group.
        Assert.Equal(codes.IndexOf(Permissions.AssetsNameplate) + 1, codes.IndexOf(Permissions.FmeaManage));
        foreach (var role in TenantProvisioning.DefaultRoles)
        {
            if (role.Name is "Administrator" or "Maintenance Manager") Assert.Contains(Permissions.FmeaManage, role.Permissions);
            else Assert.DoesNotContain(Permissions.FmeaManage, role.Permissions);
        }
    }

    /// <summary>Final review M6: the statement the migration runs on existing organizations adds the permission once to the two built-in roles, and to no other.</summary>
    [SkippableFact]
    public async Task Grant_sql_adds_fmea_manage_once_to_existing_roles()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var tenant = org.Tenant;
        await DbAsync(fx, async db =>
        {
            foreach (var r in await db.Roles.IgnoreQueryFilters().Where(r => r.TenantId == tenant && (r.Name == "Administrator" || r.Name == "Maintenance Manager")).ToListAsync())
                r.Permissions = [.. r.Permissions.Where(p => p != Permissions.FmeaManage)];
            db.Roles.Add(new Role { TenantId = tenant, Name = "Planner", Permissions = [Permissions.AssetsView] });
            await db.SaveChangesAsync();
            return 0;
        });

        for (var i = 0; i < 2; i++) await DbAsync(fx, db => db.Database.ExecuteSqlRawAsync(FmeaPermission.AppendSql));

        var roles = await DbAsync(fx, db => db.Roles.IgnoreQueryFilters().AsNoTracking().Where(r => r.TenantId == tenant).ToListAsync());
        foreach (var name in new[] { "Administrator", "Maintenance Manager" })
            Assert.Equal(1, roles.First(r => r.Name == name).Permissions.Count(p => p == Permissions.FmeaManage));
        Assert.Equal([Permissions.AssetsView], roles.First(r => r.Name == "Planner").Permissions);
        Assert.All(roles.Where(r => r.Name is not ("Administrator" or "Maintenance Manager")), r => Assert.DoesNotContain(Permissions.FmeaManage, r.Permissions));
    }

    [Fact]
    public void New_ai_features_are_appended()
    {
        Assert.Equal(5, (int)AiFeature.FmeaDraft);
        Assert.Equal(6, (int)AiFeature.ManualReading);
        // The ones before keep their numbers.
        Assert.Equal(4, (int)AiFeature.StockLevels);
    }

    [Fact]
    public void Steps_round_trip_as_camel_case_json()
    {
        var steps = new List<FmeaStep> { new("Measure vibration", "قياس الاهتزاز", StepType.Number, "mm/s"), new("Check guard", null, StepType.Check, null) };
        var json = FmeaSteps.Write(steps);
        Assert.Contains("\"description\":\"Measure vibration\"", json);
        Assert.Contains("\"type\":\"Number\"", json);
        Assert.Equal(steps, FmeaSteps.Read(json));
        Assert.Empty(FmeaSteps.Read("[]"));
        Assert.Empty(FmeaSteps.Read(""));
    }

    // ---------------- Deleting a template (Review Focus 4) ----------------

    [SkippableFact]
    public async Task Deleting_a_template_unlinks_its_failure_mode_tasks()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var template = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/pm-tasks", new { code = "FM-1", name = "Bearing check", steps = new[] { "Listen" } })));
        var category = await CategoryAsync(o.Tenant);
        var (mode, task) = await InTenantAsync(o.Tenant, async db =>
        {
            var m = Mode(o.Tenant, category, 8, 6, 5);
            var t = new FailureModeTask { Description = "Check the bearing", Strategy = FmeaStrategy.Inspect, Frequency = 1, Unit = FrequencyUnit.Month, PmTaskId = template };
            m.Tasks.Add(t);
            db.FailureModes.Add(m);
            await db.SaveChangesAsync();
            return (m.Id, t.Id);
        });

        var r = await o.Admin.DeleteAsync($"/api/pm-tasks/{template}");
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);

        var stored = await DbAsync(fx, db => db.FailureModeTasks.AsNoTracking().SingleAsync(x => x.Id == task));
        Assert.Null(stored.PmTaskId);
        Assert.True(await DbAsync(fx, db => db.PmTasks.IgnoreQueryFilters().Where(x => x.Id == template).Select(x => x.IsDeleted).SingleAsync()));
        // The unlink is a change on the failure mode's record in the activity log, saved with the template's delete.
        var entries = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == o.Tenant).ToListAsync());
        var unlink = Assert.Single(entries, e => e.ParentType == nameof(FailureMode) && e.ParentId == mode && e.Action == "Updated");
        Assert.Contains(nameof(FailureModeTask.PmTaskId), unlink.Changes);
        var deleted = Assert.Single(entries, e => e.EntityType == nameof(PmTask) && e.EntityId == template && e.Action == "Deleted");
        Assert.Equal(deleted.ChangeId, unlink.ChangeId);
    }

    // ---------------- Seeding ----------------

    private static FailureMode Mode(Guid tenant, Guid category, byte severity, byte occurrence, byte detection) => new()
    {
        TenantId = tenant, AssetCategoryId = category, Name = "Bearing seizes", Severity = severity, Occurrence = occurrence, Detection = detection, Source = FailureModeSource.Manual,
    };

    private Task<Guid> CategoryAsync(Guid tenant, string? code = null) => InTenantAsync(tenant, async db =>
    {
        var c = new AssetCategory { TenantId = tenant, Code = code ?? $"FM{Guid.NewGuid():N}"[..10], Name = "Pumps" };
        db.AssetCategories.Add(c);
        await db.SaveChangesAsync();
        return c.Id;
    });

    private async Task<T> InTenantAsync<T>(Guid tenant, Func<CmmsDbContext, Task<T>> work)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant));
        return await work(db);
    }
}
