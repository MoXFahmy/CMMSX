using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.People;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features.Qualifications;

/// <summary>A qualification to save; <c>RowVersion</c> is the one the screen showed (left out = no check).</summary>
public sealed record QualificationInput(string Code, string Name, string? NameAr, QualificationKind Kind, int? ValidityMonths, int RemindDays = 30, bool IsActive = true, string? RowVersion = null);

/// <summary>A person's record of a qualification to save. An empty <c>ExpiresOn</c> becomes the qualification's default expiry.</summary>
public sealed record EmployeeQualificationInput(Guid QualificationId, string? Number, DateOnly IssuedOn, DateOnly? ExpiresOn, string? IssuedBy, string? Notes, string? RowVersion = null);

/// <summary>A crew type to save.</summary>
public sealed record CrewTypeInput(string Code, string Name, string? NameAr, List<Guid>? QualificationIds, bool IsActive = true, string? RowVersion = null);

/// <summary>
/// Qualifications (0.41.0): the catalogue and crew types (organization-wide, <c>people.manage</c> changes them, <c>people.view</c> reads them) and a person's
/// records of them. A renewal is a new record; files go through the attachment routes with <c>EntityType = "EmployeeQualification"</c>. Deleting is soft.
/// </summary>
public static class QualificationEndpoints
{
    public const int MaxQualifications = 300, MaxCrewTypes = 100, MaxListed = 10;
    public const int MaxCode = 20, MaxName = 100, MaxNumber = 50, MaxIssuedBy = 200, MaxNotes = 500;

    internal const string ValidityRange = "Validity must be between 1 and 120 months.";
    internal const string RemindRange = "Remind days must be between 0 and 180.";
    internal const string ChooseQualification = "Choose a qualification.";
    internal const string UnknownQualification = "Unknown qualification.";
    internal const string CrewTypeInUse = "This crew type is used by {0} teams. Mark it inactive instead.";
    internal const string Changed = "This record was changed by someone else. Reload it and try again.";
    /// <summary>The storage kind of an employee's qualification record's files.</summary>
    public const string RecordFiles = "EmployeeQualification";

    public static void Map(RouteGroupBuilder api)
    {
        MapCatalogue(api);
        MapRecords(api);
        MapCrewTypes(api);
        QualificationCheck.MapCheck(api);
    }

    private static bool Stale(byte[] stored, string? sent) => !string.IsNullOrEmpty(sent) && !stored.AsSpan().SequenceEqual(sent.ToVersion());

    /// <summary>The organization's date today.</summary>
    internal static async Task<DateOnly> TodayAsync(CmmsDbContext db, CancellationToken ct) =>
        OrganizationTime.Today(DateTimeOffset.UtcNow, await OrganizationTime.ZoneOfAsync(db, ct));

    private static object StateView(QualificationState s) => new { s.Status, s.On, s.DaysLeft };

    // ---------------- The catalogue ----------------

