using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.People;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.41.0 Task 3: the qualification catalogue, a person's records and their files, crew types, the phone bundle's "my qualifications" and what
/// anonymising does to a person's records.
/// </summary>
public class QualificationCatalogTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Changed = "This record was changed by someone else. Reload it and try again.";
    private static readonly byte[] Pdf = "%PDF-1.4\n% licence scan\n%%EOF"u8.ToArray();

    // ---------------- Helpers ----------------

    private static object QBody(string code, string name = "Electrical licence", string? nameAr = "رخصة كهربائية", string kind = "Licence", int? months = 36, int remind = 30,
        bool isActive = true, string? rowVersion = null) => new { code, name, nameAr, kind, validityMonths = months, remindDays = remind, isActive, rowVersion };

    private static async Task<Guid> QualificationAsync(HttpClient c, string code, string name = "Electrical licence", int? months = 36, int remind = 30) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/qualifications", QBody(code, name, null, "Licence", months, remind))));

    private static object RBody(Guid qualification, DateOnly issued, DateOnly? expires = null, string? number = null, string? issuedBy = null, string? notes = null, string? rowVersion = null) =>
        new { qualificationId = qualification, number, issuedOn = Iso(issued), expiresOn = expires is { } e ? Iso(e) : null, issuedBy, notes, rowVersion };

    private static async Task<JsonElement> RecordAsync(HttpClient c, Guid employee, Guid qualification, DateOnly issued, DateOnly? expires = null, string? number = null, string? issuedBy = null, string? notes = null) =>
        await Ok(await c.PostAsJsonAsync($"/api/employees/{employee}/qualifications", RBody(qualification, issued, expires, number, issuedBy, notes)));

    /// <summary>The title and every field message of a problem answer.</summary>
    private static List<string> Messages(string body)
    {
        var root = JsonDocument.Parse(body).RootElement;
        var all = new List<string>();
        if (root.TryGetProperty("title", out var title)) all.Add(title.GetString()!);
        if (root.TryGetProperty("errors", out var errors))
            foreach (var field in errors.EnumerateObject()) foreach (var m in field.Value.EnumerateArray()) all.Add(m.GetString()!);
        return all;
    }

    private static async Task<List<string>> RefusedAsync(HttpResponseMessage r, HttpStatusCode status = HttpStatusCode.BadRequest)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode}: {body}");
        return Messages(body);
    }

    private static async Task UploadAsync(HttpClient c, Guid record, string name = "licence.pdf", HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var form = new MultipartFormDataContent { { new StringContent("EmployeeQualification"), "entityType" }, { new StringContent(record.ToString()), "entityId" } };
        var file = new ByteArrayContent(Pdf);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "files", name);
        var r = await c.PostAsync("/api/attachments", form);
        Assert.True(r.StatusCode == expected, $"expected {(int)expected}, got {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
    }

    private IFileStorage Storage => fx.Factory!.Services.GetRequiredService<IFileStorage>();

    private async Task<bool> StoredAsync(string key)
    {
        await using var s = await Storage.OpenReadAsync(key);
        return s is not null;
    }

    private Task<List<string>> KeysAsync(Guid record) => DbAsync(fx, db => db.Attachments.IgnoreQueryFilters().Where(a => a.EntityType == "EmployeeQualification" && a.EntityId == record).Select(a => a.StorageKey).ToListAsync());

    private Task Deactivate(Guid employee) => DbAsync(fx, db => db.Employees.IgnoreQueryFilters().Where(x => x.Id == employee).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false)));

    // ---------------- The catalogue ----------------

    [SkippableFact]
    public async Task The_catalogue_round_trips_in_both_languages()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);

        var created = await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications", QBody("ELIC")));
        Assert.Equal(("ELIC", "Electrical licence", "رخصة كهربائية", "Licence", 36, 30, true),
            (created.GetProperty("code").GetString(), created.GetProperty("name").GetString(), created.GetProperty("nameAr").GetString(), created.GetProperty("kind").GetString(),
                created.GetProperty("validityMonths").GetInt32(), created.GetProperty("remindDays").GetInt32(), created.GetProperty("isActive").GetBoolean()));

        var english = (await Ok(await org.Admin.GetAsync("/api/qualifications"))).EnumerateArray().Single();
        Assert.Equal("Electrical licence", english.GetProperty("name").GetString());
        Assert.Equal("رخصة كهربائية", english.GetProperty("nameAr").GetString());
        Assert.Equal((0, 0, 0), (english.GetProperty("usedBy").GetProperty("templates").GetInt32(), english.GetProperty("usedBy").GetProperty("permitTypes").GetInt32(), english.GetProperty("usedBy").GetProperty("people").GetInt32()));

        var arabic = (await Ok(await org.Admin.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/qualifications") { Headers = { { "Accept-Language", "ar" } } }))).EnumerateArray().Single();
        // Editing needs both texts as stored, whatever the reader's language.
        Assert.Equal(("Electrical licence", "رخصة كهربائية"), (arabic.GetProperty("name").GetString(), arabic.GetProperty("nameAr").GetString()));

        // Changing it keeps both names; the active filter works.
        var id = Id(created);
        var saved = await Ok(await org.Admin.PutAsJsonAsync($"/api/qualifications/{id}", QBody("ELIC", "Electrical licence (HV)", "رخصة كهربائية عالية الجهد", "Certificate", null, 0, false, created.GetProperty("rowVersion").GetString())));
        Assert.Equal(("Certificate", false, 0), (saved.GetProperty("kind").GetString(), saved.GetProperty("isActive").GetBoolean(), saved.GetProperty("remindDays").GetInt32()));
        Assert.Equal(JsonValueKind.Null, saved.GetProperty("validityMonths").ValueKind);
        Assert.Empty((await Ok(await org.Admin.GetAsync("/api/qualifications?active=true"))).EnumerateArray());
        Assert.Single((await Ok(await org.Admin.GetAsync("/api/qualifications?active=false"))).EnumerateArray());
    }

    [SkippableFact]
    public async Task Limits_are_checked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);

        Assert.Contains("Code must be at most 20 characters.", await RefusedAsync(await org.Admin.PostAsJsonAsync("/api/qualifications", QBody(new string('C', 21)))));
        Assert.Contains("Name must be at most 100 characters.", await RefusedAsync(await org.Admin.PostAsJsonAsync("/api/qualifications", QBody("LONG", new string('N', 101)))));
        Assert.Contains("Validity must be between 1 and 120 months.", await RefusedAsync(await org.Admin.PostAsJsonAsync("/api/qualifications", QBody("V0", months: 0))));
        Assert.Contains("Validity must be between 1 and 120 months.", await RefusedAsync(await org.Admin.PostAsJsonAsync("/api/qualifications", QBody("V121", months: 121))));
        Assert.Contains("Remind days must be between 0 and 180.", await RefusedAsync(await org.Admin.PostAsJsonAsync("/api/qualifications", QBody("R181", remind: 181))));
        // The edges are fine.
        await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications", QBody("V1", months: 1, remind: 0)));
        await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications", QBody("V120", months: 120, remind: 180)));

        var elic = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications", QBody("ELIC"))));
        Assert.Contains("ELIC is already used.", await RefusedAsync(await org.Admin.PostAsJsonAsync("/api/qualifications", QBody("ELIC", "Another"))));

        // A person's record.
        var (emp, _) = await EmployeeAsync(org.Admin, "E1");
        var url = $"/api/employees/{emp}/qualifications";
        Assert.Contains("Number must be at most 50 characters.", await RefusedAsync(await org.Admin.PostAsJsonAsync(url, RBody(elic, Today, number: new string('9', 51)))));
        Assert.Contains("The issue date can be at most a year ahead.", await RefusedAsync(await org.Admin.PostAsJsonAsync(url, RBody(elic, Today.AddYears(1).AddDays(1)))));
        Assert.Contains("The expiry can't be before the issue date.", await RefusedAsync(await org.Admin.PostAsJsonAsync(url, RBody(elic, Today, Today.AddDays(-1)))));
        Assert.Contains("The expiry must be within 50 years of the issue date.", await RefusedAsync(await org.Admin.PostAsJsonAsync(url, RBody(elic, Today, Today.AddYears(50).AddDays(1)))));
        // The edges are fine: a year ahead, 50 years out.
        await Ok(await org.Admin.PostAsJsonAsync(url, RBody(elic, Today.AddYears(1))));
        await Ok(await org.Admin.PostAsJsonAsync(url, RBody(elic, Today, Today.AddYears(50))));

        // A crew type: eleven qualifications are too many; the 101st crew type is refused.
        var eleven = Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).ToList();
        Assert.Contains("At most 10 qualifications.", await RefusedAsync(await org.Admin.PostAsJsonAsync("/api/crew-types", new { code = "BIG", name = "Big crew", qualificationIds = eleven })));
        await DbAsync(fx, async db =>
        {
            db.CrewTypes.AddRange(Enumerable.Range(1, 100).Select(n => new CrewType { TenantId = org.Tenant, Code = $"CT{n:D3}", Name = $"Crew {n}" }));
            return await db.SaveChangesAsync();
        });
        Assert.Contains("An organization can have at most 100 crew types.", await RefusedAsync(await org.Admin.PostAsJsonAsync("/api/crew-types", new { code = "ONE-MORE", name = "One more" })));

        // The 301st qualification: fill the organization up to 300.
        var count = await DbAsync(fx, db => db.Qualifications.IgnoreQueryFilters().CountAsync(q => q.TenantId == org.Tenant && !q.IsDeleted));
        await DbAsync(fx, async db =>
        {
            db.Qualifications.AddRange(Enumerable.Range(1, 300 - count).Select(n => new Qualification { TenantId = org.Tenant, Code = $"FILL{n:D3}", Name = $"Filler {n}" }));
            return await db.SaveChangesAsync();
        });
        Assert.Contains("An organization can have at most 300 qualifications.", await RefusedAsync(await org.Admin.PostAsJsonAsync("/api/qualifications", QBody("LAST"))));
    }

    [SkippableFact]
    public async Task A_record_defaults_its_expiry()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (emp, _) = await EmployeeAsync(org.Admin, "E1");
        var elic = await QualificationAsync(org.Admin, "ELIC", months: 36);
        var forever = await QualificationAsync(org.Admin, "SAFE", "Site induction", months: null);

        var r = await RecordAsync(org.Admin, emp, elic, new DateOnly(2026, 1, 10));
        Assert.Equal("2029-01-09", r.GetProperty("expiresOn").GetString());
        // An expiry typed in is kept.
        var typed = await RecordAsync(org.Admin, emp, elic, new DateOnly(2026, 1, 10), new DateOnly(2027, 5, 1));
        Assert.Equal("2027-05-01", typed.GetProperty("expiresOn").GetString());
        // A qualification without months never ends by itself.
        var never = await RecordAsync(org.Admin, emp, forever, new DateOnly(2026, 1, 10));
        Assert.Equal(JsonValueKind.Null, never.GetProperty("expiresOn").ValueKind);
        // Saving a record again with no expiry gives it the default again.
        var again = await Ok(await org.Admin.PutAsJsonAsync($"/api/employee-qualifications/{Id(typed)}", RBody(elic, new DateOnly(2026, 2, 1), rowVersion: typed.GetProperty("rowVersion").GetString())));
        Assert.Equal("2029-01-31", again.GetProperty("expiresOn").GetString());
    }

    [SkippableFact]
    public async Task Renewals_are_new_records()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (emp, _) = await EmployeeAsync(org.Admin, "E1");
        var elic = await QualificationAsync(org.Admin, "ELIC", months: 36, remind: 30);

        await RecordAsync(org.Admin, emp, elic, Today.AddYears(-4), number: "OLD-1");
        await RecordAsync(org.Admin, emp, elic, Today.AddDays(-5), number: "NEW-2");

        var list = (await Ok(await org.Admin.GetAsync($"/api/employees/{emp}/qualifications"))).EnumerateArray().ToList();
        Assert.Equal(["NEW-2", "OLD-1"], list.Select(x => x.GetProperty("number").GetString()));
        Assert.Equal("Valid", list[0].GetProperty("state").GetProperty("status").GetString());
        var old = list[1].GetProperty("state");
        Assert.Equal("Ended", old.GetProperty("status").GetString());
        Assert.Equal(Iso(Today.AddYears(-4).AddMonths(36).AddDays(-1)), old.GetProperty("on").GetString());
        Assert.Equal(("ELIC", "Licence"), (list[0].GetProperty("qualificationCode").GetString(), list[0].GetProperty("kind").GetString()));

        // A record that ends soon says how many days are left.
        var soon = await RecordAsync(org.Admin, emp, elic, Today.AddDays(-100), Today.AddDays(10));
        Assert.Equal(("Ending", 10), (soon.GetProperty("state").GetProperty("status").GetString(), soon.GetProperty("state").GetProperty("daysLeft").GetInt32()));
        // A missing person has no list.
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.GetAsync($"/api/employees/{Guid.NewGuid()}/qualifications")).StatusCode);
    }

    [SkippableFact]
    public async Task Deleting_a_used_qualification_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var used = await QualificationAsync(org.Admin, "ELIC");
        var spare = await QualificationAsync(org.Admin, "SPARE", "Spare");
        var (ali, _) = await EmployeeAsync(org.Admin, "E1");
        var (omar, _) = await EmployeeAsync(org.Admin, "E2");
        await RecordAsync(org.Admin, ali, used, Today.AddDays(-30));
        await RecordAsync(org.Admin, omar, used, Today.AddDays(-30));
        await RecordAsync(org.Admin, omar, used, Today.AddDays(-400)); // one person with two records counts once
        var task = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/pm-tasks", new { code = "T1", name = "Coil clean", steps = new[] { "Clean" } })));
        await DbAsync(fx, async db =>
        {
            (await db.PmTasks.IgnoreQueryFilters().SingleAsync(t => t.Id == task)).QualificationIds = [used];
            (await db.PermitTypes.IgnoreQueryFilters().FirstAsync(t => t.TenantId == org.Tenant && t.Code == "HOT")).QualificationIds = [used];
            return await db.SaveChangesAsync();
        });

        var row = (await Ok(await org.Admin.GetAsync("/api/qualifications"))).EnumerateArray().Single(x => x.GetProperty("code").GetString() == "ELIC").GetProperty("usedBy");
        Assert.Equal((1, 1, 2), (row.GetProperty("templates").GetInt32(), row.GetProperty("permitTypes").GetInt32(), row.GetProperty("people").GetInt32()));

        var refused = await RefusedAsync(await org.Admin.DeleteAsync($"/api/qualifications/{used}"), HttpStatusCode.Conflict);
        Assert.Contains("This qualification is needed by 1 templates and 1 permit types, or held by 2 people. Mark it inactive instead.", refused);
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/qualifications/{spare}")).StatusCode);
        Assert.Equal(["ELIC"], (await Ok(await org.Admin.GetAsync("/api/qualifications"))).EnumerateArray().Select(x => x.GetProperty("code").GetString()));
        // Its code is free again.
        await QualificationAsync(org.Admin, "SPARE", "Spare again");
    }

    [SkippableFact]
    public async Task Files_follow_people_permissions()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (emp, _) = await EmployeeAsync(org.Admin, "E1");
        var elic = await QualificationAsync(org.Admin, "ELIC");
        var record = Id(await RecordAsync(org.Admin, emp, elic, Today.AddDays(-10)));
        var tech = await UserAsync(fx, org.Admin, "Technician");
        var manager = await UserAsync(fx, org.Admin, "Maintenance Manager");

        await UploadAsync(manager.Client, record);
        // Someone who can only see people sees the list and the file, but can't add or remove.
        var files = await Ok(await tech.Client.GetAsync($"/api/attachments?entityType=EmployeeQualification&entityId={record}"));
        var file = files.EnumerateArray().Single();
        Assert.Equal("licence.pdf", file.GetProperty("fileName").GetString());
        var content = await tech.Client.GetAsync($"/api/attachments/{Id(file)}/content");
        Assert.Equal(HttpStatusCode.OK, content.StatusCode);
        Assert.Equal(Pdf, await content.Content.ReadAsByteArrayAsync());
        await UploadAsync(tech.Client, record, "other.pdf", HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.DeleteAsync($"/api/attachments/{Id(file)}")).StatusCode);

        // The person's list counts the file.
        var list = (await Ok(await tech.Client.GetAsync($"/api/employees/{emp}/qualifications"))).EnumerateArray().Single();
        Assert.Equal(1, list.GetProperty("fileCount").GetInt32());
        // The technician can't change the catalogue or a record either.
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.PostAsJsonAsync("/api/qualifications", QBody("NOPE"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.PostAsJsonAsync($"/api/employees/{emp}/qualifications", RBody(elic, Today))).StatusCode);

        // Deleting the record takes its file with it, row and stored file.
        var key = (await KeysAsync(record)).Single();
        Assert.True(await StoredAsync(key));
        Assert.Equal(HttpStatusCode.NoContent, (await manager.Client.DeleteAsync($"/api/employee-qualifications/{record}")).StatusCode);
        Assert.Empty(await KeysAsync(record));
        Assert.False(await StoredAsync(key));
        Assert.Empty((await Ok(await tech.Client.GetAsync($"/api/employees/{emp}/qualifications"))).EnumerateArray());
    }

    [SkippableFact]
    public async Task A_stale_row_version_answers_409()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (emp, _) = await EmployeeAsync(org.Admin, "E1");

        var q = await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications", QBody("ELIC")));
        var qOld = q.GetProperty("rowVersion").GetString();
        await Ok(await org.Admin.PutAsJsonAsync($"/api/qualifications/{Id(q)}", QBody("ELIC", "Electrical licence 2", rowVersion: qOld)));
        Assert.Contains(Changed, await RefusedAsync(await org.Admin.PutAsJsonAsync($"/api/qualifications/{Id(q)}", QBody("ELIC", "Electrical licence 3", rowVersion: qOld)), HttpStatusCode.Conflict));

        var r = await RecordAsync(org.Admin, emp, Id(q), Today.AddDays(-3), number: "A");
        var rOld = r.GetProperty("rowVersion").GetString();
        await Ok(await org.Admin.PutAsJsonAsync($"/api/employee-qualifications/{Id(r)}", RBody(Id(q), Today.AddDays(-3), number: "B", rowVersion: rOld)));
        Assert.Contains(Changed, await RefusedAsync(await org.Admin.PutAsJsonAsync($"/api/employee-qualifications/{Id(r)}", RBody(Id(q), Today.AddDays(-3), number: "C", rowVersion: rOld)), HttpStatusCode.Conflict));

        var c = await Ok(await org.Admin.PostAsJsonAsync("/api/crew-types", new { code = "ELEC", name = "Electrical crew" }));
        var cOld = c.GetProperty("rowVersion").GetString();
        await Ok(await org.Admin.PutAsJsonAsync($"/api/crew-types/{Id(c)}", new { code = "ELEC", name = "Electrical crew 2", qualificationIds = new[] { Id(q) }, isActive = true, rowVersion = cOld }));
        Assert.Contains(Changed, await RefusedAsync(await org.Admin.PutAsJsonAsync($"/api/crew-types/{Id(c)}", new { code = "ELEC", name = "Electrical crew 3", qualificationIds = new[] { Id(q) }, isActive = true, rowVersion = cOld }), HttpStatusCode.Conflict));
    }

    // ---------------- Crew types ----------------

    [SkippableFact]
    public async Task A_crew_type_lists_who_lacks_its_qualifications_and_is_kept_while_used()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var elic = await QualificationAsync(org.Admin, "ELIC");
        var (ali, _) = await EmployeeAsync(org.Admin, "E1");
        var (omar, _) = await EmployeeAsync(org.Admin, "E2");
        await RecordAsync(org.Admin, ali, elic, Today.AddDays(-30));
        var crew = await Ok(await org.Admin.PostAsJsonAsync("/api/crew-types", new { code = "ELEC", name = "Electrical crew", nameAr = "طاقم كهرباء", qualificationIds = new[] { elic, elic } }));
        Assert.Equal([elic], crew.GetProperty("qualificationIds").EnumerateArray().Select(x => x.GetGuid()));
        Assert.Contains("ELEC is already used.", await RefusedAsync(await org.Admin.PostAsJsonAsync("/api/crew-types", new { code = "ELEC", name = "Again" })));
        Assert.Contains("Unknown qualification.", await RefusedAsync(await org.Admin.PostAsJsonAsync("/api/crew-types", new { code = "X", name = "X", qualificationIds = new[] { Guid.NewGuid() } })));

        await DbAsync(fx, async db =>
        {
            db.Teams.Add(new Team { TenantId = org.Tenant, Code = "TM1", Name = "Night shift", MemberIds = [ali, omar], CrewTypeId = Id(crew) });
            return await db.SaveChangesAsync();
        });
        var listed = (await Ok(await org.Admin.GetAsync("/api/crew-types"))).EnumerateArray().Single();
        Assert.Equal(1, listed.GetProperty("teams").GetInt32());
        var missing = listed.GetProperty("missing").EnumerateArray().Single();
        Assert.Equal((omar, "Night shift", "Electrical licence", "None"),
            (missing.GetProperty("employeeId").GetGuid(), missing.GetProperty("teamName").GetString(), missing.GetProperty("qualification").GetString(), missing.GetProperty("state").GetProperty("status").GetString()));

        // A crew type of a team is kept: it can only be made inactive.
        Assert.Contains("This crew type is used by 1 teams. Mark it inactive instead.", await RefusedAsync(await org.Admin.DeleteAsync($"/api/crew-types/{Id(crew)}"), HttpStatusCode.Conflict));
        var spare = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/crew-types", new { code = "SPARE", name = "Spare" })));
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/crew-types/{spare}")).StatusCode);
        Assert.Single((await Ok(await org.Admin.GetAsync("/api/crew-types?active=true"))).EnumerateArray());
    }

    // ---------------- Anonymising ----------------

    [SkippableFact]
    public async Task Anonymising_clears_records()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (emp, _) = await EmployeeAsync(org.Admin, "E-077");
        var (other, _) = await EmployeeAsync(org.Admin, "E-078");
        var elic = await QualificationAsync(org.Admin, "ELIC");
        var mine = Id(await RecordAsync(org.Admin, emp, elic, new DateOnly(2025, 3, 1), number: "LIC-998877", issuedBy: "Ministry of Electricity", notes: "Renewal due"));
        var theirs = Id(await RecordAsync(org.Admin, other, elic, new DateOnly(2025, 3, 1), number: "LIC-112233", issuedBy: "Ministry of Electricity", notes: "Keep"));
        await UploadAsync(org.Admin, mine);
        await UploadAsync(org.Admin, mine, "page2.pdf");
        await UploadAsync(org.Admin, theirs);
        var myKeys = await KeysAsync(mine);
        var theirKey = (await KeysAsync(theirs)).Single();
        Assert.Equal(2, myKeys.Count);
        foreach (var k in myKeys) Assert.True(await StoredAsync(k));

        await Deactivate(emp);
        await Ok(await org.Admin.PostAsJsonAsync("/api/anonymise", new { employeeId = emp, confirm = "E-077" }));

        var after = await DbAsync(fx, db => db.EmployeeQualifications.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == mine));
        Assert.Equal((new DateOnly(2025, 3, 1), new DateOnly(2028, 2, 29)), (after.IssuedOn, after.ExpiresOn!.Value));
        Assert.Null(after.Number);
        Assert.Null(after.IssuedBy);
        Assert.Null(after.Notes);
        Assert.Empty(await KeysAsync(mine));
        foreach (var k in myKeys) Assert.False(await StoredAsync(k));
        // Someone else's record and file are untouched.
        var kept = await DbAsync(fx, db => db.EmployeeQualifications.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == theirs));
        Assert.Equal(("LIC-112233", "Ministry of Electricity", "Keep"), (kept.Number, kept.IssuedBy, kept.Notes));
        Assert.True(await StoredAsync(theirKey));
    }

    [SkippableFact]
    public async Task Anonymising_that_rolls_back_keeps_the_files()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (emp, _) = await EmployeeAsync(org.Admin, "E-090");
        var elic = await QualificationAsync(org.Admin, "ELIC");
        var record = Id(await RecordAsync(org.Admin, emp, elic, new DateOnly(2025, 3, 1), number: "LIC-445566", issuedBy: "Ministry", notes: "n"));
        await UploadAsync(org.Admin, record);
        var key = (await KeysAsync(record)).Single();
        await Deactivate(emp);

        // The write that closes the person's record (after the records step) fails, so the whole transaction rolls back.
        var failing = new TouchOnce(() => throw new InvalidOperationException("Injected failure"));
        var host = await FlakyOnce.HostAsync(fx, failing, org.AdminEmail, "Passw0rd!x");
        failing.Arm("[AnonymisedAt] = @"); // after signing in, which writes to the sign-in's own row
        var r = await host.PostAsJsonAsync("/api/anonymise", new { employeeId = emp, confirm = "E-090" });

        Assert.True(failing.Fired);
        Assert.False(r.IsSuccessStatusCode);
        var row = await DbAsync(fx, db => db.EmployeeQualifications.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == record));
        Assert.Equal(("LIC-445566", "Ministry", "n"), (row.Number, row.IssuedBy, row.Notes));
        Assert.Equal([key], await KeysAsync(record));
        Assert.True(await StoredAsync(key));
        Assert.Null((await DbAsync(fx, db => db.Employees.IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.Id == emp))).AnonymisedAt);
    }

    // ---------------- The phone ----------------

    [SkippableFact]
    public async Task The_phone_bundle_lists_my_qualifications()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var tech = await UserAsync(fx, org.Admin, "Technician");
        var (emp, _) = await EmployeeAsync(org.Admin, "T1", userId: tech.Id);
        var (other, _) = await EmployeeAsync(org.Admin, "T2");
        var elic = await QualificationAsync(org.Admin, "ELIC", months: 36, remind: 30);
        var retired = await QualificationAsync(org.Admin, "OLD", "Retired course");

        // An older record that ended, and one that ends in ten days.
        await RecordAsync(org.Admin, emp, elic, Today.AddYears(-4), number: "OLD-1");
        var current = Id(await RecordAsync(org.Admin, emp, elic, Today.AddDays(-100), Today.AddDays(10), number: "NEW-2"));
        await UploadAsync(org.Admin, current);
        // An inactive qualification and someone else's record are not listed.
        await RecordAsync(org.Admin, emp, retired, Today.AddDays(-10));
        await RecordAsync(org.Admin, other, elic, Today.AddDays(-10), number: "NOT-MINE");
        var r = await Ok(await org.Admin.GetAsync($"/api/qualifications"));
        var retiredRow = r.EnumerateArray().Single(x => x.GetProperty("code").GetString() == "OLD");
        await Ok(await org.Admin.PutAsJsonAsync($"/api/qualifications/{retired}", QBody("OLD", "Retired course", null, "Training", 36, 30, false, retiredRow.GetProperty("rowVersion").GetString())));

        var bundle = await Ok(await tech.Client.GetAsync("/api/tech/bundle"));
        var mine = bundle.GetProperty("myQualifications").EnumerateArray().Single();
        Assert.Equal((elic, "Electrical licence", "Licence", "NEW-2", Iso(Today.AddDays(-100)), Iso(Today.AddDays(10)), "Ending", 10),
            (mine.GetProperty("qualificationId").GetGuid(), mine.GetProperty("name").GetString(), mine.GetProperty("kind").GetString(), mine.GetProperty("number").GetString(),
                mine.GetProperty("issuedOn").GetString(), mine.GetProperty("expiresOn").GetString(), mine.GetProperty("state").GetString(), mine.GetProperty("daysLeft").GetInt32()));
        // Both names go to the phone, which picks one in its own language (no Arabic name here).
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("nameAr").ValueKind);
        var fileIds = mine.GetProperty("fileIds").EnumerateArray().Select(x => x.GetGuid()).ToList();
        Assert.Single(fileIds);
        Assert.Equal(fileIds, (await Ok(await tech.Client.GetAsync($"/api/attachments?entityType=EmployeeQualification&entityId={current}"))).EnumerateArray().Select(Id));
    }

    [SkippableFact]
    public async Task New_organizations_get_no_catalogue()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        Assert.Empty((await Ok(await org.Admin.GetAsync("/api/qualifications"))).EnumerateArray());
        Assert.Empty((await Ok(await org.Admin.GetAsync("/api/crew-types"))).EnumerateArray());
    }

    [SkippableFact]
    public async Task An_Arabic_reader_gets_the_raw_names_of_crew_types_for_editing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var q = await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications", QBody("ELIC")));
        var crew = await Ok(await org.Admin.PostAsJsonAsync("/api/crew-types", new { code = "ELEC", name = "Electrical crew", nameAr = "طاقم كهرباء", qualificationIds = new[] { Id(q) } }));
        Assert.Equal(("Electrical crew", "طاقم كهرباء"), (crew.GetProperty("name").GetString(), crew.GetProperty("nameAr").GetString()));
        var row = (await Ok(await org.Admin.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/crew-types") { Headers = { { "Accept-Language", "ar" } } }))).EnumerateArray().Single();
        Assert.Equal(("Electrical crew", "طاقم كهرباء"), (row.GetProperty("name").GetString(), row.GetProperty("nameAr").GetString()));
    }

    [SkippableFact]
    public async Task The_part_lookup_can_list_tool_parts_only()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var store = await Phone.StoreAsync(org.Admin, org.Site);
        object Body(string n, bool serial, bool? tool) => new
        {
            partNumber = n, name = n, unitOfMeasure = "EA", standardPrice = 10, isCritical = false, isShelfItem = false, allowNegativeStock = false, isSerialTracked = serial, isTool = tool,
            levels = new[] { new { storeId = store, bin = "B", minLevel = 0, reorderLevel = 0, maxLevel = 0, reorderQuantity = 0 } },
        };
        var drill = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/parts", Body("DRILL", true, true))));
        await Ok(await org.Admin.PostAsJsonAsync("/api/parts", Body("BOLT", false, null)));
        var all = (await Ok(await org.Admin.GetAsync("/api/parts/lookup"))).EnumerateArray().Select(Id).ToList();
        Assert.Equal(2, all.Count);
        // A tool with no units yet is still offered; ordinary parts are left out.
        Assert.Equal([drill], (await Ok(await org.Admin.GetAsync("/api/parts/lookup?tool=true"))).EnumerateArray().Select(Id).ToList());
    }
}
