using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.40.0 Task 16: the sample organization carries the standard lists, locks on the pump and three permits, so the permit screens have something to show.</summary>
public class SamplePermitsTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    [SkippableFact]
    public async Task Sample_data_shows_permits_and_locks()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var before = DateTimeOffset.UtcNow;
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));
        var after = DateTimeOffset.UtcNow;

        await DbAsync(fx, async db =>
        {
            // The standard lists: 5 permit types and 12 hazards.
            Assert.Equal(5, await db.PermitTypes.IgnoreQueryFilters().CountAsync(t => t.TenantId == o.Tenant));
            Assert.Equal(12, await db.Hazards.IgnoreQueryFilters().CountAsync(h => h.TenantId == o.Tenant));

            // The pump's two points and its plan.
            var points = await db.IsolationPoints.IgnoreQueryFilters().Where(p => p.TenantId == o.Tenant).OrderBy(p => p.Code).ToListAsync();
            var pump = await db.Assets.IgnoreQueryFilters().SingleAsync(a => a.Id == points[0].AssetId);
            Assert.Contains("Pump", pump.Name);
            Assert.Equal(["MCC-2 breaker 14", "Suction valve"], points.Select(p => p.Where).Order().ToList());
            Assert.All(points, p => Assert.Equal(pump.SiteId, p.SiteId));
            var breaker = points.Single(p => p.Where == "MCC-2 breaker 14");
            Assert.Equal((EnergyType.Electrical, LockType.BreakerLock, VerifyMethod.VoltageTest), (breaker.EnergyType, breaker.LockType, breaker.VerifyMethod));
            var valve = points.Single(p => p.Where == "Suction valve");
            Assert.Equal((EnergyType.Process, LockType.ValveLock, VerifyMethod.BleedPoint), (valve.EnergyType, valve.LockType, valve.VerifyMethod));
            var plan = await db.AssetSafetyItems.IgnoreQueryFilters().Where(i => i.TenantId == o.Tenant && i.AssetId == pump.Id).ToListAsync();
            var hazardCodes = await db.Hazards.IgnoreQueryFilters().Where(h => h.TenantId == o.Tenant && plan.Select(i => i.HazardId).Contains(h.Id)).Select(h => h.Code).ToListAsync();
            Assert.Equal(["ELEC", "MECH"], hazardCodes.Order().ToList());
            Assert.Equal(2, plan.Count(i => i.IsolationPointId != null));
            var planTypes = await db.PermitTypes.IgnoreQueryFilters().Where(t => plan.Select(i => i.PermitTypeId).Contains(t.Id)).Select(t => t.Code).ToListAsync();
            Assert.Equal(["ELEC"], planTypes);

            // Three permits: Requested, Issued (until 8 hours after seeding) and Closed.
            var permits = await db.Permits.IgnoreQueryFilters().Where(p => p.TenantId == o.Tenant).OrderBy(p => p.Number).ToListAsync();
            Assert.Equal(3, permits.Count);
            Assert.Equal(["PTW-00001", "PTW-00002", "PTW-00003"], permits.Select(p => p.Number).ToList());
            Assert.Equal([PermitStatus.Requested, PermitStatus.Issued, PermitStatus.Closed], permits.Select(p => p.Status).Order().ToList());
            var issued = permits.Single(p => p.Status == PermitStatus.Issued);
            Assert.InRange(issued.ValidTo!.Value, before.AddHours(8), after.AddHours(8));
            var closed = permits.Single(p => p.Status == PermitStatus.Closed);
            Assert.NotNull(closed.FirstIssuedAt);
            Assert.NotNull(closed.ClosedAt);
            var requested = permits.Single(p => p.Status == PermitStatus.Requested);
            Assert.Null(requested.IssuedAt);

            // The permits sit on three different work orders, in the statuses their moves need.
            var work = await db.WorkOrders.IgnoreQueryFilters().Where(w => permits.Select(p => p.WorkOrderId).Contains(w.Id)).ToDictionaryAsync(w => w.Id);
            Assert.Equal(3, work.Count);
            Assert.Equal(WorkOrderStatus.Open, work[requested.WorkOrderId].Status);
            Assert.Equal(WorkOrderStatus.InProgress, work[issued.WorkOrderId].Status);
            Assert.Contains(work[closed.WorkOrderId].Status, new[] { WorkOrderStatus.Completed, WorkOrderStatus.Closed });

            // The issued permit's work order has both locks on and checked; the closed one went through a full cycle.
            var onIssued = await db.WorkOrderIsolations.IgnoreQueryFilters().Where(i => i.WorkOrderId == issued.WorkOrderId).ToListAsync();
            Assert.Equal(2, onIssued.Count);
            Assert.All(onIssued, i => { Assert.NotNull(i.AppliedAt); Assert.NotNull(i.VerifiedAt); Assert.Null(i.RemovedAt); Assert.False(string.IsNullOrEmpty(i.LockNumber)); });
            var onClosed = await db.WorkOrderIsolations.IgnoreQueryFilters().Where(i => i.WorkOrderId == closed.WorkOrderId).ToListAsync();
            Assert.Equal(2, onClosed.Count);
            Assert.All(onClosed, i => { Assert.NotNull(i.AppliedAt); Assert.NotNull(i.VerifiedAt); Assert.NotNull(i.RemovedAt); Assert.NotNull(i.SignedOffAt); });
            Assert.False(await db.WorkOrderIsolations.IgnoreQueryFilters().AnyAsync(i => i.WorkOrderId == requested.WorkOrderId));

            // Signatures carry names and times but no pictures: issuer and receiver for the issued one, four for the closed one.
            var signatures = await db.PermitSignatures.IgnoreQueryFilters().Where(s => s.TenantId == o.Tenant).ToListAsync();
            Assert.All(signatures, s => { Assert.Null(s.AttachmentId); Assert.False(string.IsNullOrEmpty(s.SignedByName)); });
            Assert.Equal([PermitSignatureRole.Issuer, PermitSignatureRole.Receiver], signatures.Where(s => s.PermitId == issued.Id).Select(s => s.Role).Order().ToList());
            Assert.Equal([PermitSignatureRole.Issuer, PermitSignatureRole.Receiver, PermitSignatureRole.HandBack, PermitSignatureRole.CloseIssuer],
                signatures.Where(s => s.PermitId == closed.Id).Select(s => s.Role).Order().ToList());
            Assert.DoesNotContain(signatures, s => s.PermitId == requested.Id);
            return 0;
        });

        // The board lists the two live permits; the issued one's work order shows both its locks as checked.
        var board = await Ok(await o.Admin.GetAsync("/api/permits/board"));
        var cards = board.GetProperty("sites").EnumerateArray().SelectMany(s => s.GetProperty("areas").EnumerateArray()).SelectMany(a => a.GetProperty("permits").EnumerateArray()).ToList();
        Assert.Equal(2, cards.Count);
        Assert.Equal(["Issued", "Requested"], cards.Select(c => c.GetProperty("status").GetString()!).Order().ToList());
        var running = cards.Single(c => c.GetProperty("status").GetString() == "Issued");
        var safety = await Ok(await o.Admin.GetAsync($"/api/work-orders/{running.GetProperty("workOrderId").GetGuid()}/safety"));
        var rows = safety.GetProperty("isolations").EnumerateArray().ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => { Assert.NotEqual(System.Text.Json.JsonValueKind.Null, r.GetProperty("appliedAt").ValueKind); Assert.NotEqual(System.Text.Json.JsonValueKind.Null, r.GetProperty("verifiedAt").ValueKind); });
        Assert.Empty(safety.GetProperty("gate").GetProperty("reasons").EnumerateArray());
    }

    [SkippableFact]
    public async Task Loading_twice_adds_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));
        async Task<int[]> CountsAsync() => await DbAsync(fx, async db => new[]
        {
            await db.Permits.IgnoreQueryFilters().CountAsync(p => p.TenantId == o.Tenant),
            await db.Hazards.IgnoreQueryFilters().CountAsync(h => h.TenantId == o.Tenant),
            await db.PermitTypes.IgnoreQueryFilters().CountAsync(t => t.TenantId == o.Tenant),
            await db.IsolationPoints.IgnoreQueryFilters().CountAsync(p => p.TenantId == o.Tenant),
            await db.AssetSafetyItems.IgnoreQueryFilters().CountAsync(i => i.TenantId == o.Tenant),
            await db.WorkOrderIsolations.IgnoreQueryFilters().CountAsync(i => i.TenantId == o.Tenant),
            await db.WorkOrderPermitRequirements.IgnoreQueryFilters().CountAsync(r => r.TenantId == o.Tenant),
            await db.PermitSignatures.IgnoreQueryFilters().CountAsync(s => s.TenantId == o.Tenant),
        });
        var first = await CountsAsync();
        Assert.Equal(3, first[0]);
        await Ok(await o.Admin.PostAsync("/api/settings/sample-data", null));
        Assert.Equal(first, await CountsAsync());
    }
}