    private static void MapCatalogue(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/qualifications").WithTags("Qualifications");

        g.MapGet("/", async (bool? active, CmmsDbContext db, CancellationToken ct) =>
        {
            var q = db.Qualifications.AsNoTracking();
            if (active is { } a) q = q.Where(x => x.IsActive == a);
            var rows = await q.OrderBy(x => x.Code).ToListAsync(ct);
            // What uses them: templates and permit types list ids; people count by their records (each person once).
            var templates = (await db.PmTasks.AsNoTracking().Where(t => t.QualificationIds != null).Select(t => t.QualificationIds).ToListAsync(ct))
                .SelectMany(l => l!).GroupBy(x => x).ToDictionary(x => x.Key, x => x.Count());
            var types = (await db.PermitTypes.AsNoTracking().Where(t => t.QualificationIds != null).Select(t => t.QualificationIds).ToListAsync(ct))
                .SelectMany(l => l!).GroupBy(x => x).ToDictionary(x => x.Key, x => x.Count());
            var people = await db.EmployeeQualifications.AsNoTracking().GroupBy(r => r.QualificationId)
                .Select(x => new { Id = x.Key, N = x.Select(r => r.EmployeeId).Distinct().Count() }).ToDictionaryAsync(x => x.Id, x => x.N, ct);
            return rows.Select(x => new
            {
                x.Id, x.Code, Name = Bilingual.Pick(x.Name, x.NameAr), x.NameAr, x.Kind, x.ValidityMonths, x.RemindDays, x.IsActive, RowVersion = Convert.ToBase64String(x.RowVersion),
                UsedBy = new { Templates = templates.GetValueOrDefault(x.Id), PermitTypes = types.GetValueOrDefault(x.Id), People = people.GetValueOrDefault(x.Id) },
            });
        }).RequirePermission(Permissions.PeopleView);

        g.MapPost("/", async (QualificationInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var v = await ValidateAsync(db, i, null, ct);
            if (await db.Qualifications.CountAsync(ct) >= MaxQualifications) v.Add("code", QualificationRules.TooManyQualifications);
            if (!v.IsValid) return v.Problem();
            var x = new Qualification { Code = "", Name = "" };
            Apply(x, i);
            db.Qualifications.Add(x);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/qualifications/{x.Id}", View(x));
        }).RequirePermission(Permissions.PeopleManage);

        g.MapPut("/{id:guid}", async (Guid id, QualificationInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var x = await db.Qualifications.FirstOrDefaultAsync(q => q.Id == id, ct);
            if (x is null) return Results.NotFound();
            if (Stale(x.RowVersion, i.RowVersion)) throw new DomainException(Changed, 409);
            var v = await ValidateAsync(db, i, id, ct);
            if (!v.IsValid) return v.Problem();
            Apply(x, i);
            await db.SaveChangesAsync(ct); // a save that raced this one answers 409 through the global handler
            return Results.Ok(View(x));
        }).RequirePermission(Permissions.PeopleManage);

        g.MapDelete("/{id:guid}", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var x = await db.Qualifications.FirstOrDefaultAsync(q => q.Id == id, ct);
            if (x is null) return Results.NotFound();
            // Needed by a template or a permit type, or held by someone: it stays (mark it inactive instead). Work orders' and crew types' lists keep the id and ignore it.
            var templates = await db.PmTasks.CountAsync(t => t.QualificationIds != null && t.QualificationIds.Contains(id), ct);
            var types = await db.PermitTypes.CountAsync(t => t.QualificationIds != null && t.QualificationIds.Contains(id), ct);
            var people = await db.EmployeeQualifications.Where(r => r.QualificationId == id).Select(r => r.EmployeeId).Distinct().CountAsync(ct);
            if (templates + types + people > 0) throw new DomainException(string.Format(QualificationRules.InUse, templates, types, people), 409);
            db.Qualifications.Remove(x);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.PeopleManage);
    }

    private static async Task<Validator> ValidateAsync(CmmsDbContext db, QualificationInput i, Guid? id, CancellationToken ct)
    {
        var v = new Validator();
        v.Required("code", i.Code, "Code", MaxCode).Required("name", i.Name, "Name", MaxName).MaxLength("nameAr", i.NameAr.Clean(), "Arabic name", MaxName);
        if (!Enum.IsDefined(i.Kind)) v.Add("kind", "Choose a type.");
        if (i.ValidityMonths is < 1 or > 120) v.Add("validityMonths", ValidityRange);
        if (i.RemindDays is < 0 or > 180) v.Add("remindDays", RemindRange);
        if (i.Code.Clean() is { } code && code.Length <= MaxCode && await db.Qualifications.AnyAsync(x => x.Code == code && x.Id != (id ?? Guid.Empty), ct))
            v.Add("code", $"{code} is already used.");
        return v;
    }

    private static void Apply(Qualification x, QualificationInput i)
    {
        x.Code = i.Code.Trim(); x.Name = i.Name.Trim(); x.NameAr = i.NameAr.Clean(); x.Kind = i.Kind;
        x.ValidityMonths = i.ValidityMonths; x.RemindDays = i.RemindDays; x.IsActive = i.IsActive;
    }

