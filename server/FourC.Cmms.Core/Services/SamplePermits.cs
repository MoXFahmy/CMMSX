using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Core.Services;

/// <summary>
/// 0.40.0: the sample permits of the demo organization: the standard hazards and permit types, two isolation points on the sample pump with a
/// plan, and three permits on the pump's newest work orders (one Requested, one Issued with its locks on and checked, one Closed with its whole
/// history). Rows are written directly, as history is: the gate is for people. Signatures carry names but no pictures. Nothing more is made when
/// the organization already has a permit.
/// </summary>
public static class SamplePermits
{
    private const string Planner = "Maintenance planner";
    private const string Supervisor = "Maintenance supervisor";
    private const string Electrician = "Sample electrician";

    private sealed record PointSpec(string Code, string Where, EnergyType Energy, LockType Lock, VerifyMethod Verify, string Notes);

    private static readonly PointSpec[] Points =
    [
        new("MCC2-B14", "MCC-2 breaker 14", EnergyType.Electrical, LockType.BreakerLock, VerifyMethod.VoltageTest, "Prove the motor terminals dead with a voltage tester."),
        new("SUCT-VLV", "Suction valve", EnergyType.Process, LockType.ValveLock, VerifyMethod.BleedPoint, "Open the bleed point and check that no pressure is left."),
    ];

