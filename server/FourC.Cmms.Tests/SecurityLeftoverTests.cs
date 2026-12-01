using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.ImportFiles;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.30.0 Task 20: what 0.9.1 and 0.25.0 left behind, each with a test that failed before its fix or that proves it was already fixed
/// (spec §7.6). 0.25.0-1 (log volume on bulk runs) is measured separately; 0.25.0-6 (two comments) has nothing to test.
/// </summary>
public class SecurityLeftoverTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static async Task<Guid> PlaceAsync(HttpClient admin, Guid site, Guid? parent, string code, string type = "Building") =>
        Id(await Ok(await admin.PostAsJsonAsync("/api/locations", new { siteId = site, parentId = parent, code, name = code, type, criticality = "Medium", isActive = true })));

    private static async Task<Guid> RoleIdAsync(HttpClient admin, string role) =>
        Id((await Ok(await admin.GetAsync("/api/roles"))).EnumerateArray().First(r => r.GetProperty("name").GetString() == role));

    private static async Task<JsonElement> UserRowAsync(HttpClient c, Guid id) =>
        (await Ok(await c.GetAsync("/api/users"))).EnumerateArray().Single(u => u.GetProperty("id").GetGuid() == id);

    // ---------------------------------------------------------------- 0.9.1-3

    [SkippableFact]
    public async Task Limited_admin_edits_user_whose_deleted_places_were_inside_access()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var b1 = await PlaceAsync(org.Admin, org.Site, null, "B1");
        var g1 = await PlaceAsync(org.Admin, org.Site, b1, "G1", "Floor");
        var (editor, _) = await SiteAccessTests.UserAsync(fx, org.Admin, "Administrator", null, [b1]);
        var (_, target) = await SiteAccessTests.UserAsync(fx, org.Admin, "Maintenance Manager", null, [g1]);
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/locations/{g1}")).StatusCode);
        var row = await UserRowAsync(org.Admin, target);
        Assert.Equal([g1], row.GetProperty("deletedLocationIds").EnumerateArray().Select(x => x.GetGuid()).ToList());

        // Every place they were given is gone, and each was inside the editor's own: the person is the editor's to change.
        var manager = await RoleIdAsync(org.Admin, "Maintenance Manager");
        var edit = await editor.PutAsJsonAsync($"/api/users/{target}", new
        {
            fullName = "Renamed", email = row.GetProperty("email").GetString(), isActive = true, roleIds = new[] { manager },
            siteIds = row.GetProperty("siteIds").EnumerateArray().Select(x => x.GetGuid()).ToList(), locationIds = new[] { g1 },
        });
        await Ok(edit);
        Assert.Equal("Renamed", (await UserRowAsync(org.Admin, target)).GetProperty("fullName").GetString());
    }

    [SkippableFact]
    public async Task Limited_admin_still_cannot_edit_a_user_whose_deleted_place_was_outside_access()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var b1 = await PlaceAsync(org.Admin, org.Site, null, "B1");
        var b2 = await PlaceAsync(org.Admin, org.Site, null, "B2");
        var (editor, _) = await SiteAccessTests.UserAsync(fx, org.Admin, "Administrator", null, [b1]);
        var (_, target) = await SiteAccessTests.UserAsync(fx, org.Admin, "Maintenance Manager", null, [b2]);
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/locations/{b2}")).StatusCode);
        var row = await UserRowAsync(org.Admin, target);

        var manager = await RoleIdAsync(org.Admin, "Maintenance Manager");
        var edit = await editor.PutAsJsonAsync($"/api/users/{target}", new
        {
            fullName = "Renamed", email = row.GetProperty("email").GetString(), isActive = true, roleIds = new[] { manager },
            siteIds = new[] { org.Site }, locationIds = new[] { b2 },
        });
        Assert.Contains("You can only change people whose access is inside yours.", await Bad(edit));
    }

    // ---------------------------------------------------------------- 0.9.1-5

    [SkippableFact]
    public async Task Outside_places_labelled_hidden_not_deleted()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var b1 = await PlaceAsync(org.Admin, org.Site, null, "B1");
        var b2 = await PlaceAsync(org.Admin, org.Site, null, "B2");
        var gone = await PlaceAsync(org.Admin, org.Site, null, "G1");
        var (editor, _) = await SiteAccessTests.UserAsync(fx, org.Admin, "Administrator", null, [b1]);
        var (_, target) = await SiteAccessTests.UserAsync(fx, org.Admin, "Maintenance Manager", null, [b2, gone]);
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/locations/{gone}")).StatusCode);

        // The editor's tree doesn't hold B2, but B2 exists: the server calls only the deleted place deleted.
        var listed = await Ok(await editor.GetAsync("/api/locations"));
        var tree = (listed.ValueKind == JsonValueKind.Array ? listed : listed.GetProperty("items")).EnumerateArray().Select(Id).ToList();
        Assert.DoesNotContain(b2, tree);
        var row = await UserRowAsync(editor, target);
        Assert.Equal([gone], row.GetProperty("deletedLocationIds").EnumerateArray().Select(x => x.GetGuid()).ToList());
        Assert.Contains(b2, row.GetProperty("locationIds").EnumerateArray().Select(x => x.GetGuid()));
    }

    // ---------------------------------------------------------------- 0.9.1-6

    private static readonly string[] AssetHeadings = ["Asset number", "Name", "Site code", "Location code"];

    /// <summary>All the text inside an Excel file (its parts are zipped XML).</summary>
    private static string TextOf(byte[] xlsx)
    {
        using var zip = new ZipArchive(new MemoryStream(xlsx));
        var all = new StringBuilder();
        foreach (var part in zip.Entries)
        {
            using var reader = new StreamReader(part.Open());
            all.Append(reader.ReadToEnd());
        }
        return all.ToString();
    }

    /// <summary>
    /// Ruling (by design): the import loads every asset number for a limited person, marked hidden, only so that numbering skips them and
    /// a typed number that is taken in another site is refused. Nothing it says or returns carries a number the person didn't type.
    /// </summary>
    [SkippableFact]
    public async Task Import_reveals_no_hidden_asset_numbers()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SiteAccessTests.WorldAsync(fx, "Import Reveal Co");
        var (c, _) = await SiteAccessTests.UserAsync(fx, w.Admin, "Administrator", [w.A.Site]);
        var hidden = w.B.AssetNumber;

        // New assets with no number are numbered past the hidden one; neither the check nor the run says it exists.
        var book = Book(new Sheet("Assets", AssetHeadings, [null, "First new pump", "A", null], [null, "Second new pump", "A", null]));
        var check = await CheckAsync(c, book);
        var run = await RunAsync(c, book);
        Assert.DoesNotContain(hidden, check.GetRawText());
        Assert.DoesNotContain(hidden, run.GetRawText());
        Assert.Equal(2, Count(SheetOf(run, "Assets"), "new"));
        var numbers = (await Ok(await c.GetAsync("/api/assets?pageSize=100"))).GetProperty("items").EnumerateArray().Select(a => a.GetProperty("assetNumber").GetString()).ToList();
        Assert.DoesNotContain(hidden, numbers);
        Assert.Equal(3, numbers.Count); // the site's own asset and the two new ones

        // A typed number that is taken in a site the person can't see is refused, and the refusal says nothing about that asset.
        var typed = RunAsync(c, Book(new Sheet("Assets", AssetHeadings, [hidden, "Copy", "A", null])));
        var typedSheet = SheetOf(await typed, "Assets");
        Assert.Equal([$"{hidden} is used in a site you can't see."], ProblemsOf(typedSheet).ToList());
        var typedText = (await typed).GetRawText();
        Assert.DoesNotContain("Pump B", typedText);
        Assert.DoesNotContain("Site B", typedText);

        // "Download current data" holds only what the person sees.
        var current = TextOf(await (await c.GetAsync("/api/import/current")).Content.ReadAsByteArrayAsync());
        Assert.DoesNotContain(hidden, current);
        Assert.DoesNotContain("Pump B", current);
    }

    // ---------------------------------------------------------------- 0.9.1-7

    [SkippableFact]
    public async Task Team_covering_every_site_stays_so_after_limited_edit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SiteAccessTests.WorldAsync(fx, "Team Every Site Co");
        var (limited, _) = await SiteAccessTests.UserAsync(fx, w.Admin, "Administrator", [w.A.Site]);
        var team = Id(await Ok(await w.Admin.PostAsJsonAsync("/api/teams", new { code = "ALL", name = "Everywhere", siteId = (Guid?)null, memberIds = Array.Empty<Guid>(), isActive = true })));
        var seen = (await Ok(await limited.GetAsync("/api/teams"))).EnumerateArray().Single(t => Id(t) == team);
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("siteId").ValueKind);

        // Renaming it, or taking it out of service, keeps it a team of every site.
        await Ok(await limited.PutAsJsonAsync($"/api/teams/{team}", new { code = "ALL", name = "Everywhere, renamed", siteId = (Guid?)null, memberIds = Array.Empty<Guid>(), isActive = true, rowVersion = seen.GetProperty("rowVersion").GetString() }));

        var after = (await Ok(await w.Admin.GetAsync("/api/teams"))).EnumerateArray().Single(t => Id(t) == team);
        Assert.Equal("Everywhere, renamed", after.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("siteId").ValueKind);
        Assert.Contains(team, (await Ok(await w.Admin.GetAsync($"/api/teams?siteId={w.B.Site}"))).EnumerateArray().Select(Id));

        // A limited person still can't make a new team of every site.
        var fresh = await limited.PostAsJsonAsync("/api/teams", new { code = "NEW", name = "New", siteId = (Guid?)null, memberIds = Array.Empty<Guid>(), isActive = true });
        Assert.Contains("Choose the team's site.", await Bad(fresh));
    }

    // ---------------------------------------------------------------- 0.25.0-2

    private Task<string?> HashAsync(Guid userId) =>
        DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == userId).Select(u => u.PasswordHash).SingleAsync());

    private Task<int> RenewedEventsAsync(Guid userId) =>
        DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().CountAsync(a => a.EntityId == userId && a.Action == "PasswordRenewed"));

    private static Task<HttpResponseMessage> Renew(HttpClient c, string email, string password, string next) =>
        c.PostAsJsonAsync("/api/auth/renew-password", new { email, password, newPassword = next, rememberMe = false });

    [SkippableFact]
    public async Task Renew_password_refused_when_not_expired()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var person = await UserAsync(fx, org.Admin, "Technician");
        var before = await HashAsync(person.Id);
        var c = fx.Client();

        var refused = await Renew(c, person.Email, Password, "Renewed0ne!x");

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        var body = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Your password hasn't expired. Use Change password instead.", body.GetProperty("title").GetString());
        Assert.Equal("password-not-expired", body.GetProperty("code").GetString());
        Assert.Equal(before, await HashAsync(person.Id)); // nothing changed, no session
        Assert.Equal(0, await RenewedEventsAsync(person.Id));
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/auth/me")).StatusCode);
        await Ok(await person.Client.GetAsync("/api/auth/me")); // the person's own device stays signed in

        // A wrong password is still just refused as wrong: the answer never tells a stranger whether a password has expired.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Renew(fx.Client(), person.Email, "Not-the-one-1", "Renewed0ne!x")).StatusCode);
    }

    [SkippableFact]
    public async Task Renew_password_works_when_expired_reset_or_below_the_rules()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);

        // Below today's rules: the organization asked for 12 characters; this password has 10.
        var short1 = await UserAsync(fx, org.Admin, "Technician");
        await Ok(await PasswordRuleTests.SetSecurity(org.Admin, min: 12));
        await Ok(await Renew(fx.Client(), short1.Email, Password, "Renewed0ne!xyz"));
        Assert.Equal(1, await RenewedEventsAsync(short1.Id));

        // Expired.
        await Ok(await PasswordRuleTests.SetSecurity(org.Admin, expiry: 30));
        var old = await UserAsync(fx, org.Admin, "Technician");
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == old.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.PasswordChangedAt, DateTimeOffset.UtcNow.AddDays(-31))));
        await Ok(await Renew(fx.Client(), old.Email, Password, "Renewed0ne!xyz"));
        Assert.Equal(1, await RenewedEventsAsync(old.Id));

        // An administrator's reset.
        await Ok(await PasswordRuleTests.SetSecurity(org.Admin));
        var reset = await UserAsync(fx, org.Admin, "Technician");
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == reset.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.MustChangePassword, true)));
        await Ok(await Renew(fx.Client(), reset.Email, Password, "Renewed0ne!xyz"));
        Assert.Equal(1, await RenewedEventsAsync(reset.Id));
    }

    [SkippableFact]
    public async Task Refusal_does_not_block_a_two_step_person_renewing_an_expired_password()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await SignInGateTests.TwoStepOnAsync(org.Admin);
        await Ok(await PasswordRuleTests.SetSecurity(org.Admin, expiry: 30));
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == org.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.PasswordChangedAt, DateTimeOffset.UtcNow.AddDays(-31))));
        var before = await HashAsync(org.AdminId);
        var c = fx.Client();

        // The renewal page's own route, for a person whose password expired and who uses two-step: not "hasn't expired", but the second step.
        var renew = await Renew(c, org.AdminEmail, SignInGateTests.AdminPassword, "Hijacked0ne!x");
        await SignInGateTests.Refused(renew, HttpStatusCode.Forbidden, "two-step");
        Assert.Equal(before, await HashAsync(org.AdminId)); // the new password was dropped, as before
        var asked = await SignInGateTests.Refused(await SignInGateTests.CodeAsync(c, Authenticator.Code(secret, 1)), HttpStatusCode.Forbidden, "new-password");
        Assert.Equal("Your password has expired. Choose a new one.", asked.GetProperty("title").GetString());

        // With the code, they choose the new password on the ticket and are signed in.
        await Ok(await SignInGateTests.NewPasswordAsync(c, "Renewed0ne!x"));
        await Ok(await c.GetAsync("/api/auth/me"));
        Assert.Equal(1, await RenewedEventsAsync(org.AdminId));
    }

    [SkippableFact]
    public async Task Two_step_person_below_the_rules_renewing_chooses_a_new_password_after_the_code()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await SignInGateTests.TwoStepOnAsync(org.Admin);
        await Ok(await PasswordRuleTests.SetSecurity(org.Admin, min: 12)); // the password has 10 characters: below the rules (RenewalNeeded, password-rules)
        var before = await HashAsync(org.AdminId);
        var c = fx.Client();

        // R72's other path: a renewal really is needed, so the ticket carries the new password step; nothing is saved before the code.
        var renew = await Renew(c, org.AdminEmail, SignInGateTests.AdminPassword, "Hijacked0ne!xy");
        await SignInGateTests.Refused(renew, HttpStatusCode.Forbidden, "two-step");
        Assert.Equal(before, await HashAsync(org.AdminId));
        var asked = await SignInGateTests.Refused(await SignInGateTests.CodeAsync(c, Authenticator.Code(secret, 1)), HttpStatusCode.Forbidden, "new-password");
        Assert.Equal("Choose a new password.", asked.GetProperty("title").GetString()); // the ticket doesn't hold the typed password, so no "rules changed"

        // A password still below the rules is refused on the ticket; one that meets them signs in.
        Assert.Equal(HttpStatusCode.BadRequest, (await SignInGateTests.NewPasswordAsync(c, "Short0ne!x")).StatusCode);
        await Ok(await SignInGateTests.NewPasswordAsync(c, "Renewed0ne!xyz"));
        await Ok(await c.GetAsync("/api/auth/me"));
        Assert.NotEqual(before, await HashAsync(org.AdminId));
        Assert.Equal(1, await RenewedEventsAsync(org.AdminId));
    }

    [SkippableFact]
    public async Task Non_expired_two_step_person_renewing_is_signed_in_with_the_code_and_the_password_stays()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var (secret, _) = await SignInGateTests.TwoStepOnAsync(org.Admin);
        var before = await HashAsync(org.AdminId);
        var c = fx.Client();

        var renew = await Renew(c, org.AdminEmail, SignInGateTests.AdminPassword, "Hijacked0ne!x"); // R72: nothing says it hasn't expired
        await SignInGateTests.Refused(renew, HttpStatusCode.Forbidden, "two-step");
        var code = await c.PostAsJsonAsync("/api/auth/two-step", new { code = Authenticator.Code(secret, 1) });
        Assert.True(code.IsSuccessStatusCode, await code.Content.ReadAsStringAsync()); // signed in, not asked for a new password
        await Ok(await c.GetAsync("/api/auth/me"));
        Assert.Equal(before, await HashAsync(org.AdminId)); // the password typed as the new one was dropped
        Assert.Equal(0, await RenewedEventsAsync(org.AdminId));
    }

    // ---------------------------------------------------------------- 0.25.0-3

    [SkippableFact]
    public async Task Deleted_employee_can_be_anonymised()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var email = Addr("leaver");
        var employee = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "E-099", fullName = "Karim Saad", email, phone = "0100", hourlyRate = 10m, isActive = true })));
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/employees/{employee}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.GetAsync($"/api/employees/{employee}")).StatusCode); // gone from the lists

        var preview = await Ok(await org.Admin.GetAsync($"/api/anonymise/preview?employeeId={employee}"));
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("blocked").ValueKind); // having left, deleted counts as inactive
        Assert.Equal("Former employee E-099", preview.GetProperty("placeholder").GetString());
        await Ok(await org.Admin.PostAsJsonAsync("/api/anonymise", new { employeeId = employee, confirm = "E-099" }));

        var row = await DbAsync(fx, db => db.Employees.IgnoreQueryFilters().AsNoTracking().Where(e => e.Id == employee)
            .Select(e => new { e.FullName, e.Email, e.Phone, e.AnonymisedAt, e.IsDeleted }).SingleAsync());
        Assert.Equal("Former employee E-099", row.FullName);
        Assert.Null(row.Email);
        Assert.Null(row.Phone);
        Assert.NotNull(row.AnonymisedAt);
        Assert.True(row.IsDeleted);
        // The log no longer holds the name or address.
        var left = await DbAsync(fx, db => db.AuditEntries.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.TenantId == org.Tenant && a.Changes != null && (a.Changes.Contains("Karim Saad") || a.Changes.Contains(email))).CountAsync());
        Assert.Equal(0, left);
        // Once is enough.
        Assert.Contains("already anonymised", await Bad(await org.Admin.PostAsJsonAsync("/api/anonymise", new { employeeId = employee, confirm = "E-099" })));
    }

    [SkippableFact]
    public async Task Deleted_employee_is_anonymised_with_their_sign_in()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var karim = await UserAsync(fx, org.Admin, "Technician", name: "Karim Saad");
        var employee = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "E-098", fullName = "Karim Saad", email = karim.Email, userId = karim.Id, hourlyRate = 10m, isActive = true })));
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/employees/{employee}")).StatusCode);
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == karim.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));

        // From the sign-in: the (deleted) employee it belongs to is anonymised with it, so no copy of the name stays on their record.
        await Ok(await org.Admin.PostAsJsonAsync("/api/anonymise", new { userId = karim.Id, confirm = "E-098" }));

        var names = await DbAsync(fx, async db => new
        {
            Employee = await db.Employees.IgnoreQueryFilters().Where(e => e.Id == employee).Select(e => e.FullName).SingleAsync(),
            User = await db.Users.IgnoreQueryFilters().Where(u => u.Id == karim.Id).Select(u => u.FullName).SingleAsync(),
        });
        Assert.Equal("Former employee E-098", names.Employee);
        Assert.Equal("Former employee E-098", names.User);
    }

    [SkippableFact]
    public async Task Sign_in_linked_to_a_deleted_and_a_live_employee_is_anonymised_as_the_live_one()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var karim = await UserAsync(fx, org.Admin, "Technician", name: "Karim Saad");
        var old = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "E-OLD", fullName = "Karim Saad", userId = karim.Id, hourlyRate = 10m, isActive = true })));
        Assert.Equal(HttpStatusCode.NoContent, (await org.Admin.DeleteAsync($"/api/employees/{old}")).StatusCode); // keeps its link to the sign-in
        var live = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/employees", new { code = "E-NEW", fullName = "Karim Saad", userId = karim.Id, hourlyRate = 10m, isActive = true })));
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == karim.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));

        // The live record decides: it is still active, so the person must be made inactive first.
        var preview = await Ok(await org.Admin.GetAsync($"/api/anonymise/preview?userId={karim.Id}"));
        Assert.Equal("Former employee E-NEW", preview.GetProperty("placeholder").GetString());
        Assert.Contains("Make the person inactive first.", preview.GetProperty("blocked").GetString());
        Assert.Contains("inactive first", await Bad(await org.Admin.PostAsJsonAsync("/api/anonymise", new { userId = karim.Id, confirm = "E-NEW" })));

        await DbAsync(fx, db => db.Employees.IgnoreQueryFilters().Where(e => e.Id == live).ExecuteUpdateAsync(s => s.SetProperty(e => e.IsActive, false)));
        await Ok(await org.Admin.PostAsJsonAsync("/api/anonymise", new { userId = karim.Id, confirm = "E-NEW" }));
        var names = await DbAsync(fx, async db => new
        {
            Live = await db.Employees.IgnoreQueryFilters().Where(e => e.Id == live).Select(e => new { e.FullName, e.AnonymisedAt }).SingleAsync(),
            User = await db.Users.IgnoreQueryFilters().Where(u => u.Id == karim.Id).Select(u => u.FullName).SingleAsync(),
        });
        Assert.Equal("Former employee E-NEW", names.Live.FullName);
        Assert.NotNull(names.Live.AnonymisedAt);
        Assert.Equal("Former employee E-NEW", names.User);
    }

    // ---------------------------------------------------------------- 0.25.0-4

    private static async Task<List<(string Action, Dictionary<string, JsonElement> Changes)>> SiteHistoryAsync(HttpClient c, Guid site)
    {
        var rows = await Ok(await c.GetAsync($"/api/audit?entityType=Site&entityId={site}"));
        return [.. rows.EnumerateArray().Select(r => (r.GetProperty("action").GetString()!,
            r.GetProperty("changes").ValueKind == JsonValueKind.String
                ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(r.GetProperty("changes").GetString()!)!
                : r.GetProperty("changes").ValueKind == JsonValueKind.Object ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(r.GetProperty("changes").GetRawText())! : []))];
    }

    [SkippableFact]
    public async Task Site_settings_logged_per_setting()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var w = await SiteAccessTests.WorldAsync(fx, "Site Log Co");
        var created = (await SiteHistoryAsync(w.Admin, w.A.Site)).Count;

        await SiteSettingsTests.SetSiteAsync(w.Admin, w.A.Site, new { workOrderNumberPrefix = "A-WO-", emailSenderName = "Alpha" });
        var first = (await SiteHistoryAsync(w.Admin, w.A.Site)).First(h => h.Action == "Updated").Changes;
        Assert.Equal(["site.emailSenderName", "site.workOrderNumberPrefix"], first.Keys.Order().ToList()); // one change per setting, no "Settings" block
        Assert.Equal("A-WO-", first["site.workOrderNumberPrefix"].GetProperty("to").GetString());
        Assert.Equal("Alpha", first["site.emailSenderName"].GetProperty("to").GetString());

        // Changing one setting logs that one; saving the same again logs nothing.
        await SiteSettingsTests.SetSiteAsync(w.Admin, w.A.Site, new { workOrderNumberPrefix = "A-JOB-", emailSenderName = "Alpha" });
        await SiteSettingsTests.SetSiteAsync(w.Admin, w.A.Site, new { workOrderNumberPrefix = "A-JOB-", emailSenderName = "Alpha" });
        var history = await SiteHistoryAsync(w.Admin, w.A.Site);
        var updates = history.Where(h => h.Action == "Updated").ToList();
        Assert.Equal(2, updates.Count);
        var second = updates[0].Changes;
        Assert.Equal(["site.workOrderNumberPrefix"], second.Keys.ToList());
        Assert.Equal("A-WO-", second["site.workOrderNumberPrefix"].GetProperty("from").GetString());
        Assert.Equal("A-JOB-", second["site.workOrderNumberPrefix"].GetProperty("to").GetString());
        Assert.Equal(created + 2, history.Count);

        // "Last changed by" for the site's own setting; another site, never changed, has none.
        var last = await Ok(await w.Admin.GetAsync($"/api/activity/last-changed?entityType=Site&entityId={w.A.Site}&keys=site.workOrderNumberPrefix&keys=site.defaultStoreId"));
        var row = Assert.Single(last.EnumerateArray());
        Assert.Equal("site.workOrderNumberPrefix", row.GetProperty("key").GetString());
        Assert.Equal("Admin", row.GetProperty("userName").GetString());
        var other = await Ok(await w.Admin.GetAsync($"/api/activity/last-changed?entityType=Site&entityId={w.B.Site}&keys=site.workOrderNumberPrefix"));
        Assert.Empty(other.EnumerateArray());
        // "site.*" asks for the page as a whole: any setting of this site.
        var page = Assert.Single((await Ok(await w.Admin.GetAsync($"/api/activity/last-changed?entityType=Site&entityId={w.A.Site}&keys=site.*"))).EnumerateArray());
        Assert.Equal("site.*", page.GetProperty("key").GetString());
        Assert.Empty((await Ok(await w.Admin.GetAsync($"/api/activity/last-changed?entityType=Site&entityId={w.B.Site}&keys=site.*"))).EnumerateArray());

        // A limited administrator asking about a site they can't see learns nothing: not who, not when.
        await SiteSettingsTests.SetSiteAsync(w.Admin, w.B.Site, new { workOrderNumberPrefix = "B-WO-" });
        var (limited, _) = await SiteAccessTests.UserAsync(fx, w.Admin, "Administrator", [w.A.Site]);
        Assert.Empty((await Ok(await limited.GetAsync($"/api/activity/last-changed?entityType=Site&entityId={w.B.Site}&keys=site.workOrderNumberPrefix"))).EnumerateArray());
        Assert.Empty((await Ok(await limited.GetAsync($"/api/activity/last-changed?entityType=Site&entityId={w.B.Site}&keys=site.*"))).EnumerateArray());
        Assert.Single((await Ok(await limited.GetAsync($"/api/activity/last-changed?entityType=Site&entityId={w.A.Site}&keys=site.*"))).EnumerateArray());
    }

    private static async Task<List<string>> LastChangedKeysAsync(HttpClient c, params string[] keys) =>
        [.. (await Ok(await c.GetAsync($"/api/activity/last-changed?entityType=Tenant{string.Concat(keys.Select(k => $"&keys={Uri.EscapeDataString(k)}"))}")))
            .EnumerateArray().Select(r => r.GetProperty("key").GetString()!)];

    [SkippableFact]
    public async Task Settings_pages_find_their_own_last_change_among_the_keys_the_save_logs()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        string[] email = ["settings.emailEnabled", "settings.disabledEmails", "settings.emailRecipients"];
        string[] purchasing = ["settings.purchaseRequestRecipientIds"];
        string[] contracts = ["settings.contractAlertRecipientIds"];
        string[] organization = ["name", "settings.timeZone", "settings.currency"];
        string[] all = [.. email, .. purchasing, .. contracts, .. organization];

        // E-mail on, through the shared PUT /settings: only the notification keys name it, not the organization's.
        await TestSettings.SetSettingsAsync(org.Admin, s => s["emailEnabled"] = true);
        Assert.Equal(["settings.emailEnabled"], await LastChangedKeysAsync(org.Admin, all));

        await TestSettings.SetSettingsAsync(org.Admin, s => s["purchaseRequestRecipientIds"] = new System.Text.Json.Nodes.JsonArray(org.AdminId.ToString()));
        await TestSettings.SetSettingsAsync(org.Admin, s => s["contractAlertRecipientIds"] = new System.Text.Json.Nodes.JsonArray(org.AdminId.ToString()));
        Assert.Equal(["settings.contractAlertRecipientIds", "settings.emailEnabled", "settings.purchaseRequestRecipientIds"], (await LastChangedKeysAsync(org.Admin, all)).Order().ToList());
        Assert.Empty(await LastChangedKeysAsync(org.Admin, organization)); // none of that is the organization page's

        // The organization's own: a field, and the name (logged as "name", not "settings.name").
        await TestSettings.SetSettingsAsync(org.Admin, s => s["timeZone"] = "Africa/Cairo");
        var current = await Ok(await org.Admin.GetAsync("/api/settings"));
        await Ok(await org.Admin.PutAsJsonAsync("/api/settings", new { name = "Renamed Co", settings = current.GetProperty("settings") }));
        Assert.Equal(["name", "settings.timeZone"], (await LastChangedKeysAsync(org.Admin, organization)).Order().ToList());
    }
}