    private static object View(Qualification x) => new
    {
        x.Id, x.Code, Name = Bilingual.Pick(x.Name, x.NameAr), x.NameAr, x.Kind, x.ValidityMonths, x.RemindDays, x.IsActive, RowVersion = Convert.ToBase64String(x.RowVersion),
    };

    // ---------------- A person's records ----------------

    private static void MapRecords(RouteGroupBuilder api)
    {
        api.MapGet("/employees/{id:guid}/qualifications", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            if (!await db.Employees.AnyAsync(e => e.Id == id, ct)) return Results.NotFound();
            var rows = await db.EmployeeQualifications.AsNoTracking().Where(r => r.EmployeeId == id).ToListAsync(ct);
            var today = await TodayAsync(db, ct);
            var quals = await db.Qualifications.AsNoTracking().Where(q => db.EmployeeQualifications.Any(r => r.EmployeeId == id && r.QualificationId == q.Id)).ToDictionaryAsync(q => q.Id, ct);
            var recordIds = rows.Select(r => r.Id).ToList();
            var files = await db.Attachments.AsNoTracking().Where(a => a.EntityType == RecordFiles && recordIds.Contains(a.EntityId))
                .GroupBy(a => a.EntityId).Select(x => new { Id = x.Key, N = x.Count() }).ToDictionaryAsync(x => x.Id, x => x.N, ct);
            return Results.Ok(rows.Where(r => quals.ContainsKey(r.QualificationId))
                .OrderBy(r => quals[r.QualificationId].Code).ThenByDescending(r => r.IssuedOn).ThenByDescending(r => r.ExpiresOn ?? DateOnly.MaxValue).ThenByDescending(r => r.CreatedAt)
                .Select(r => RecordView(r, quals[r.QualificationId], today, files.GetValueOrDefault(r.Id))));
        }).WithTags("Qualifications").RequirePermission(Permissions.PeopleView);

        api.MapPost("/employees/{id:guid}/qualifications", async (Guid id, EmployeeQualificationInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            if (!await db.Employees.AnyAsync(e => e.Id == id, ct)) return Results.NotFound();
            var today = await TodayAsync(db, ct);
            var (v, q) = await ValidateRecordAsync(db, i, today, ct);
            if (!v.IsValid) return v.Problem();
            var r = new EmployeeQualification { EmployeeId = id, QualificationId = q!.Id };
            ApplyRecord(r, i, q);
            db.EmployeeQualifications.Add(r);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/employee-qualifications/{r.Id}", RecordView(r, q, today, 0));
        }).WithTags("Qualifications").RequirePermission(Permissions.PeopleManage);

        var g = api.MapGroup("/employee-qualifications").WithTags("Qualifications");

        g.MapPut("/{id:guid}", async (Guid id, EmployeeQualificationInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var r = await db.EmployeeQualifications.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (r is null) return Results.NotFound();
            if (Stale(r.RowVersion, i.RowVersion)) throw new DomainException(Changed, 409);
            var today = await TodayAsync(db, ct);
            var (v, q) = await ValidateRecordAsync(db, i, today, ct);
            if (!v.IsValid) return v.Problem();
            r.QualificationId = q!.Id;
            ApplyRecord(r, i, q);
            await db.SaveChangesAsync(ct);
            var files = await db.Attachments.CountAsync(a => a.EntityType == RecordFiles && a.EntityId == id, ct);
            return Results.Ok(RecordView(r, q, today, files));
        }).RequirePermission(Permissions.PeopleManage);

