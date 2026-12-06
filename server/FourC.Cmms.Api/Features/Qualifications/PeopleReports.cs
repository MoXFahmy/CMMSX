using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.People;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Api.Features.ReportEndpoints;

namespace FourC.Cmms.Api.Features.Qualifications;

/// <summary>
/// 0.41.0: the "Expiring qualifications" report. Each person's latest record of every active qualification that ends within the window (30, 60 or 90
/// days; anything else counts as 60) or, when "show ended" is on (the default), ended in the last 90 days. A record replaced by a later one (a renewal,
/// or one that never ends) is not listed, by the rule of the header bell's count. Only active people appear (not deleted, inactive or anonymised ones), as with the bell and the reminders. The site choice keeps people whose sites include it (no sites = every site). Dates are the organization's.
/// </summary>
internal static class PeopleReports
{
    /// <summary>How far back an ended record still shows.</summary>
    private const int EndedDays = 90;

    private const string EndingWithin = "Ending within {0} days";

    private static Dictionary<string, object?> Row(params (string Key, object? Value)[] cells) => cells.ToDictionary(c => c.Key, c => c.Value);

    /// <summary>The "Ends within" choice: 30, 60 or 90; a saved report or the runner's default of 180 counts as 60.</summary>
    internal static int Window(int days) => days is 30 or 60 or 90 ? days : 60;

    internal static async Task<ReportResult> ExpiringAsync(CmmsDbContext db, ReportArgs a, CancellationToken ct)
    {
        var zone = a.Settings?.TimeZone ?? await OrganizationTime.ZoneOfAsync(db, ct);
        var today = OrganizationTime.Today(DateTimeOffset.UtcNow, zone);
        var window = Window(a.Days);
        var earliest = a.ShowEnded ?? true ? today.AddDays(-EndedDays) : today;
        var latest = today.AddDays(window);

        // The latest record of a person's qualification: the one that ends last (never ends = last), then the one issued last; the bell's rule.
        var found = await (from r in db.EmployeeQualifications.AsNoTracking()
                           join q in db.Qualifications.AsNoTracking() on r.QualificationId equals q.Id
                           join e in db.Employees.AsNoTracking() on r.EmployeeId equals e.Id
                           where r.ExpiresOn >= earliest && r.ExpiresOn <= latest && q.IsActive && e.IsActive && e.AnonymisedAt == null
                              && !db.EmployeeQualifications.Any(o => o.EmployeeId == r.EmployeeId && o.QualificationId == r.QualificationId && o.Id != r.Id
                                  && (o.ExpiresOn == null || o.ExpiresOn > r.ExpiresOn || (o.ExpiresOn == r.ExpiresOn && (o.IssuedOn > r.IssuedOn || (o.IssuedOn == r.IssuedOn && o.Id.CompareTo(r.Id) > 0)))))
                           select new
                           {
                               RecordId = r.Id, r.EmployeeId, r.QualificationId, r.Number, r.IssuedOn, r.ExpiresOn, Person = e.FullName, e.Code, e.TradeIds, e.SiteIds,
                               Qualification = q.Name, q.NameAr, q.Kind,
                           }).ToListAsync(ct);

        if (a.SiteId is { } site) found = found.Where(x => x.SiteIds.Count == 0 || x.SiteIds.Contains(site)).ToList();
        if (a.TradeId is { } trade) found = found.Where(x => x.TradeIds.Contains(trade)).ToList();

        var tradeIds = found.SelectMany(x => x.TradeIds).Distinct().ToList();
        var trades = tradeIds.Count == 0 ? [] : await db.Trades.AsNoTracking().Where(t => tradeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var recordIds = found.Select(x => x.RecordId).ToList();
        var withFile = recordIds.Count == 0 ? [] : (await db.Attachments.AsNoTracking().Where(f => f.EntityType == "EmployeeQualification" && recordIds.Contains(f.EntityId))
            .Select(f => f.EntityId).Distinct().ToListAsync(ct)).ToHashSet();
        var yes = Translator.T("Yes");

        var rows = found.OrderBy(x => x.ExpiresOn).ThenBy(x => x.Person, StringComparer.Ordinal).ThenBy(x => x.Qualification, StringComparer.Ordinal).Select(x =>
        {
            var record = new QualificationRecord(x.EmployeeId, x.QualificationId, x.IssuedOn, x.ExpiresOn);
            // Judged on the one record: it is the latest, so what the person has is what it says. The window counts as the reminder time, so Valid can't show.
            var state = QualificationRules.StateOf([record], x.EmployeeId, x.QualificationId, today, window);
            return (x.ExpiresOn, Status: state.Status, Cells: Row(("person", x.Person), ("code", x.Code),
                ("trades", string.Join(", ", x.TradeIds.Select(t => trades.GetValueOrDefault(t)).OfType<string>().OrderBy(n => n, StringComparer.Ordinal))),
                ("qualification", Bilingual.Pick(x.Qualification, x.NameAr)), ("kind", Translator.T(x.Kind.ToString())), ("number", x.Number), ("issued", x.IssuedOn),
                ("ends", x.ExpiresOn), ("daysLeft", x.ExpiresOn!.Value.DayNumber - today.DayNumber), ("state", Translator.T(StateWord(state.Status))),
                ("hasFile", withFile.Contains(x.RecordId) ? yes : "")));
        }).ToList();

        var ended = rows.Count(r => r.ExpiresOn < today);
        var soon = rows.Count(r => r.ExpiresOn >= today && r.ExpiresOn <= today.AddDays(30));
        var people = found.Select(x => x.EmployeeId).Distinct().Count();
        return new("expiring-qualifications", "Expiring qualifications", AsOf(today),
            [new("person", "Person"), new("code", "Code"), new("trades", "Trades"), new("qualification", "Qualification"), new("kind", "Type"), new("number", "Number"),
             new("issued", "Issued on", "date"), new("ends", "Ends on", "date"), new("daysLeft", "Days left", "number"), new("state", "Status"), new("hasFile", "Has file")],
            rows.Select(r => r.Cells).ToList(), null,
            [new("Ended", ended), new("Ending within 30 days", soon), .. window == 30 ? Array.Empty<Kpi>() : [new Kpi(string.Format(EndingWithin, window), rows.Count(r => r.ExpiresOn >= today))],
             new("People affected", people)]);
    }

    /// <summary>A record's state as the report's word (the days left have their own column).</summary>
    private static string StateWord(QualificationStatus status) => status switch
    {
        QualificationStatus.Ended => "Ended",
        QualificationStatus.NotStarted => "Starts later",
        _ => "Ending soon",
    };
}
