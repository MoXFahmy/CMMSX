using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Inventory;
using FourC.Cmms.Core.People;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Core.Services;

/// <summary>
/// 0.41.0: the sample qualifications of the demo organization: a small catalogue, three electricians in three states (valid, ending soon,
/// ended), an electrical crew and team, an insulation tester (a tool at 15 an hour, two units in the sample store) with one checkout returned
/// from a closed job and one overdue, and the PM that adds the team. Rows are written directly, as history is, and saved once: nothing
/// here scans work orders one by one. Nothing more is made when the organization already has a qualification, or when a row with one of the
/// sample's codes exists, deleted or not (the sample was loaded once already).
/// </summary>
public static class SampleQualifications
{
    private const string Crib = "Crib attendant";

    private static readonly string[] QualificationCodes = ["ELIC", "FORK", "CSE-T", "FA"];
    private const string CrewTypeCode = "ELEC", TeamCode = "ELEC-CREW", ToolNumber = "TOOL-IT-01";

    /// <summary>Makes the sample catalogue, records, crew and tool; returns the records made (0 when there already are qualifications or sample rows).</summary>
    public static async Task<int> SeedAsync(CmmsDbContext db, CancellationToken ct = default)
    {
        db.ChangeTracker.Clear(); // may run again after a dropped connection: everything is made afresh
        var tenantId = db.CurrentTenantId!.Value;
        if (await db.Qualifications.AnyAsync(ct) || await LoadedBeforeAsync(db, tenantId, ct)) return 0;

        var settings = (await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == tenantId, ct)).Settings;
        var now = DateTimeOffset.UtcNow;
        var today = Sla.LocalDay(now, Sla.Zone(settings.TimeZone));
        var made = 0;

        // The catalogue.
        Qualification Q(string code, string name, string nameAr, QualificationKind kind, int? months) =>
            new() { Code = code, Name = name, NameAr = nameAr, Kind = kind, ValidityMonths = months, RemindDays = 30 };
        var elic = Q("ELIC", "Electrical licence", "رخصة كهربائية", QualificationKind.Licence, 36);
        var fork = Q("FORK", "Forklift licence", "رخصة رافعة شوكية", QualificationKind.Licence, null);
        var cse = Q("CSE-T", "Confined space training", "تدريب الأماكن المحصورة", QualificationKind.Training, 24);
        var firstAid = Q("FA", "First aid certificate", "شهادة الإسعافات الأولية", QualificationKind.Certificate, 24);
        db.Qualifications.AddRange(elic, fork, cse, firstAid);
        made += 4;

        // The permit types that need them (the standard ones, made by the permits sample).
        var types = await db.PermitTypes.Where(t => t.Code == "ELEC" || t.Code == "CSE").ToListAsync(ct);
        foreach (var t in types) t.QualificationIds = [t.Code == "ELEC" ? elic.Id : cse.Id];

        // Three electricians: the sample's own, topped up with one more.
        var trade = await db.Trades.FirstOrDefaultAsync(t => t.Code == "ELEC", ct);
        var people = trade is null ? [] : (await db.Employees.Where(e => e.IsActive && e.AnonymisedAt == null).OrderBy(e => e.Code).ToListAsync(ct)).Where(e => e.TradeIds.Contains(trade.Id)).Take(3).ToList();
        if (people.Count < 3)
        {
            var site = await db.Sites.OrderBy(s => s.Code).FirstOrDefaultAsync(ct);
            for (var i = people.Count; i < 3; i++)
            {
                var code = $"ELEC{i + 1}";
                if (await db.Employees.AnyAsync(e => e.Code == code, ct)) continue;
                var e = new Employee
                {
                    Code = code, FullName = i == 0 ? "Hany Salah" : i == 1 ? "Samir Fathy" : "Tarek Ibrahim", JobTitle = "Electrician", TradeIds = trade is null ? [] : [trade.Id],
                    SiteIds = site is null ? [] : [site.Id], HourlyRate = 12,
                };
                db.Employees.Add(e);
                people.Add(e);
            }
        }