    /// <summary>Makes the standard lists and, when there is a pump and no permit yet, its points, plan and three permits; returns the permits made.</summary>
    public static async Task<int> SeedAsync(CmmsDbContext db, CancellationToken ct = default)
    {
        db.ChangeTracker.Clear(); // may run again after a dropped connection: everything is made afresh
        var tenantId = db.CurrentTenantId!.Value;
        await StandardSafetyLists.AddAsync(db, tenantId, ct);
        await db.SaveChangesAsync(ct);
        if (await db.Permits.AnyAsync(ct)) return 0;

        // The pumps in a fixed order (AssetNumber is sequential per organization; CreatedAt is the same on every asset and Id is random in its sort bytes).
        // Centrifugal pumps first, then the other pumps (0.46.0: the sample's work follows today's date, and on some days no centrifugal
        // pump's site had two open orders, so the issued permit was missing).
        var centrifugal = await db.Assets.Where(a => a.Name == "Centrifugal Pump").OrderBy(a => a.AssetNumber).ThenBy(a => a.Id).ToListAsync(ct);
        var others = await db.Assets.Where(a => a.Name.Contains("Pump") && a.Name != "Centrifugal Pump").OrderBy(a => a.AssetNumber).ThenBy(a => a.Id).ToListAsync(ct);
        var pumps = centrifugal.Concat(others).ToList();
        // The first pump whose site has the work the three permits need (two open orders, one finished); else simply the first pump.
        var pump = pumps.FirstOrDefault();
        foreach (var candidate in pumps)
        {
            var onSite = await db.WorkOrders.Where(w => w.SiteId == candidate.SiteId).GroupBy(w => w.Status).Select(g => new { Status = g.Key, N = g.Count() }).ToListAsync(ct);
            int Count(params WorkOrderStatus[] st) => onSite.Where(x => st.Contains(x.Status)).Sum(x => x.N);
            if (Count(WorkOrderStatus.Open, WorkOrderStatus.InProgress) >= 2 && Count(WorkOrderStatus.Open) >= 1 && Count(WorkOrderStatus.Completed, WorkOrderStatus.Closed) >= 1) { pump = candidate; break; }
        }
        if (pump is null) return 0;
        var elec = await db.PermitTypes.FirstOrDefaultAsync(t => t.Code == "ELEC", ct);
        var hot = await db.PermitTypes.FirstOrDefaultAsync(t => t.Code == "HOT", ct);
        var hazards = await db.Hazards.Where(h => h.Code == "ELEC" || h.Code == "MECH").ToListAsync(ct);
        if (elec is null || hot is null) return 0;

        var points = new List<IsolationPoint>();
        foreach (var spec in Points)
        {
            var point = await db.IsolationPoints.FirstOrDefaultAsync(p => p.SiteId == pump.SiteId && p.Code == spec.Code, ct);
            if (point is null)
            {
                point = new IsolationPoint
                {
                    SiteId = pump.SiteId, AssetId = pump.Id, LocationId = pump.LocationId, Code = spec.Code, Where = spec.Where, EnergyType = spec.Energy,
                    LockType = spec.Lock, VerifyMethod = spec.Verify, VerifyNotes = spec.Notes,
                };
                db.IsolationPoints.Add(point);
            }
            points.Add(point);
        }

        // The pump's plan: its hazards, both points and the electrical permit type.
        var n = 0;
        foreach (var h in hazards.OrderBy(h => h.Code == "ELEC" ? 0 : 1))
            db.AssetSafetyItems.Add(new AssetSafetyItem { AssetId = pump.Id, Sequence = ++n, HazardId = h.Id, AddedByName = Supervisor });
        foreach (var p in points) db.AssetSafetyItems.Add(new AssetSafetyItem { AssetId = pump.Id, Sequence = ++n, IsolationPointId = p.Id, AddedByName = Supervisor });
        db.AssetSafetyItems.Add(new AssetSafetyItem { AssetId = pump.Id, Sequence = ++n, PermitTypeId = elec.Id, AddedByName = Supervisor });

        // The newest work order of the pump in each status, else the newest of its site.
        async Task<WorkOrder?> Newest(WorkOrderStatus status, params Guid?[] chosen)
        {
            var exclude = chosen.Where(x => x is not null).Select(x => x!.Value).ToList(); // no nulls: NOT IN (…, NULL) matches nothing
            return await db.WorkOrders.Where(w => w.AssetId == pump.Id && w.Status == status && !exclude.Contains(w.Id)).OrderByDescending(w => w.CreatedAt).ThenBy(w => w.Number).FirstOrDefaultAsync(ct)
                ?? await db.WorkOrders.Where(w => w.SiteId == pump.SiteId && w.Status == status && !exclude.Contains(w.Id)).OrderByDescending(w => w.CreatedAt).ThenBy(w => w.Number).FirstOrDefaultAsync(ct);
        }
        var open = await Newest(WorkOrderStatus.Open);
        // Running work: the sample's history has none in progress, so the next open work order is started two hours ago (written directly, as history is).
        var running = await Newest(WorkOrderStatus.InProgress, open?.Id);
        if (running is null && await Newest(WorkOrderStatus.Open, open?.Id) is { } next)
        {
            next.Status = WorkOrderStatus.InProgress; next.StartedAt = DateTimeOffset.UtcNow.AddHours(-2); next.RespondedAt ??= next.StartedAt;
            running = next;
        }
        // Finished work: Completed, else (the sample closes most of its older work) Closed.
        var done = await Newest(WorkOrderStatus.Completed, open?.Id, running?.Id) ?? await Newest(WorkOrderStatus.Closed, open?.Id, running?.Id);

        var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == tenantId, ct)).Settings;
        var (sequence, prefix) = Numbering.For(settings, null, NumberKind.Permit);
        var now = DateTimeOffset.UtcNow;
        var made = 0;
        Task<string> NextNumber() => Numbering.NextAsync(db, sequence, prefix, 5,
            num => db.Permits.IgnoreQueryFilters().AnyAsync(p => p.TenantId == tenantId && p.Number == num, ct),
            start => db.Permits.IgnoreQueryFilters().Where(p => p.TenantId == tenantId && p.Number.StartsWith(start)).Select(p => p.Number).ToListAsync(ct), ct);

        // 1. Requested hot work on an open work order: it needs its permit, so the order can't start yet.
        if (open is not null)
        {
            db.WorkOrderPermitRequirements.Add(new WorkOrderPermitRequirement { WorkOrderId = open.Id, PermitTypeId = hot.Id, Source = SafetySource.Request });
            db.Permits.Add(NewPermit(await NextNumber(), open, hot, PermitStatus.Requested, now.AddHours(-3), "Cutting a bracket on the pump base plate."));
            made++;
        }

        // 2. Issued electrical permit on running work: both locks on and checked, valid until 8 hours from now.
        if (running is not null)
        {
            db.WorkOrderPermitRequirements.Add(new WorkOrderPermitRequirement { WorkOrderId = running.Id, PermitTypeId = elec.Id, Source = SafetySource.Asset });
            var permit = NewPermit(await NextNumber(), running, elec, PermitStatus.Issued, now.AddHours(-2), "Motor terminal inspection and re-termination.");
            Approve(permit, now.AddMinutes(-90));
            Issue(permit, elec, now.AddMinutes(-30), now.AddHours(8));
            db.Permits.Add(permit);
            AddSignatures(db, permit, elec, closed: false);
            AddLocks(db, running, points, now.AddMinutes(-25), checkedAt: now.AddMinutes(-20), removedAt: null);
            made++;
        }

        // 3. Closed electrical permit on finished work: a full cycle, with every signature.
        if (done is not null)
        {
            var end = done.CompletedAt ?? now.AddDays(-1);
            db.WorkOrderPermitRequirements.Add(new WorkOrderPermitRequirement { WorkOrderId = done.Id, PermitTypeId = elec.Id, Source = SafetySource.Asset });
            var permit = NewPermit(await NextNumber(), done, elec, PermitStatus.Closed, end.AddHours(-8), "Breaker replacement at the motor starter.");
            Approve(permit, end.AddHours(-7.5));
            Issue(permit, elec, end.AddHours(-7), end.AddHours(1));
            permit.ClosedAt = end.AddMinutes(-20); permit.ClosedByName = Supervisor; permit.CloseNote = "Work finished and the area is clear.";
            db.Permits.Add(permit);
            AddSignatures(db, permit, elec, closed: true);
            AddLocks(db, done, points, end.AddHours(-6.5), checkedAt: end.AddHours(-6.25), removedAt: end.AddMinutes(-30), signedOffAt: end.AddMinutes(-25));
            made++;
        }

        await db.SaveChangesAsync(ct);
        return made;
    }

    private static Permit NewPermit(string number, WorkOrder w, PermitType type, PermitStatus status, DateTimeOffset requestedAt, string description) => new()
    {
        Number = number, WorkOrderId = w.Id, SiteId = w.SiteId, PermitTypeId = type.Id, Status = status, Description = description, RequestedAt = requestedAt,
        RequestedByName = Planner, HolderName = Electrician,
    };

    private static void Approve(Permit p, DateTimeOffset at) { p.ApprovedAt = at; p.ApprovedByName = Supervisor; }

    private static void Issue(Permit p, PermitType type, DateTimeOffset at, DateTimeOffset validTo)
    {
        p.Round = 1; p.IssuedAt = at; p.FirstIssuedAt = at; p.ValidTo = validTo; p.IssuedByName = Supervisor;
        p.Answers = [.. type.Questions.Select(q => new PermitAnswerItem(q.Text, q.TextAr, PermitAnswer.Yes))];
    }

    /// <summary>Signature rows with names and times but no pictures: the issue's issuer, receiver and extra roles, and at the close the hand-back and the issuer.</summary>
    private static void AddSignatures(CmmsDbContext db, Permit p, PermitType type, bool closed)
    {
        var at = p.IssuedAt!.Value;
        PermitSignature Sign(PermitSignatureRole role, string name, DateTimeOffset when, string? roleName = null) =>
            new() { PermitId = p.Id, Round = 1, Role = role, RoleName = roleName, SignedByName = name, SignedAt = when };
        db.PermitSignatures.Add(Sign(PermitSignatureRole.Issuer, Supervisor, at));
        db.PermitSignatures.Add(Sign(PermitSignatureRole.Receiver, p.HolderName, at));
        foreach (var extra in type.ExtraSignatures) db.PermitSignatures.Add(Sign(PermitSignatureRole.Extra, Electrician, at, extra.Name));
        if (!closed) return;
        db.PermitSignatures.Add(Sign(PermitSignatureRole.HandBack, p.HolderName, p.ClosedAt!.Value));
        db.PermitSignatures.Add(Sign(PermitSignatureRole.CloseIssuer, Supervisor, p.ClosedAt!.Value));
    }

    /// <summary>The work order's isolation rows for the points: on and checked, and for finished work also removed and signed off.</summary>
    private static void AddLocks(CmmsDbContext db, WorkOrder w, List<IsolationPoint> points, DateTimeOffset appliedAt, DateTimeOffset checkedAt,
        DateTimeOffset? removedAt, DateTimeOffset? signedOffAt = null)
    {
        var n = 0;
        foreach (var point in points)
        {
            n++;
            var spec = Points[n - 1];
            db.WorkOrderIsolations.Add(new WorkOrderIsolation
            {
                WorkOrderId = w.Id, IsolationPointId = point.Id, Source = SafetySource.Asset, Sequence = n, Code = point.Code, Where = point.Where,
                EnergyType = spec.Energy, LockType = spec.Lock, VerifyMethod = spec.Verify, LockNumber = $"L-{10 + n}",
                AppliedAt = appliedAt, AppliedByName = Electrician, VerifiedAt = checkedAt, VerifiedByName = Supervisor,
                RemovedAt = removedAt, RemovedByName = removedAt is null ? null : Electrician,
                SignedOffAt = signedOffAt, SignedOffByName = signedOffAt is null ? null : Supervisor,
            });
        }
    }
}
