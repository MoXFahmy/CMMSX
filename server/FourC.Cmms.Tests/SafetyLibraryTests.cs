using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.Ai;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Safety;
using FourC.Cmms.Core.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.40.0 Task 3: the safety library (hazards, permit types, isolation points), the standard list, its limits, concurrency, site scope and the activity labels.</summary>
public class SafetyLibraryTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly string[] StandardHazards = ["ELEC", "MECH", "PRESS", "HOT", "FIRE", "AIR", "CHEM", "FALL", "DROP", "NOISE", "LIFT", "DIG"];

    // ---------------- Helpers ----------------

    private static JsonElement By(JsonElement list, string code) => list.EnumerateArray().Single(x => x.GetProperty("code").GetString() == code);
    private static List<string> Codes(JsonElement list) => [.. list.EnumerateArray().Select(x => x.GetProperty("code").GetString()!)];

    private static object HazardBody(string code, string name = "Noise", string? nameAr = null, string? precautions = "Wear ear protection", bool isActive = true, string? rowVersion = null) =>
        new { code, name, nameAr, precautions, precautionsAr = (string?)null, isActive, rowVersion };

    private static object TypeBody(string code, string name = "Cold work", int hours = 8, object[]? readings = null, object[]? questions = null, object[]? roles = null,
        bool isActive = true, string? nameAr = null, string? rowVersion = null) => new
    {
        code, name, nameAr, gasTestRequired = readings is { Length: > 0 }, gasReadings = readings ?? [], maxValidityHours = hours, needsApproval = true,
        questions = questions ?? [], extraSignatures = roles ?? [], isActive, sequence = 0, rowVersion,
    };

    private static object PointBody(Guid site, string code, string where = "Breaker 4, MCC-1", Guid? asset = null, Guid? location = null, bool isActive = true, string? whereAr = null,
        string? rowVersion = null) => new
    {
        siteId = site, assetId = asset, locationId = location, code, where, whereAr, energyType = "Electrical", lockType = "BreakerLock", verifyMethod = "TryStart",
        verifyNotes = (string?)null, verifyNotesAr = (string?)null, fromAi = false, isActive, rowVersion,
    };

    private async Task<Loop.Org> OrgWithoutListsAsync()
    {
        var tenantId = Guid.CreateVersion7();
        var email = Addr("admin");
        using (var scope = fx.Factory!.Services.CreateScope())
        {
            var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
            await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
            await TenantProvisioning.CreateAsync(db, new PasswordHasher<AppUser>(), tenantId, "Plain Co", "Admin", email, "Passw0rd!x", seedCategories: false);
        }
        var admin = fx.Client();
        await Ok(await admin.PostAsJsonAsync("/api/auth/login", new { email, password = "Passw0rd!x", rememberMe = false }));
        var me = await Ok(await admin.GetAsync("/api/auth/me"));
        var site = Id(await Ok(await admin.PostAsJsonAsync("/api/sites", new { code = "S1", name = "Site", isActive = true })));
        return new Loop.Org(admin, tenantId, me.GetProperty("user").GetProperty("id").GetGuid(), email, site, Guid.Empty);
    }

    private async Task AddInTenantAsync(Guid tenant, Action<CmmsDbContext> add)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant));
        add(db);
        await db.SaveChangesAsync();
    }

    private static async Task<string> TextAsync(HttpResponseMessage r, HttpStatusCode status)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode}: {body}");
        return body;
    }

    // ---------------- Standard lists ----------------

    [SkippableFact]
    public async Task A_new_organization_gets_the_standard_lists()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);

        var types = await Ok(await o.Admin.GetAsync("/api/permit-types"));
        Assert.Equal(["HOT", "CSE", "ELEC", "HGT", "EXC"], Codes(types));
        Assert.Equal([1, 2, 3, 4, 5], types.EnumerateArray().Select(t => t.GetProperty("sequence").GetInt32()));

        var hot = By(types, "HOT");
        Assert.Equal("Hot work", hot.GetProperty("name").GetString());
        Assert.Equal("أعمال ساخنة", hot.GetProperty("nameAr").GetString());
        Assert.True(hot.GetProperty("gasTestRequired").GetBoolean());
        Assert.Equal(8, hot.GetProperty("maxValidityHours").GetInt32());
        Assert.True(hot.GetProperty("needsApproval").GetBoolean());
        var hotGas = hot.GetProperty("gasReadings").EnumerateArray().ToList();
        Assert.Equal(2, hotGas.Count);
        Assert.Equal(("O₂", "%vol", 19.5m, 23.5m), (hotGas[0].GetProperty("name").GetString(), hotGas[0].GetProperty("unit").GetString(), hotGas[0].GetProperty("min").GetDecimal(), hotGas[0].GetProperty("max").GetDecimal()));
        Assert.Equal(("LEL", "%LEL"), (hotGas[1].GetProperty("name").GetString(), hotGas[1].GetProperty("unit").GetString()));
        Assert.Equal(JsonValueKind.Null, hotGas[1].GetProperty("min").ValueKind);
        Assert.Equal(10m, hotGas[1].GetProperty("max").GetDecimal());
        Assert.Equal(3, hot.GetProperty("questions").GetArrayLength());
        Assert.Equal("Fire watch", Assert.Single(hot.GetProperty("extraSignatures").EnumerateArray()).GetProperty("name").GetString());

        var cse = By(types, "CSE");
        Assert.Equal("دخول الأماكن المحصورة", cse.GetProperty("nameAr").GetString());
        Assert.Equal(["O₂", "LEL", "H₂S", "CO"], cse.GetProperty("gasReadings").EnumerateArray().Select(r => r.GetProperty("name").GetString()));
        Assert.Equal(8, cse.GetProperty("maxValidityHours").GetInt32());
        Assert.Equal("Attendant", Assert.Single(cse.GetProperty("extraSignatures").EnumerateArray()).GetProperty("name").GetString());

        var elec = By(types, "ELEC");
        Assert.False(elec.GetProperty("gasTestRequired").GetBoolean());
        Assert.Equal(12, elec.GetProperty("maxValidityHours").GetInt32());
        Assert.Equal(2, elec.GetProperty("questions").GetArrayLength());
        var hgt = By(types, "HGT");
        Assert.False(hgt.GetProperty("needsApproval").GetBoolean());
        Assert.Equal("العمل على ارتفاع", hgt.GetProperty("nameAr").GetString());
        var exc = By(types, "EXC");
        Assert.Equal(24, exc.GetProperty("maxValidityHours").GetInt32());
        Assert.Equal("أعمال الحفر", exc.GetProperty("nameAr").GetString());
        // Every question and extra signature has its Arabic twin.
        foreach (var t in types.EnumerateArray())
        {
            Assert.All(t.GetProperty("questions").EnumerateArray(), q => Assert.False(string.IsNullOrWhiteSpace(q.GetProperty("textAr").GetString())));
            Assert.All(t.GetProperty("extraSignatures").EnumerateArray(), q => Assert.False(string.IsNullOrWhiteSpace(q.GetProperty("nameAr").GetString())));
        }

        var hazards = await Ok(await o.Admin.GetAsync("/api/hazards"));
        Assert.Equal(12, hazards.GetArrayLength());
        Assert.Equal(StandardHazards.Order(), Codes(hazards).Order());
        Assert.Equal(("Electricity", "الكهرباء"), (By(hazards, "ELEC").GetProperty("name").GetString(), By(hazards, "ELEC").GetProperty("nameAr").GetString()));
        Assert.Equal("Fire and flammable materials", By(hazards, "FIRE").GetProperty("name").GetString());
        Assert.Equal("انهيار الحفر", By(hazards, "DIG").GetProperty("nameAr").GetString());
        // Two or three precautions in each language, one per line.
        foreach (var h in hazards.EnumerateArray())
            foreach (var field in new[] { "precautions", "precautionsAr" })
            {
                var lines = h.GetProperty(field).GetString()!.Split('\n');
                Assert.InRange(lines.Length, 2, 3);
                Assert.All(lines, l => Assert.False(string.IsNullOrWhiteSpace(l)));
            }
    }

    [SkippableFact]
    public async Task An_organization_made_without_seed_lists_has_none_until_the_button()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgWithoutListsAsync();
        Assert.Equal(0, (await Ok(await o.Admin.GetAsync("/api/hazards"))).GetArrayLength());
        Assert.Equal(0, (await Ok(await o.Admin.GetAsync("/api/permit-types"))).GetArrayLength());

        var first = await Ok(await o.Admin.PostAsync("/api/safety/standard-list", null));
        Assert.Equal((12, 5), (first.GetProperty("hazardsAdded").GetInt32(), first.GetProperty("permitTypesAdded").GetInt32()));
        Assert.Equal(12, (await Ok(await o.Admin.GetAsync("/api/hazards"))).GetArrayLength());
        Assert.Equal(5, (await Ok(await o.Admin.GetAsync("/api/permit-types"))).GetArrayLength());

        var again = await Ok(await o.Admin.PostAsync("/api/safety/standard-list", null));
        Assert.Equal((0, 0), (again.GetProperty("hazardsAdded").GetInt32(), again.GetProperty("permitTypesAdded").GetInt32()));
        Assert.Equal(12, (await Ok(await o.Admin.GetAsync("/api/hazards"))).GetArrayLength());
    }

    [SkippableFact]
    public async Task The_button_adds_only_missing_codes()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var hot = Id(By(await Ok(await o.Admin.GetAsync("/api/permit-types")), "HOT"));
        var fire = Id(By(await Ok(await o.Admin.GetAsync("/api/hazards")), "FIRE"));
        Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/permit-types/{hot}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/hazards/{fire}")).StatusCode);
        Assert.Equal(4, (await Ok(await o.Admin.GetAsync("/api/permit-types"))).GetArrayLength());

        var added = await Ok(await o.Admin.PostAsync("/api/safety/standard-list", null));
        Assert.Equal((1, 1), (added.GetProperty("hazardsAdded").GetInt32(), added.GetProperty("permitTypesAdded").GetInt32()));
        var types = await Ok(await o.Admin.GetAsync("/api/permit-types"));
        Assert.Equal(5, types.GetArrayLength());
        Assert.NotEqual(hot, Id(By(types, "HOT"))); // the deleted row stays deleted; a new one took the code
        Assert.Equal(12, (await Ok(await o.Admin.GetAsync("/api/hazards"))).GetArrayLength());
        Assert.Equal(4, types.EnumerateArray().Count(t => t.GetProperty("sequence").GetInt32() is >= 2 and <= 5));
        Assert.Equal(1, By(types, "HOT").GetProperty("sequence").GetInt32());
    }

    // ---------------- Limits and codes ----------------

    [SkippableFact]
    public async Task Limits_and_codes_are_checked()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);

        // Hazards: the 201st, a 21-character code, a 801-character precautions text, a live code used twice.
        await AddInTenantAsync(o.Tenant, db => db.Hazards.AddRange(Enumerable.Range(0, 188).Select(n => new Hazard { TenantId = o.Tenant, Code = $"X{n}", Name = $"Extra {n}" })));
        Assert.Equal(200, (await Ok(await o.Admin.GetAsync("/api/hazards"))).GetArrayLength());
        Assert.Contains("An organization can have at most 200 hazards.", await Bad(await o.Admin.PostAsJsonAsync("/api/hazards", HazardBody("ONE-MORE"))));
        // Below the limit again, the other checks apply.
        var other = await OrgAsync(fx, emailOn: false);
        Assert.Contains("Code must be at most 20 characters.", await Bad(await other.Admin.PostAsJsonAsync("/api/hazards", HazardBody(new string('C', 21)))));
        Assert.Contains("Precautions must be at most 800 characters.", await Bad(await other.Admin.PostAsJsonAsync("/api/hazards", HazardBody("LONG", precautions: new string('p', 801)))));
        Assert.Contains("Name is required.", await Bad(await other.Admin.PostAsJsonAsync("/api/hazards", HazardBody("EMPTY", name: " "))));
        Assert.Contains("ELEC is already used.", await Bad(await other.Admin.PostAsJsonAsync("/api/hazards", HazardBody("ELEC"))));
        await Ok(await other.Admin.PostAsJsonAsync("/api/hazards", HazardBody("P800", precautions: new string('p', 800))));

        // Permit types: the 31st; a 169-hour validity; 7 gas readings; min above max; 21 questions; 6 extra signatures.
        await AddInTenantAsync(o.Tenant, db => db.PermitTypes.AddRange(Enumerable.Range(0, 25).Select(n => new PermitType { TenantId = o.Tenant, Code = $"T{n}", Name = $"Type {n}", MaxValidityHours = 8, Sequence = 10 + n })));
        Assert.Equal(30, (await Ok(await o.Admin.GetAsync("/api/permit-types"))).GetArrayLength());
        Assert.Contains("An organization can have at most 30 permit types.", await Bad(await o.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("T-ONE-MORE"))));
        Assert.Contains("The longest validity must be between 1 and 168 hours.", await Bad(await other.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("LONGV", hours: 169))));
        Assert.Contains("The longest validity must be between 1 and 168 hours.", await Bad(await other.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("ZEROV", hours: 0))));
        await Ok(await other.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("V168", hours: 168)));
        var seven = Enumerable.Range(1, 7).Select(n => (object)new { name = $"G{n}", nameAr = (string?)null, unit = "ppm", min = (decimal?)null, max = (decimal?)10m }).ToArray();
        Assert.Contains("A permit type can have at most 6 gas readings.", await Bad(await other.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("GAS7", readings: seven))));
        await Ok(await other.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("GAS6", readings: seven[..6])));
        var backwards = new object[] { new { name = "CO", nameAr = (string?)null, unit = "ppm", min = (decimal?)5m, max = (decimal?)3m } };
        Assert.Contains("A gas reading's minimum can't be above its maximum.", await Bad(await other.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("BACK", readings: backwards))));
        var equal = new object[] { new { name = "CO", nameAr = (string?)null, unit = "ppm", min = (decimal?)5m, max = (decimal?)5m } };
        await Ok(await other.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("EQ", readings: equal)));
        var twentyOne = Enumerable.Range(1, 21).Select(n => (object)new { text = $"Question {n}?", textAr = (string?)null }).ToArray();
        Assert.Contains("A permit type can have at most 20 questions.", await Bad(await other.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("Q21", questions: twentyOne))));
        Assert.Contains("Question must be at most 300 characters.", await Bad(await other.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("QLONG", questions: [new { text = new string('q', 301), textAr = (string?)null }]))));
        var six = Enumerable.Range(1, 6).Select(n => (object)new { name = $"Role {n}", nameAr = (string?)null }).ToArray();
        Assert.Contains("A permit type can have at most 5 extra signatures.", await Bad(await other.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("R6", roles: six))));
        Assert.Contains("CSE is already used.", await Bad(await other.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("CSE"))));

        // Isolation points: a code is used once per site, and the same code may serve another site.
        var siteB = Id(await Ok(await other.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second", isActive = true })));
        await Ok(await other.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(other.Site, "MCC-1-B4")));
        Assert.Contains("MCC-1-B4 is already used.", await Bad(await other.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(other.Site, "MCC-1-B4", "Another place"))));
        await Ok(await other.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(siteB, "MCC-1-B4")));
        Assert.Contains("Code must be at most 30 characters.", await Bad(await other.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(other.Site, new string('c', 31)))));
        Assert.Contains("Where must be at most 300 characters.", await Bad(await other.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(other.Site, "LONGWHERE", new string('w', 301)))));
    }

    // ---------------- Ruling round ----------------

    private static object Reading(string name, decimal? min = null, decimal? max = null) => new { name, unit = "%", min, max };

    [SkippableFact]
    public async Task Gas_tests_need_readings_with_their_own_names()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgWithoutListsAsync();
        // Required but no readings.
        var none = new { code = "NOREAD", name = "No readings", nameAr = (string?)null, gasTestRequired = true, gasReadings = Array.Empty<object>(), maxValidityHours = 8, needsApproval = true,
            questions = Array.Empty<object>(), extraSignatures = Array.Empty<object>(), isActive = true, sequence = 0, rowVersion = (string?)null };
        Assert.Contains("A gas test needs at least one reading.", await Bad(await o.Admin.PostAsJsonAsync("/api/permit-types", none)));
        // Names repeat once trimmed, whatever the case.
        Assert.Contains("Each gas reading needs its own name.", await Bad(await o.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("DUP", readings: [Reading("Oxygen"), Reading(" oxygen ")]))));
        // A reading with no limits is allowed, and so is a type that does not ask for a gas test and lists none.
        await Ok(await o.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("NOLIM", readings: [Reading("Oxygen"), Reading("LEL")])));
        await Ok(await o.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("PLAIN")));
    }

    [SkippableFact]
    public async Task A_null_entry_in_a_list_answers_400()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgWithoutListsAsync();
        const string empty = "A list can't contain an empty entry.";
        foreach (var field in new[] { "gasReadings", "questions", "extraSignatures" })
        {
            var json = $$"""{"code":"NULL-{{field}}","name":"Null","gasTestRequired":false,"gasReadings":{{(field == "gasReadings" ? "[null]" : "[]")}},"maxValidityHours":8,"needsApproval":true,"questions":{{(field == "questions" ? "[null]" : "[]")}},"extraSignatures":{{(field == "extraSignatures" ? "[null]" : "[]")}},"isActive":true,"sequence":0}""";
            var r = await o.Admin.PostAsync("/api/permit-types", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
            Assert.Contains(empty, await TextAsync(r, HttpStatusCode.BadRequest));
        }
    }

    [SkippableFact]
    public async Task A_point_with_a_lock_on_it_cannot_move_stop_or_go()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var siteB = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second", isActive = true })));
        var planned = await Ok(await o.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(o.Site, "PLAN-1")));
        var locked = await Ok(await o.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(o.Site, "LOCK-1")));
        var wo = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Replace seal", siteId = o.Site, type = "Corrective", priority = "Low" })));
        await AddInTenantAsync(o.Tenant, db =>
        {
            foreach (var (point, applied) in new[] { (Id(planned), false), (Id(locked), true) })
                db.WorkOrderIsolations.Add(new WorkOrderIsolation
                {
                    TenantId = o.Tenant, WorkOrderId = wo, IsolationPointId = point, Source = SafetySource.Added, Sequence = 1, Code = "X", Where = "Somewhere",
                    EnergyType = EnergyType.Electrical, LockType = LockType.BreakerLock, VerifyMethod = VerifyMethod.TryStart, AppliedAt = applied ? DateTimeOffset.UtcNow : null,
                });
        });
        const string text = "This isolation point has a lock on it. Remove the lock first.";
        var lockedId = Id(locked);
        var rv = locked.GetProperty("rowVersion").GetString();
        Assert.Contains(text, await TextAsync(await o.Admin.PutAsJsonAsync($"/api/isolation-points/{lockedId}", PointBody(siteB, "LOCK-1", rowVersion: rv)), HttpStatusCode.Conflict));
        Assert.Contains(text, await TextAsync(await o.Admin.PutAsJsonAsync($"/api/isolation-points/{lockedId}", PointBody(o.Site, "LOCK-1", isActive: false, rowVersion: rv)), HttpStatusCode.Conflict));
        Assert.Contains(text, await TextAsync(await o.Admin.DeleteAsync($"/api/isolation-points/{lockedId}"), HttpStatusCode.Conflict));
        // Renaming it is fine; it stays on its site and active.
        await Ok(await o.Admin.PutAsJsonAsync($"/api/isolation-points/{lockedId}", PointBody(o.Site, "LOCK-1", "Renamed place", rowVersion: rv)));

        // A point only planned on work orders can move, stop and be deleted (a soft delete).
        var plannedId = Id(planned);
        var moved = await Ok(await o.Admin.PutAsJsonAsync($"/api/isolation-points/{plannedId}", PointBody(siteB, "PLAN-1", rowVersion: planned.GetProperty("rowVersion").GetString())));
        await Ok(await o.Admin.PutAsJsonAsync($"/api/isolation-points/{plannedId}", PointBody(siteB, "PLAN-1", isActive: false, rowVersion: moved.GetProperty("rowVersion").GetString())));
        Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/isolation-points/{plannedId}")).StatusCode);
        Assert.True(await DbAsync(fx, db => db.IsolationPoints.IgnoreQueryFilters().AnyAsync(p => p.Id == plannedId && p.IsDeleted)));

        // Once the lock is signed off as removed, the point is free again.
        await AddInTenantAsync(o.Tenant, db =>
        {
            var row = db.WorkOrderIsolations.IgnoreQueryFilters().Single(r => r.IsolationPointId == lockedId);
            row.RemovedAt = DateTimeOffset.UtcNow;
            row.SignedOffAt = DateTimeOffset.UtcNow;
        });
        Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/isolation-points/{lockedId}")).StatusCode);
    }

    // ---------------- Concurrency ----------------

    [SkippableFact]
    public async Task A_stale_row_version_answers_409()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);

        var hazard = await Ok(await o.Admin.PostAsJsonAsync("/api/hazards", HazardBody("NZ")));
        var hv = hazard.GetProperty("rowVersion").GetString();
        var edited = await Ok(await o.Admin.PutAsJsonAsync($"/api/hazards/{Id(hazard)}", HazardBody("NZ", "Noise level", rowVersion: hv)));
        Assert.NotEqual(hv, edited.GetProperty("rowVersion").GetString());
        var stale = await o.Admin.PutAsJsonAsync($"/api/hazards/{Id(hazard)}", HazardBody("NZ", "Loud", rowVersion: hv));
        Assert.Contains("This hazard was changed by someone else. Reload to see the change.", await TextAsync(stale, HttpStatusCode.Conflict));
        Assert.Equal("Noise level", (await Ok(await o.Admin.GetAsync("/api/hazards"))).EnumerateArray().Single(h => h.GetProperty("code").GetString() == "NZ").GetProperty("name").GetString());
        // The fresh version saves.
        await Ok(await o.Admin.PutAsJsonAsync($"/api/hazards/{Id(hazard)}", HazardBody("NZ", "Loud", rowVersion: edited.GetProperty("rowVersion").GetString())));

        var type = await Ok(await o.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("COLD")));
        var tv = type.GetProperty("rowVersion").GetString();
        await Ok(await o.Admin.PutAsJsonAsync($"/api/permit-types/{Id(type)}", TypeBody("COLD", "Cold work 2", rowVersion: tv)));
        var staleType = await o.Admin.PutAsJsonAsync($"/api/permit-types/{Id(type)}", TypeBody("COLD", "Cold work 3", rowVersion: tv));
        Assert.Contains("This permit type was changed by someone else. Reload to see the change.", await TextAsync(staleType, HttpStatusCode.Conflict));

        var point = await Ok(await o.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(o.Site, "V-12")));
        var pv = point.GetProperty("rowVersion").GetString();
        await Ok(await o.Admin.PutAsJsonAsync($"/api/isolation-points/{Id(point)}", PointBody(o.Site, "V-12", "Valve 12", rowVersion: pv)));
        var stalePoint = await o.Admin.PutAsJsonAsync($"/api/isolation-points/{Id(point)}", PointBody(o.Site, "V-12", "Valve 12B", rowVersion: pv));
        Assert.Contains("This isolation point was changed by someone else. Reload to see the change.", await TextAsync(stalePoint, HttpStatusCode.Conflict));
    }

    // ---------------- Scope and permissions ----------------

    [SkippableFact]
    public async Task Isolation_points_follow_their_site()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var siteB = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/sites", new { code = "S2", name = "Second", isActive = true })));
        var pointA = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(o.Site, "A-1", "Breaker on site A"))));
        var pointB = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(siteB, "B-1", "Breaker on site B"))));
        Assert.Equal(2, (await Ok(await o.Admin.GetAsync("/api/isolation-points"))).GetArrayLength());

        var limited = await UserAsync(fx, o.Admin, "Maintenance Manager", [siteB]);
        var mine = await Ok(await limited.Client.GetAsync("/api/isolation-points"));
        Assert.Equal([pointB], mine.EnumerateArray().Select(Id));
        Assert.Equal(0, (await Ok(await limited.Client.GetAsync($"/api/isolation-points?siteId={o.Site}"))).GetArrayLength());
        // Site A's point can't be changed, removed or made from the limited person's seat.
        Assert.Equal(HttpStatusCode.NotFound, (await limited.Client.PutAsJsonAsync($"/api/isolation-points/{pointA}", PointBody(o.Site, "A-1", "Renamed"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await limited.Client.DeleteAsync($"/api/isolation-points/{pointA}")).StatusCode);
        Assert.Contains("Choose a site.", await Bad(await limited.Client.PostAsJsonAsync("/api/isolation-points", PointBody(o.Site, "A-2"))));
        Assert.Equal("Breaker on site A", (await Ok(await o.Admin.GetAsync($"/api/isolation-points?siteId={o.Site}"))).EnumerateArray().Single().GetProperty("where").GetString());

        // An asset or location on another site is refused; one on the point's site is kept and named.
        var assetB = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/assets", new { name = "Pump B", siteId = siteB, status = "Active", criticality = "High", warrantyType = "None" })));
        var assetA = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/assets", new { name = "Pump A", siteId = o.Site, status = "Active", criticality = "High", warrantyType = "None" })));
        const string offSite = "The asset and location must be on the isolation point's site.";
        Assert.Contains(offSite, await Bad(await o.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(o.Site, "A-3", asset: assetB))));
        Assert.Contains(offSite, await Bad(await o.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(siteB, "B-3", location: o.Location))));
        Assert.Contains(offSite, await Bad(await o.Admin.PutAsJsonAsync($"/api/isolation-points/{pointA}", PointBody(o.Site, "A-1", asset: assetB))));
        var kept = await Ok(await o.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(o.Site, "A-4", asset: assetA, location: o.Location)));
        Assert.Equal(("Pump A", "Hall", "Site"), (kept.GetProperty("assetName").GetString(), kept.GetProperty("locationName").GetString(), kept.GetProperty("siteName").GetString()));
        var byAsset = await Ok(await o.Admin.GetAsync($"/api/isolation-points?assetId={assetA}"));
        Assert.Equal("A-4", Assert.Single(byAsset.EnumerateArray()).GetProperty("code").GetString());
    }

    [SkippableFact]
    public async Task Only_permits_manage_may_change_the_library()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var tech = await UserAsync(fx, o.Admin, "Technician");
        var hazard = Id(By(await Ok(await o.Admin.GetAsync("/api/hazards")), "ELEC"));
        var type = Id(By(await Ok(await o.Admin.GetAsync("/api/permit-types")), "HOT"));
        var point = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(o.Site, "T-1"))));

        foreach (var url in new[] { "/api/hazards", "/api/permit-types", "/api/isolation-points" })
            Assert.Equal(HttpStatusCode.OK, (await tech.Client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.PostAsJsonAsync("/api/hazards", HazardBody("TECH"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.PutAsJsonAsync($"/api/hazards/{hazard}", HazardBody("ELEC"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.DeleteAsync($"/api/hazards/{hazard}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.PostAsJsonAsync("/api/permit-types", TypeBody("TECH"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.PutAsJsonAsync($"/api/permit-types/{type}", TypeBody("HOT"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.DeleteAsync($"/api/permit-types/{type}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.PostAsJsonAsync("/api/isolation-points", PointBody(o.Site, "TECH"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.PutAsJsonAsync($"/api/isolation-points/{point}", PointBody(o.Site, "T-1"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.DeleteAsync($"/api/isolation-points/{point}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.PostAsync("/api/safety/standard-list", null)).StatusCode);
        Assert.Equal(12, (await Ok(await o.Admin.GetAsync("/api/hazards"))).GetArrayLength());
    }

    [SkippableFact]
    public async Task Inactive_items_are_left_out_of_pickers()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var hazard = await Ok(await o.Admin.PostAsJsonAsync("/api/hazards", HazardBody("OFF", isActive: false)));
        var type = await Ok(await o.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("OFFT", isActive: false)));
        var point = await Ok(await o.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(o.Site, "OFFP", isActive: false)));

        foreach (var (url, added, standard) in new[] { ("/api/hazards", hazard, 12), ("/api/permit-types", type, 5), ("/api/isolation-points", point, 0) })
        {
            var picker = await Ok(await o.Admin.GetAsync($"{url}?active=true"));
            Assert.Equal(standard, picker.GetArrayLength());
            Assert.DoesNotContain(Id(added), picker.EnumerateArray().Select(Id));
            Assert.All(picker.EnumerateArray(), x => Assert.True(x.GetProperty("isActive").GetBoolean()));
            var all = await Ok(await o.Admin.GetAsync(url));
            Assert.Equal(standard + 1, all.GetArrayLength());
            Assert.False(all.EnumerateArray().Single(x => Id(x) == Id(added)).GetProperty("isActive").GetBoolean());
            var inactive = await Ok(await o.Admin.GetAsync($"{url}?active=false"));
            Assert.Equal(Id(added), Id(Assert.Single(inactive.EnumerateArray())));
        }
    }

    // ---------------- Translation and the activity log ----------------

    [Fact]
    public void The_lists_can_be_translated()
    {
        foreach (var list in new[] { "hazards", "permit-types", "isolation-points" })
            Assert.Equal(Permissions.PermitsManage, AiTranslate.Lists[list].Permission);
        Assert.Equal(["name", "precautions"], AiTranslate.Lists["hazards"].Fields.Select(f => f.Field));
        Assert.Equal(["name"], AiTranslate.Lists["permit-types"].Fields.Select(f => f.Field));
        Assert.Equal(["name"], AiTranslate.Lists["isolation-points"].Fields.Select(f => f.Field));
    }

    /// <summary>The activity log names each record by its code and name (an isolation point by where it is), in the reader's language.</summary>
    [SkippableFact]
    public async Task The_activity_log_names_library_records()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var hazard = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/hazards", HazardBody("SPARK", "Sparks", "شرر"))));
        var type = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/permit-types", TypeBody("PAINT", "Painting", nameAr: "الدهان"))));
        var point = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/isolation-points", PointBody(o.Site, "DB-7", "Distribution board 7", whereAr: "لوحة التوزيع 7"))));
        var plain = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/hazards", HazardBody("PLAIN", "No Arabic"))));

        async Task<string> LabelAsync(string entityType, Guid id, string? language)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, $"/api/activity?entityType={entityType}&entityId={id}");
            if (language is not null) request.Headers.Add("Accept-Language", language);
            var rows = (await Ok(await o.Admin.SendAsync(request))).GetProperty("items").EnumerateArray().ToList();
            return rows.First().GetProperty("recordLabel").GetString()!;
        }

        Assert.Equal("SPARK · Sparks", await LabelAsync("Hazard", hazard, null));
        Assert.Equal("SPARK · شرر", await LabelAsync("Hazard", hazard, "ar"));
        Assert.Equal("PLAIN · No Arabic", await LabelAsync("Hazard", plain, "ar"));
        Assert.Equal("PAINT · Painting", await LabelAsync("PermitType", type, null));
        Assert.Equal("PAINT · الدهان", await LabelAsync("PermitType", type, "ar"));
        Assert.Equal("DB-7 · Distribution board 7", await LabelAsync("IsolationPoint", point, null));
        Assert.Equal("DB-7 · لوحة التوزيع 7", await LabelAsync("IsolationPoint", point, "ar"));
    }

    [SkippableFact]
    public async Task A_type_open_work_still_needs_cant_be_deleted()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var types = await Ok(await o.Admin.GetAsync("/api/permit-types"));
        var (hot, hgt) = (Id(By(types, "HOT")), Id(By(types, "HGT")));
        async Task<Guid> WorkAsync() =>
            Id(await Ok(await o.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Replace seal", siteId = o.Site, type = "Corrective", priority = "Low" })));
        Task<int> SetAsync(Guid wo, FourC.Cmms.Core.Work.WorkOrderStatus status) =>
            DbAsync(fx, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == wo).ExecuteUpdateAsync(x => x.SetProperty(w => w.Status, status)));
        static async Task<string> TitleAsync(HttpResponseMessage r) =>
            JsonDocument.Parse(await TextAsync(r, HttpStatusCode.Conflict)).RootElement.GetProperty("title").GetString()!;

        // Running work still requires hot work; a suspended work-at-height permit sits on work that has since been completed.
        var running = await WorkAsync();
        await SafetyRig.RequireAsync(fx, running, "HOT");
        var finished = await WorkAsync();
        var permit = await SafetyRig.PermitAsync(fx, finished, "HGT", PermitStatus.Suspended, DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(2));
        await SetAsync(finished, FourC.Cmms.Core.Work.WorkOrderStatus.Completed);

        foreach (var type in new[] { hot, hgt })
            Assert.Equal("This permit type is used by open work. Make it inactive instead.", await TitleAsync(await o.Admin.DeleteAsync($"/api/permit-types/{type}")));
        Assert.Equal("نوع التصريح هذا مستخدم في أعمال مفتوحة. اجعله غير نشط بدلًا من ذلك.",
            await TitleAsync(await BilingualEditTests.SendAsync(o.Admin, HttpMethod.Delete, $"/api/permit-types/{hot}", "ar")));
        Assert.False(await DbAsync(fx, db => db.PermitTypes.IgnoreQueryFilters().AnyAsync(t => (t.Id == hot || t.Id == hgt) && t.IsDeleted)));

        // Once the work is closed and the permit is closed, both types go (finished work keeps naming them).
        await SetAsync(running, FourC.Cmms.Core.Work.WorkOrderStatus.Closed);
        await DbAsync(fx, db => db.Permits.IgnoreQueryFilters().Where(p => p.Id == permit).ExecuteUpdateAsync(x => x.SetProperty(p => p.Status, PermitStatus.Closed)));
        foreach (var type in new[] { hot, hgt })
            Assert.Equal(HttpStatusCode.NoContent, (await o.Admin.DeleteAsync($"/api/permit-types/{type}")).StatusCode);
    }
}