        // One valid for over a year, one ending in ten days, one ended twenty days ago (still inside the bell's thirty).
        var ends = new[] { today.AddDays(400), today.AddDays(10), today.AddDays(-20) };
        for (var i = 0; i < people.Count && i < 3; i++)
        {
            db.EmployeeQualifications.Add(new EmployeeQualification
            {
                EmployeeId = people[i].Id, QualificationId = elic.Id, Number = $"EL-{2400 + i + 1}", IssuedOn = ends[i].AddMonths(-36).AddDays(1), ExpiresOn = ends[i],
                IssuedBy = "Electrical Safety Authority",
            });
            made++;
        }

        // The electrical crew type and a team of the three, led by the one whose licence is valid.
        var crewType = new CrewType { Code = CrewTypeCode, Name = "Electrical crew", NameAr = "طاقم كهربائي", QualificationIds = [elic.Id] };
        db.CrewTypes.Add(crewType);
        var team = new Team { Code = TeamCode, Name = "Electrical crew", CrewTypeId = crewType.Id, MemberIds = people.Select(p => p.Id).ToList(), LeadEmployeeId = people.FirstOrDefault()?.Id };
        db.Teams.Add(team);
        made += 2;

        // The PM that adds the team: the pump's, else the first.
        var pump = await db.Assets.Where(a => a.Name.Contains("Pump") && a.PartId == null).OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).FirstOrDefaultAsync(ct);
        var pm = (pump is null ? null : await db.PmSchedules.Where(s => s.AssetId == pump.Id).OrderBy(s => s.Code).FirstOrDefaultAsync(ct))
            ?? await db.PmSchedules.OrderBy(s => s.Code).FirstOrDefaultAsync(ct);
        if (pm is not null) { pm.TeamId = team.Id; pm.AddTeamMembers = true; }

        // The insulation tester, two units in the sample store.
        var store = await db.Stores.Where(s => s.Code.EndsWith("-MAIN")).OrderBy(s => s.Code).FirstOrDefaultAsync(ct) ?? await db.Stores.OrderBy(s => s.Code).FirstOrDefaultAsync(ct);
        if (store is not null)
        {
            made += await AddToolAsync(db, tenantId, settings, store, people, today, now, ct);
        }

        await db.SaveChangesAsync(ct);
        return made;
    }

    /// <summary>
    /// A row with one of the sample's codes, deleted ones included: a second load after the sample's qualifications were deleted would otherwise make
    /// the crew type, team and tool again over their live copies.
    /// </summary>
    private static async Task<bool> LoadedBeforeAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct) =>
        await db.Qualifications.IgnoreQueryFilters().AnyAsync(q => q.TenantId == tenantId && QualificationCodes.Contains(q.Code), ct)
        || await db.CrewTypes.IgnoreQueryFilters().AnyAsync(c => c.TenantId == tenantId && c.Code == CrewTypeCode, ct)
        || await db.Teams.IgnoreQueryFilters().AnyAsync(t => t.TenantId == tenantId && t.Code == TeamCode, ct)
        || await db.Parts.IgnoreQueryFilters().AnyAsync(p => p.TenantId == tenantId && p.PartNumber == ToolNumber, ct);

    private static async Task<int> AddToolAsync(CmmsDbContext db, Guid tenantId, Tenancy.TenantSettings settings, Store store, List<Employee> people, DateOnly today, DateTimeOffset now,
        CancellationToken ct)
    {
        const decimal rate = 15m, price = 900m;
        var part = new Part
        {
            PartNumber = ToolNumber, Name = "Insulation tester", NameAr = "جهاز قياس العزل", UnitOfMeasure = "Each", IsSerialTracked = true, IsTool = true, ToolRate = rate,
            StandardPrice = price, AverageCost = price, Manufacturer = "Fluke", ManufacturerPartNumber = "1507", Specification = "1000 V insulation resistance tester",
        };
        db.Parts.Add(part);

        // The two units, numbered as the organization numbers assets. The numbers are taken one at a time, so nothing is made twice.
        var site = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == store.SiteId, ct);
        var (sequence, prefix) = Numbering.For(settings, site, NumberKind.Asset);
        var units = new List<Asset>();
        for (var i = 0; i < 2; i++)
        {
            var number = await Numbering.NextAsync(db, sequence, prefix, settings.AssetNumberPadding,
                num => db.Assets.IgnoreQueryFilters().AnyAsync(a => a.TenantId == tenantId && a.AssetNumber == num, ct),
                start => db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == tenantId && a.AssetNumber.StartsWith(start)).Select(a => a.AssetNumber).ToListAsync(ct), ct);
            var unit = new Asset
            {
                AssetNumber = number, Name = part.Name, NameAr = part.NameAr, SiteId = store.SiteId, Status = AssetStatus.InStorage, PartId = part.Id, StoreId = store.Id,
                SerialNumber = $"IT-{1001 + i}", Manufacturer = part.Manufacturer, Model = part.ManufacturerPartNumber, PurchasePrice = price, Condition = UnitCondition.New,
            };
            db.Assets.Add(unit);
            units.Add(unit);
            db.UnitMovements.Add(new UnitMovement { UnitId = unit.Id, Kind = UnitMovementKind.Received, At = now.AddDays(-60), StoreId = store.Id, ByName = Crib });
        }
        db.StockLevels.Add(new StockLevel { PartId = part.Id, StoreId = store.Id, Bin = "Crib-T1", QuantityOnHand = units.Count });
        db.StockTransactions.Add(new StockTransaction
        {
            Type = StockTransactionType.Receipt, PartId = part.Id, StoreId = store.Id, Quantity = units.Count, UnitCost = price, Date = today.AddDays(-60),
            Reference = "Sample receipt", CreatedAt = now.AddDays(-60),
        });

        // One lent out and brought back from a closed job: 2.5 hours at 15, charged to the job.
        var closed = await db.WorkOrders.Where(w => w.SiteId == store.SiteId && w.Status == WorkOrderStatus.Closed).OrderByDescending(w => w.CreatedAt).FirstOrDefaultAsync(ct)
            ?? await db.WorkOrders.Where(w => w.SiteId == store.SiteId && w.Status == WorkOrderStatus.Completed).OrderByDescending(w => w.CreatedAt).FirstOrDefaultAsync(ct);
        var made = 3; // the part and its two units; each checkout below adds one
        var holder = people.FirstOrDefault();
        if (closed is not null)
        {
            var outAt = (closed.StartedAt ?? closed.CompletedAt ?? now.AddDays(-5)).AddMinutes(-10);
            var back = outAt.AddHours(2.5);
            var done = new ToolCheckout
            {
                UnitId = units[0].Id, PartId = part.Id, StoreId = store.Id, SiteId = store.SiteId, EmployeeId = holder?.Id, WorkOrderId = closed.Id, OutAt = outAt, OutByName = Crib,
                DueBackAt = outAt.AddHours(8), ReturnedAt = back, ReturnedByName = Crib, Hours = 2.5m, Rate = rate,
            };
            db.ToolCheckouts.Add(done);
            db.WorkOrderCosts.Add(new WorkOrderCost
            {
                WorkOrderId = closed.Id, Description = string.Format(ToolRules.CostDescription, part.Name, units[0].AssetNumber), Quantity = 2.5m, UnitCost = rate,
                Reference = units[0].AssetNumber, // as a real return writes it (ToolDesk)
                ToolCheckoutId = done.Id, CreatedAt = back,
            });
            made++;
        }

        // The other is out and a day late, on a job that is still running.
        var running = await db.WorkOrders.Where(w => w.SiteId == store.SiteId && (w.Status == WorkOrderStatus.InProgress || w.Status == WorkOrderStatus.Open)).OrderByDescending(w => w.Status).ThenByDescending(w => w.CreatedAt).FirstOrDefaultAsync(ct);
        // Due back yesterday at 16:00 in the organization's day (the day before today's local date), so it reads "yesterday" whatever the hour.
        var zone = Sla.Zone(settings.TimeZone);
        var yesterdayLocal = DateTime.SpecifyKind(today.AddDays(-1).ToDateTime(new TimeOnly(16, 0)), DateTimeKind.Unspecified);
        var late = new DateTimeOffset(yesterdayLocal, zone.GetUtcOffset(yesterdayLocal));
        // A checkout is to a person, a job or both: with neither (no electrician and no open job at the store's site) the unit stays in the crib.
        var lateHolder = (people.Count > 1 ? people[1] : holder)?.Id;
        if (lateHolder is null && running is null) return made;
        db.ToolCheckouts.Add(new ToolCheckout
        {
            UnitId = units[1].Id, PartId = part.Id, StoreId = store.Id, SiteId = store.SiteId, EmployeeId = lateHolder, WorkOrderId = running?.Id,
            OutAt = late.AddHours(-6), OutByName = Crib, DueBackAt = late, Rate = rate,
        });
        return made + 1; // the overdue checkout
    }
}
