using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Purchasing;
using FourC.Cmms.Core.Safety;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.41.0 Task 7: a permit is issued (and re-issued) only when the holder employee and everyone on the job hold the permit type's qualifications, on
/// the day of the issue and on the day the permit's validity ends (the organization's days); a contractor company is not checked, and a holder given
/// only as a typed name is refused for a type that needs qualifications (B2). A type with none behaves as in 0.40.0.
/// </summary>
public class PermitQualificationTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly DateOnly EndedOn = new(2026, 12, 3);
    private static readonly string[] TwoYes = ["Yes", "Yes"];
    private static readonly string[] ThreeYes = ["Yes", "Yes", "Yes"];
    private const string AliEnded = "Ali Hassan: Electrical licence ended on 3 Dec 2026";
    private const string NameOnly = "Choose the holder from your people or a contractor company.";
    private const string ContractorNote = "A contractor's qualifications aren't kept in CMX. Check them before you sign.";

    private static string Refusal(string item) => $"This permit can't be issued while people on the job lack a qualification it needs: {item}.";
    private static string D(DateOnly d) => d.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    // ---------------- Helpers ----------------

    private static async Task<Guid> PersonAsync(HttpClient c, string code, string fullName) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/employees", new { code, fullName, email = Addr(code.ToLowerInvariant()) })));

    private static async Task<Guid> QualificationAsync(HttpClient c, string code, string name) =>
        Id(await Ok(await c.PostAsJsonAsync("/api/qualifications", new { code, name, kind = "Licence", validityMonths = 36, remindDays = 30, isActive = true })));

    private static async Task RecordAsync(HttpClient c, Guid employee, Guid qualification, DateOnly issued, DateOnly? expires) =>
        await Ok(await c.PostAsJsonAsync($"/api/employees/{employee}/qualifications",
            new { qualificationId = qualification, issuedOn = Iso(issued), expiresOn = expires is { } e ? Iso(e) : null }));

    private Task<Guid> TypeIdAsync(Loop.Org org, string code) =>
        DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().Where(t => t.TenantId == org.Tenant && t.Code == code && !t.IsDeleted).Select(t => t.Id).SingleAsync());

    private static async Task SaveTypeAsync(HttpClient c, Guid type, Guid[] qualificationIds)
    {
        var view = (await Ok(await c.GetAsync("/api/permit-types"))).EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == type);
        var body = JsonSerializer.Deserialize<Dictionary<string, object?>>(view.GetRawText())!;
        body["qualificationIds"] = qualificationIds;
        await Ok(await c.PutAsJsonAsync($"/api/permit-types/{type}", body));
    }

    private static async Task<Guid> WorkAsync(Loop.Org org, params Guid[] assignees) =>
        Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new
        {
            title = "Panel job", siteId = org.Site, locationId = org.Location, priority = "Medium", type = "Corrective", assigneeIds = assignees,
        })));

    /// <summary>A user who may see and ask for permits but never approve or issue them (four-eyes: the admin approves and issues).</summary>
    private async Task<HttpClient> RequesterAsync(Loop.Org org)
    {
        var role = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/roles",
            new { name = $"Asker {Guid.NewGuid():N}"[..20], description = (string?)null, permissions = new[] { "workorders.view", "workorders.execute" } })));
        var email = Addr("asker");
        await Ok(await org.Admin.PostAsJsonAsync("/api/users", new { fullName = "Asker", email, isActive = true, roleIds = new[] { role }, password = Password, siteIds = Array.Empty<Guid>() }));
        var c = fx.Client();
        await Ok(await c.PostAsJsonAsync("/api/auth/login", new { email, password = Password, rememberMe = false }));
        return c;
    }

    private static Task<HttpResponseMessage> RequestAsync(HttpClient c, Guid wo, Guid type, Guid? employee = null, Guid? company = null, string? name = null) =>
        c.PostAsJsonAsync($"/api/work-orders/{wo}/permits", new
        {
            permitTypeId = type, description = "Panel work", holderEmployeeId = employee, holderCompanyId = company,
            holderName = employee is null && company is null ? name ?? "Ahmed Electrician" : null, holderPhone = "0100 000 0000",
        });

    private static async Task<JsonElement> DetailAsync(HttpClient c, Guid permit) => await Ok(await c.GetAsync($"/api/permits/{permit}"));

    private static async Task<string> VersionAsync(HttpClient c, Guid permit) => (await DetailAsync(c, permit)).GetProperty("rowVersion").GetString()!;

    /// <summary>The requester asks, the admin approves (ELEC and HOT need approval): a permit ready to issue.</summary>
    private static async Task<Guid> ApprovedAsync(Loop.Org org, HttpClient asker, Guid wo, Guid type, Guid? employee = null, Guid? company = null, string? name = null)
    {
        var permit = Id(await Ok(await RequestAsync(asker, wo, type, employee, company, name)));
        await Ok(await org.Admin.PostAsJsonAsync($"/api/permits/{permit}/approve", new { rowVersion = await VersionAsync(org.Admin, permit) }));
        return permit;
    }

    private static readonly byte[] Pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static ByteArrayContent Png()
    {
        var c = new ByteArrayContent(Pixel);
        c.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return c;
    }

    /// <summary>An issue form: the answers, an optional gas test, valid until, and the issuer's, receiver's and extra signatures.</summary>
    private static async Task<HttpResponseMessage> IssueAsync(HttpClient c, Guid permit, string[] answers, DateTimeOffset? validTo = null, bool gas = false, string[]? extras = null, string? language = null)
    {
        var f = new MultipartFormDataContent
        {
            { new StringContent(await VersionAsync(c, permit)), "rowVersion" },
            { new StringContent(JsonSerializer.Serialize(answers)), "answers" },
            { Png(), "issuer", "issuer.png" },
            { Png(), "receiver", "receiver.png" },
        };
        if (gas)
            f.Add(new StringContent(JsonSerializer.Serialize(new
            {
                instrument = "Altair 4X", readings = new[] { new { name = "O₂", value = 20.9m }, new { name = "LEL", value = 0m } },
            })), "gasTest");
        if (validTo is { } v) f.Add(new StringContent(v.ToString("O")), "validTo");
        for (var i = 0; i < (extras?.Length ?? 0); i++)
        {
            f.Add(Png(), $"extra{i}", $"extra{i}.png");
            f.Add(new StringContent(extras![i]), $"extraName{i}");
        }
        var req = new HttpRequestMessage(HttpMethod.Post, $"/api/permits/{permit}/issue") { Content = f };
        if (language is not null) req.Headers.Add("Accept-Language", language);
        return await c.SendAsync(req);
    }

    private static Task<HttpResponseMessage> IssueElecAsync(HttpClient c, Guid permit, DateTimeOffset? validTo = null) => IssueAsync(c, permit, TwoYes, validTo);

    private static async Task<string> TitleAsync(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == System.Net.HttpStatusCode.BadRequest, $"expected 400, got {(int)r.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("title").GetString()!;
    }

    /// <summary>The refusal on the holder field (B2 as a field error, R2-M3): its one message.</summary>
    private static async Task<string> HolderErrorAsync(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == System.Net.HttpStatusCode.BadRequest, $"expected 400, got {(int)r.StatusCode}: {body}");
        return Assert.Single(JsonDocument.Parse(body).RootElement.GetProperty("errors").GetProperty("holderEmployeeId").EnumerateArray()).GetString()!;
    }

    private Task<PermitStatus> StatusAsync(Guid permit) => DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.Id == permit).Select(p => p.Status).SingleAsync());

    private sealed record Rig(Loop.Org Org, HttpClient Asker, Guid Elec, Guid Elic, Guid Ali, Guid Sara, Guid Omar);

    /// <summary>
    /// ELEC ("Electrical work") needs the Electrical licence: Ali's and Omar's ended on 3 Dec 2026, Sara's is valid with no end. A requester who may
    /// ask for permits but not approve them.
    /// </summary>
    private async Task<Rig> RigAsync()
    {
        var org = await OrgAsync(fx, emailOn: false);
        var elec = await TypeIdAsync(org, "ELEC");
        var elic = await QualificationAsync(org.Admin, "ELIC", "Electrical licence");
        await SaveTypeAsync(org.Admin, elec, [elic]);
        var (ali, sara, omar) = (await PersonAsync(org.Admin, "ALI", "Ali Hassan"), await PersonAsync(org.Admin, "SARA", "Sara Adel"), await PersonAsync(org.Admin, "OMAR", "Omar Nabil"));
        await RecordAsync(org.Admin, ali, elic, EndedOn.AddYears(-3).AddDays(1), EndedOn);
        await RecordAsync(org.Admin, sara, elic, Today.AddYears(-1), null);
        await RecordAsync(org.Admin, omar, elic, EndedOn.AddYears(-3).AddDays(1), EndedOn);
        return new Rig(org, await RequesterAsync(org), elec, elic, ali, sara, omar);
    }

    // ---------------- Tests ----------------

    [SkippableFact]
    public async Task Issue_is_refused_while_people_on_the_job_lack_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var rig = await RigAsync();
        var org = rig.Org;

        // Ali was put on the job before it needed ELEC; Sara holds the permit and is valid.
        var wo = await WorkAsync(org, rig.Ali);
        var permit = await ApprovedAsync(org, rig.Asker, wo, rig.Elec, employee: rig.Sara);
        Assert.Equal(Refusal(AliEnded), await TitleAsync(await IssueElecAsync(org.Admin, permit)));
        Assert.Equal(PermitStatus.Approved, await StatusAsync(permit));

        // Taking Ali off the job lets it through.
        await Ok(await org.Admin.PutAsJsonAsync($"/api/work-orders/{wo}", new
        {
            title = "Panel job", siteId = org.Site, locationId = org.Location, assigneeIds = Array.Empty<Guid>(), priority = "Medium", type = "Corrective",
        }));
        await Ok(await IssueElecAsync(org.Admin, permit));
        Assert.Equal(PermitStatus.Issued, await StatusAsync(permit));

        // Recording Ali's renewal instead does the same.
        var second = await WorkAsync(org, rig.Ali);
        var again = await ApprovedAsync(org, rig.Asker, second, rig.Elec, employee: rig.Sara);
        Assert.Equal(Refusal(AliEnded), await TitleAsync(await IssueElecAsync(org.Admin, again)));
        await RecordAsync(org.Admin, rig.Ali, rig.Elic, Today.AddDays(-1), null);
        await Ok(await IssueElecAsync(org.Admin, again));
        Assert.Equal(PermitStatus.Issued, await StatusAsync(again));
    }

    [SkippableFact]
    public async Task Issue_checks_the_valid_until_day()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var rig = await RigAsync();
        var org = rig.Org;

        // A zone in which it is about 16:00 now, so 23:00 today and 02:00 tomorrow are both within the type's 12 hours and ahead of us.
        var hours = 16 - DateTimeOffset.UtcNow.Hour;
        if (hours > 14) hours -= 24;
        var zoneId = hours == 0 ? "Etc/GMT" : hours > 0 ? $"Etc/GMT-{hours}" : $"Etc/GMT+{-hours}";
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = zoneId);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        DateTimeOffset Local(DateOnly day, int hour) => new(day.ToDateTime(new TimeOnly(hour, 0), DateTimeKind.Unspecified), zone.BaseUtcOffset);

        // Sara's licence ends today: the last valid day is today.
        var sara = await PersonAsync(org.Admin, "SARA2", "Sara Two");
        await RecordAsync(org.Admin, sara, rig.Elic, today.AddYears(-1), today);

        var until2300 = await ApprovedAsync(org, rig.Asker, await WorkAsync(org), rig.Elec, employee: sara);
        await Ok(await IssueElecAsync(org.Admin, until2300, Local(today, 23)));
        Assert.Equal(PermitStatus.Issued, await StatusAsync(until2300));

        var tomorrow = await ApprovedAsync(org, rig.Asker, await WorkAsync(org), rig.Elec, employee: sara);
        Assert.Equal(Refusal($"Sara Two: Electrical licence ended on {D(today)}"), await TitleAsync(await IssueElecAsync(org.Admin, tomorrow, Local(today.AddDays(1), 2))));
        Assert.Equal(PermitStatus.Approved, await StatusAsync(tomorrow));
    }

    [SkippableFact]
    public async Task The_holder_employee_is_checked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var rig = await RigAsync();
        var permit = await ApprovedAsync(rig.Org, rig.Asker, await WorkAsync(rig.Org), rig.Elec, employee: rig.Omar);
        Assert.Equal(Refusal("Omar Nabil: Electrical licence ended on 3 Dec 2026"), await TitleAsync(await IssueElecAsync(rig.Org.Admin, permit)));
        Assert.Equal(PermitStatus.Approved, await StatusAsync(permit));
    }

    [SkippableFact]
    public async Task A_contractor_holder_is_not_checked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var rig = await RigAsync();
        var org = rig.Org;
        var company = await DbAsync(fx, async db =>
        {
            var s = new Supplier { TenantId = org.Tenant, Code = "CONTR", Name = "Spark Contractors", IsContractor = true };
            db.Suppliers.Add(s);
            await db.SaveChangesAsync();
            return s.Id;
        });
        var permit = await ApprovedAsync(org, rig.Asker, await WorkAsync(org), rig.Elec, company: company);
        var before = await DetailAsync(org.Admin, permit);
        Assert.Equal(ContractorNote, before.GetProperty("contractorNote").GetString());
        Assert.True(before.GetProperty("needsQualifications").GetBoolean());

        await Ok(await IssueElecAsync(org.Admin, permit));
        Assert.Equal(PermitStatus.Issued, await StatusAsync(permit));
        Assert.Equal(ContractorNote, (await DetailAsync(org.Admin, permit)).GetProperty("contractorNote").GetString());

        // A person holding the permit has no such note.
        var held = await ApprovedAsync(org, rig.Asker, await WorkAsync(org), rig.Elec, employee: rig.Sara);
        var detail = await DetailAsync(org.Admin, held);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("contractorNote").ValueKind);
        Assert.True(detail.GetProperty("needsQualifications").GetBoolean());
    }

    [SkippableFact]
    public async Task A_name_only_holder_is_refused_for_qualified_types()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var rig = await RigAsync();
        var org = rig.Org;

        // At the request.
        var work = await WorkAsync(org);
        Assert.Equal(NameOnly, await HolderErrorAsync(await RequestAsync(rig.Asker, work, rig.Elec)));
        Assert.Empty(await DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.WorkOrderId == work).ToListAsync()));
        Assert.Empty(await DbAsync(fx, db => db.WorkOrderPermitRequirements.IgnoreQueryFilters().Where(r => r.WorkOrderId == work).ToListAsync()));

        // Name-only permits made before ELEC gained its licence: one still waiting, one issued then suspended.
        var other = await RigAsync();
        var (a, b) = (await WorkAsync(other.Org), await WorkAsync(other.Org));
        await SaveTypeAsync(other.Org.Admin, other.Elec, []);
        var waiting = await ApprovedAsync(other.Org, other.Asker, a, other.Elec);
        var running = await ApprovedAsync(other.Org, other.Asker, b, other.Elec);
        await Ok(await IssueElecAsync(other.Org.Admin, running));
        await Ok(await other.Org.Admin.PostAsJsonAsync($"/api/permits/{running}/suspend", new { reason = "Smoke seen", rowVersion = await VersionAsync(other.Org.Admin, running) }));
        await SaveTypeAsync(other.Org.Admin, other.Elec, [other.Elic]);

        Assert.Equal(NameOnly, await HolderErrorAsync(await IssueElecAsync(other.Org.Admin, waiting)));
        Assert.Equal(PermitStatus.Approved, await StatusAsync(waiting));
        Assert.Equal(NameOnly, await HolderErrorAsync(await IssueElecAsync(other.Org.Admin, running)));
        Assert.Equal(PermitStatus.Suspended, await StatusAsync(running));
    }

    [SkippableFact]
    public async Task An_Arabic_reader_is_refused_in_Arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var elec = await TypeIdAsync(org, "ELEC");
        var elic = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/qualifications",
            new { code = "ELIC", name = "Electrical licence", nameAr = "رخصة كهربائية", kind = "Licence", validityMonths = 36, remindDays = 30, isActive = true })));
        await SaveTypeAsync(org.Admin, elec, [elic]);
        var (ali, sara) = (await PersonAsync(org.Admin, "ALI", "Ali Hassan"), await PersonAsync(org.Admin, "SARA", "Sara Adel"));
        await RecordAsync(org.Admin, ali, elic, EndedOn.AddYears(-3).AddDays(1), EndedOn);
        await RecordAsync(org.Admin, sara, elic, Today.AddYears(-1), null);
        var asker = await RequesterAsync(org);

        var permit = await ApprovedAsync(org, asker, await WorkAsync(org, ali), elec, employee: sara);
        var date = EndedOn.ToString("d MMM yyyy", CultureInfo.GetCultureInfo("ar-EG"));
        Assert.Equal($"لا يمكن إصدار هذا التصريح ما دام في هذا العمل أشخاص ينقصهم مؤهل يشترطه: Ali Hassan: رخصة كهربائية انتهت الصلاحية في {date}.",
            await TitleAsync(await IssueAsync(org.Admin, permit, TwoYes, language: "ar")));

        // B2 in Arabic.
        Assert.Equal("اختر الحامل من العاملين لديك أو من شركة مقاولات.",
            await HolderErrorAsync(await RequestWithLanguageAsync(asker, await WorkAsync(org), elec, "ar")));
    }

    private static async Task<HttpResponseMessage> RequestWithLanguageAsync(HttpClient c, Guid wo, Guid type, string language)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"/api/work-orders/{wo}/permits")
        {
            Content = JsonContent.Create(new { permitTypeId = type, description = "Panel work", holderName = "Ahmed Electrician" }),
        };
        req.Headers.Add("Accept-Language", language);
        return await c.SendAsync(req);
    }

    [SkippableFact]
    public async Task Types_without_qualifications_behave_as_before()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var rig = await RigAsync();
        var org = rig.Org;
        var hot = await TypeIdAsync(org, "HOT");

        // Ali is on the job and has no valid licence, but hot work needs none; the typed holder is as good as in 0.40.0.
        var wo = await WorkAsync(org, rig.Ali);
        var permit = await ApprovedAsync(org, rig.Asker, wo, hot);
        var detail = await DetailAsync(org.Admin, permit);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("contractorNote").ValueKind);
        Assert.False(detail.GetProperty("needsQualifications").GetBoolean());
        await Ok(await IssueAsync(org.Admin, permit, ThreeYes, gas: true, extras: ["Omar Watch"]));
        Assert.Equal(PermitStatus.Issued, await StatusAsync(permit));
        Assert.Equal("Ahmed Electrician", (await DetailAsync(org.Admin, permit)).GetProperty("holder").GetProperty("name").GetString());
    }
}