        g.MapDelete("/{id:guid}", async (Guid id, CmmsDbContext db, IFileStorage storage, ILoggerFactory logs, CancellationToken ct) =>
        {
            var r = await db.EmployeeQualifications.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (r is null) return Results.NotFound();
            // The record's files go with it: the rows with the record, the stored files after the save (so a failed save leaves no row pointing at a gone file).
            var files = await db.Attachments.Where(a => a.EntityType == RecordFiles && a.EntityId == id).ToListAsync(ct);
            db.Attachments.RemoveRange(files);
            db.EmployeeQualifications.Remove(r);
            await db.SaveChangesAsync(ct);
            var log = logs.CreateLogger(nameof(QualificationEndpoints));
            foreach (var f in files)
            {
                try { await storage.DeleteAsync(f.StorageKey, ct); }
                catch (Exception ex) { log.LogWarning(ex, "A qualification record's file {Key} could not be deleted", f.StorageKey); }
            }
            return Results.NoContent();
        }).RequirePermission(Permissions.PeopleManage);
    }

    private static async Task<(Validator V, Qualification? Q)> ValidateRecordAsync(CmmsDbContext db, EmployeeQualificationInput i, DateOnly today, CancellationToken ct)
    {
        var v = new Validator();
        Qualification? q = null;
        if (i.QualificationId == Guid.Empty) v.Add("qualificationId", ChooseQualification);
        else if ((q = await db.Qualifications.AsNoTracking().FirstOrDefaultAsync(x => x.Id == i.QualificationId, ct)) is null) v.Add("qualificationId", UnknownQualification);
        v.MaxLength("number", i.Number.Clean(), "Number", MaxNumber).MaxLength("issuedBy", i.IssuedBy.Clean(), "Issuing body", MaxIssuedBy).MaxLength("notes", i.Notes.Clean(), "Notes", MaxNotes);
        if (i.IssuedOn == default) v.Add("issuedOn", "Issue date is required.");
        else if (i.IssuedOn > today.AddYears(1)) v.Add("issuedOn", QualificationRules.IssueAhead);
        else if (i.ExpiresOn is { } end)
        {
            if (end < i.IssuedOn) v.Add("expiresOn", QualificationRules.ExpiryBeforeIssue);
            else if (end > i.IssuedOn.AddYears(50)) v.Add("expiresOn", QualificationRules.ExpiryTooFar);
        }
        return (v, q);
    }

    private static void ApplyRecord(EmployeeQualification r, EmployeeQualificationInput i, Qualification q)
    {
        r.Number = i.Number.Clean(); r.IssuedOn = i.IssuedOn; r.IssuedBy = i.IssuedBy.Clean(); r.Notes = i.Notes.Clean();
        r.ExpiresOn = i.ExpiresOn ?? QualificationRules.DefaultExpiry(i.IssuedOn, q.ValidityMonths);
    }

    /// <summary>One record on its own: its state today (valid, ending in N days, ended, not started).</summary>
    private static object RecordView(EmployeeQualification r, Qualification q, DateOnly today, int files) => new
    {
        r.Id, r.EmployeeId, r.QualificationId, QualificationCode = q.Code, QualificationName = Bilingual.Pick(q.Name, q.NameAr), q.Kind,
        r.Number, r.IssuedOn, r.ExpiresOn, r.IssuedBy, r.Notes,
        State = StateView(QualificationRules.StateOf([new QualificationRecord(r.EmployeeId, r.QualificationId, r.IssuedOn, r.ExpiresOn)], r.EmployeeId, r.QualificationId, today, q.RemindDays)),
        FileCount = files, RowVersion = Convert.ToBase64String(r.RowVersion),
    };

    /// <summary>
    /// The phone bundle's "my qualifications": for each active qualification the person has records of, the record that matters today (the valid one ending
    /// last, else the one starting next, else the one that ended last) with the person's state for it.
    /// </summary>
    internal static async Task<List<object>> MineAsync(CmmsDbContext db, Guid employeeId, CancellationToken ct)
    {
        var records = await db.EmployeeQualifications.AsNoTracking().Where(r => r.EmployeeId == employeeId).ToListAsync(ct);
        if (records.Count == 0) return [];
        var ids = records.Select(r => r.QualificationId).Distinct().ToList();
        var quals = await db.Qualifications.AsNoTracking().Where(q => q.IsActive && ids.Contains(q.Id)).ToListAsync(ct);
        var recordIds = records.Select(r => r.Id).ToList();
        var files = (await db.Attachments.AsNoTracking().Where(a => a.EntityType == RecordFiles && recordIds.Contains(a.EntityId)).OrderBy(a => a.CreatedAt)
            .Select(a => new { a.EntityId, a.Id }).ToListAsync(ct)).ToLookup(a => a.EntityId, a => a.Id);
        var today = await TodayAsync(db, ct);
        var mine = new List<object>();
        foreach (var q in quals.OrderBy(q => q.Name))
        {
            var of = records.Where(r => r.QualificationId == q.Id).ToList();
            var state = QualificationRules.StateOf(of.Select(r => new QualificationRecord(r.EmployeeId, r.QualificationId, r.IssuedOn, r.ExpiresOn)), employeeId, q.Id, today, q.RemindDays);
            var shown = of.Where(r => r.IssuedOn <= today && (r.ExpiresOn is not { } e || today <= e)).OrderBy(r => r.ExpiresOn ?? DateOnly.MaxValue).LastOrDefault()
                ?? of.Where(r => r.IssuedOn > today).OrderBy(r => r.IssuedOn).FirstOrDefault()
                ?? of.OrderBy(r => r.ExpiresOn ?? DateOnly.MaxValue).Last();
            mine.Add(new
            {
                QualificationId = q.Id, Name = Bilingual.Pick(q.Name, q.NameAr), q.Kind, shown.Number, shown.IssuedOn, shown.ExpiresOn,
                State = state.Status, state.DaysLeft, FileIds = files[shown.Id].ToList(),
            });
        }
        return mine;
    }

    // ---------------- Crew types ----------------

    private static void MapCrewTypes(RouteGroupBuilder api)
    {
        var g = api.MapGroup("/crew-types").WithTags("Qualifications");

        g.MapGet("/", async (bool? active, CmmsDbContext db, CancellationToken ct) =>
        {
            var q = db.CrewTypes.AsNoTracking();
            if (active is { } a) q = q.Where(x => x.IsActive == a);
            var rows = await q.OrderBy(x => x.Code).ToListAsync(ct);
            var quals = await db.Qualifications.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
            var teams = await db.Teams.AsNoTracking().Where(t => t.CrewTypeId != null).Select(t => new { t.Id, t.Name, CrewTypeId = t.CrewTypeId!.Value, t.IsActive, t.MemberIds }).ToListAsync(ct);
            var missing = await MissingAsync(db, rows, teams.Where(t => t.IsActive).Select(t => (t.Name, t.CrewTypeId, t.MemberIds)).ToList(), quals, ct);
            return rows.Select(x => new
            {
                x.Id, x.Code, Name = Bilingual.Pick(x.Name, x.NameAr), x.NameAr, x.QualificationIds,
                Qualifications = x.QualificationIds.Where(quals.ContainsKey).Select(i => new { Id = i, Name = Bilingual.Pick(quals[i].Name, quals[i].NameAr) }),
                x.IsActive, Teams = teams.Count(t => t.CrewTypeId == x.Id), Missing = missing.GetValueOrDefault(x.Id) ?? [], RowVersion = Convert.ToBase64String(x.RowVersion),
            });
        }).RequirePermission(Permissions.PeopleView);

        g.MapPost("/", async (CrewTypeInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var v = await ValidateAsync(db, i, null, ct);
            if (await db.CrewTypes.CountAsync(ct) >= MaxCrewTypes) v.Add("code", QualificationRules.TooManyCrewTypes);
            if (!v.IsValid) return v.Problem();
            var x = new CrewType { Code = "", Name = "" };
            Apply(x, i);
            db.CrewTypes.Add(x);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/crew-types/{x.Id}", CrewView(x));
        }).RequirePermission(Permissions.PeopleManage);

        g.MapPut("/{id:guid}", async (Guid id, CrewTypeInput i, CmmsDbContext db, CancellationToken ct) =>
        {
            var x = await db.CrewTypes.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (x is null) return Results.NotFound();
            if (Stale(x.RowVersion, i.RowVersion)) throw new DomainException(Changed, 409);
            var v = await ValidateAsync(db, i, id, ct);
            if (!v.IsValid) return v.Problem();
            Apply(x, i);
            await db.SaveChangesAsync(ct);
            return Results.Ok(CrewView(x));
        }).RequirePermission(Permissions.PeopleManage);

        g.MapDelete("/{id:guid}", async (Guid id, CmmsDbContext db, CancellationToken ct) =>
        {
            var x = await db.CrewTypes.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (x is null) return Results.NotFound();
            // Every team of this type counts, at every site: deleting the type would leave them pointing at nothing.
            var teams = await db.Teams.AllSites().CountAsync(t => t.CrewTypeId == id, ct);
            if (teams > 0) throw new DomainException(string.Format(CrewTypeInUse, teams), 409);
            db.CrewTypes.Remove(x);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.PeopleManage);
    }

    /// <summary>
    /// For each crew type: the active members of its active teams who don't hold one of its active qualifications today, one line per person and
    /// qualification (team members who are inactive are left out).
    /// </summary>
    private static async Task<Dictionary<Guid, List<object>>> MissingAsync(CmmsDbContext db, List<CrewType> types, List<(string Team, Guid CrewTypeId, List<Guid> MemberIds)> teams,
        Dictionary<Guid, Qualification> quals, CancellationToken ct)
    {
        var result = new Dictionary<Guid, List<object>>();
        var withTeams = types.Where(t => t.QualificationIds.Count > 0 && teams.Any(x => x.CrewTypeId == t.Id)).ToList();
        if (withTeams.Count == 0) return result;
        var memberIds = teams.Where(t => withTeams.Any(w => w.Id == t.CrewTypeId)).SelectMany(t => t.MemberIds).Distinct().ToList();
        var people = await db.Employees.AsNoTracking().Where(e => e.IsActive && memberIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var records = (await db.EmployeeQualifications.AsNoTracking().Where(r => memberIds.Contains(r.EmployeeId)).ToListAsync(ct))
            .Select(r => new QualificationRecord(r.EmployeeId, r.QualificationId, r.IssuedOn, r.ExpiresOn)).ToList();
        var today = await TodayAsync(db, ct);
        var active = quals.Values.Where(q => q.IsActive).Select(q => q.Id).ToHashSet();
        foreach (var type in withTeams)
        {
            var needs = QualificationRules.Merge(type.QualificationIds, [], active);
            var lines = new List<object>();
            foreach (var team in teams.Where(t => t.CrewTypeId == type.Id))
                foreach (var gap in QualificationRules.Gaps(needs, records, team.MemberIds.Where(people.ContainsKey).ToList(), today))
                    lines.Add(new { gap.EmployeeId, Name = people[gap.EmployeeId], TeamName = team.Team, Qualification = Bilingual.Pick(quals[gap.QualificationId].Name, quals[gap.QualificationId].NameAr), State = StateView(gap.State) });
            if (lines.Count > 0) result[type.Id] = lines;
        }
        return result;
    }

    private static async Task<Validator> ValidateAsync(CmmsDbContext db, CrewTypeInput i, Guid? id, CancellationToken ct)
    {
        var v = new Validator();
        v.Required("code", i.Code, "Code", MaxCode).Required("name", i.Name, "Name", MaxName).MaxLength("nameAr", i.NameAr.Clean(), "Arabic name", MaxName);
        var listed = (i.QualificationIds ?? []).Distinct().ToList();
        if (listed.Count > MaxListed) v.Add("qualificationIds", QualificationRules.TooManyListed);
        else if (listed.Count > 0 && await db.Qualifications.CountAsync(q => listed.Contains(q.Id), ct) != listed.Count) v.Add("qualificationIds", UnknownQualification);
        if (i.Code.Clean() is { } code && code.Length <= MaxCode && await db.CrewTypes.AnyAsync(x => x.Code == code && x.Id != (id ?? Guid.Empty), ct))
            v.Add("code", $"{code} is already used.");
        return v;
    }

    private static void Apply(CrewType x, CrewTypeInput i)
    {
        x.Code = i.Code.Trim(); x.Name = i.Name.Trim(); x.NameAr = i.NameAr.Clean(); x.IsActive = i.IsActive;
        x.QualificationIds = (i.QualificationIds ?? []).Distinct().ToList();
    }

    private static object CrewView(CrewType x) => new
    {
        x.Id, x.Code, Name = Bilingual.Pick(x.Name, x.NameAr), x.NameAr, x.QualificationIds, x.IsActive, RowVersion = Convert.ToBase64String(x.RowVersion),
    };
}
