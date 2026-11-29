using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Identity;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.29.4: people are requesters, technicians or office users by what their roles allow; the plan's limits stop adding more.</summary>
public class SeatTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string OneOffice = "Your plan includes 1 office user. Ask CWorks to add more.";

    private static string[] Perms(IEnumerable<string> own, params string[] more) => [.. own, .. more];

    [Fact]
    public void Classify_follows_the_permission_sets()
    {
        string[] Of(string role) => TenantProvisioningRole(role);
        Assert.Equal(UserType.Requester, Seats.Classify(Of("Requester")));
        Assert.Equal(UserType.Technician, Seats.Classify(Of("Technician")));
        Assert.Equal(UserType.Technician, Seats.Classify(Of("Viewer")));
        Assert.Equal(UserType.Technician, Seats.Classify(Perms(Of("Technician"), Permissions.ReportsView)));
        Assert.Equal(UserType.Office, Seats.Classify(Perms(Of("Technician"), Permissions.WorkOrdersEdit)));
        Assert.Equal(UserType.Office, Seats.Classify(Of("Maintenance Manager")));
        Assert.Equal(UserType.Requester, Seats.Classify([]));
    }

    private static string[] TenantProvisioningRole(string name) =>
        FourC.Cmms.Core.Services.TenantProvisioning.DefaultRoles.First(r => r.Name == name).Permissions;

    private Task SetLimitsAsync(Guid tenant, int? office, int? technicians) => DbAsync(fx, db =>
        db.Tenants.Where(t => t.Id == tenant).ExecuteUpdateAsync(s => s.SetProperty(t => t.OfficeUserLimit, office).SetProperty(t => t.TechnicianLimit, technicians)));

    private static async Task<Guid> RoleIdAsync(HttpClient admin, string name) =>
        Id((await Ok(await admin.GetAsync("/api/roles"))).EnumerateArray().First(r => r.GetProperty("name").GetString() == name));

    private static Task<HttpResponseMessage> AddAsync(HttpClient admin, Guid role, bool active = true) =>
        admin.PostAsJsonAsync("/api/users", new { fullName = "Person", email = Addr("p"), isActive = active, roleIds = new[] { role }, password = Password });

    private static Task<HttpResponseMessage> EditAsync(HttpClient admin, Guid id, string email, Guid role, bool active = true) =>
        admin.PutAsJsonAsync($"/api/users/{id}", new { fullName = "Person", email, isActive = active, roleIds = new[] { role } });

    private static async Task<string> TitleAsync(HttpResponseMessage r) =>
        JsonDocument.Parse(await Bad(r)).RootElement.GetProperty("title").GetString()!;

    [SkippableFact]
    public async Task Adding_a_person_over_the_office_limit_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await SetLimitsAsync(org.Tenant, 1, null);
        Assert.Equal(OneOffice, await TitleAsync(await AddAsync(org.Admin, await RoleIdAsync(org.Admin, "Maintenance Manager"))));
        await Ok(await AddAsync(org.Admin, await RoleIdAsync(org.Admin, "Requester")));
    }

    [SkippableFact]
    public async Task The_plural_message_names_the_limit()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        await SetLimitsAsync(org.Tenant, 2, 1);
        var manager = await RoleIdAsync(org.Admin, "Maintenance Manager");
        await Ok(await AddAsync(org.Admin, manager));
        Assert.Equal("Your plan includes 2 office users. Ask CWorks to add more.", await TitleAsync(await AddAsync(org.Admin, manager)));
        var technician = await RoleIdAsync(org.Admin, "Technician");
        await Ok(await AddAsync(org.Admin, technician));
        Assert.Equal("Your plan includes 1 technician. Ask CWorks to add more.", await TitleAsync(await AddAsync(org.Admin, technician)));
        await SetLimitsAsync(org.Tenant, 2, 3);
        await Ok(await AddAsync(org.Admin, technician));
        await Ok(await AddAsync(org.Admin, technician));
        Assert.Equal("Your plan includes 3 technicians. Ask CWorks to add more.", await TitleAsync(await AddAsync(org.Admin, technician)));
    }

    [SkippableFact]
    public async Task Reactivating_or_promoting_over_the_limit_is_refused()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var technician = await RoleIdAsync(org.Admin, "Technician");
        var manager = await RoleIdAsync(org.Admin, "Maintenance Manager");
        await Ok(await AddAsync(org.Admin, technician));
        var inactive = await Ok(await AddAsync(org.Admin, technician, active: false));
        var office = await Ok(await AddAsync(org.Admin, manager));
        await SetLimitsAsync(org.Tenant, null, 1);
        var email = await DbAsync(fx, db => db.Users.AsNoTracking().Where(u => u.Id == Id(inactive)).Select(u => u.Email!).FirstAsync());
        Assert.Equal("Your plan includes 1 technician. Ask CWorks to add more.", await TitleAsync(await EditAsync(org.Admin, Id(inactive), email, technician, active: true)));
        var officeEmail = await DbAsync(fx, db => db.Users.AsNoTracking().Where(u => u.Id == Id(office)).Select(u => u.Email!).FirstAsync());
        Assert.Equal("Your plan includes 1 technician. Ask CWorks to add more.", await TitleAsync(await EditAsync(org.Admin, Id(office), officeEmail, technician)));
        // Staying inactive is free.
        await Ok(await EditAsync(org.Admin, Id(inactive), email, technician, active: false));
    }

    [SkippableFact]
    public async Task Lowering_a_limit_cuts_nobody_off()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var first = await UserAsync(fx, org.Admin, "Technician");
        var second = await UserAsync(fx, org.Admin, "Technician");
        await SetLimitsAsync(org.Tenant, null, 1);
        Assert.Equal(HttpStatusCode.OK, (await first.Client.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.Client.GetAsync("/api/auth/me")).StatusCode);
        var technician = await RoleIdAsync(org.Admin, "Technician");
        await Bad(await AddAsync(org.Admin, technician));
        // An edit that changes nothing about their type is not a rise, even above the limit.
        await Ok(await EditAsync(org.Admin, second.Id, second.Email, technician));
        await Ok(await EditAsync(org.Admin, second.Id, second.Email, await RoleIdAsync(org.Admin, "Requester")));
    }

    [SkippableFact]
    public async Task Role_edits_count_their_people()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        string[] technicianPerms = [Permissions.WorkOrdersView, Permissions.WorkOrdersExecute, Permissions.AssetsView];
        var role = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name = "Field crew", permissions = technicianPerms })));
        for (var i = 0; i < 3; i++) await Ok(await AddAsync(org.Admin, role));
        await SetLimitsAsync(org.Tenant, 1, null);
        // Inside the technician set: they stay technicians.
        await Ok(await org.Admin.PutAsJsonAsync($"/api/roles/{role}", new { name = "Field crew", permissions = Perms(technicianPerms, Permissions.ReportsView) }));
        Assert.Equal("This change would make 3 more people office users, and your plan includes 1. Ask CWorks to add more.",
            await TitleAsync(await org.Admin.PutAsJsonAsync($"/api/roles/{role}", new { name = "Field crew", permissions = Perms(technicianPerms, Permissions.WorkOrdersEdit) })));
        var after = await Ok(await org.Admin.GetAsync("/api/roles"));
        Assert.DoesNotContain(Permissions.WorkOrdersEdit, after.EnumerateArray().First(r => Id(r) == role).GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
    }

    [SkippableFact]
    public async Task Service_accounts_and_anonymised_people_dont_count()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var manager = await RoleIdAsync(org.Admin, "Maintenance Manager");
        var former = Id(await Ok(await AddAsync(org.Admin, manager)));
        await SetLimitsAsync(org.Tenant, 2, null);
        await Bad(await AddAsync(org.Admin, manager));
        await DbAsync(fx, db => db.Users.Where(u => u.Id == former).ExecuteUpdateAsync(s => s.SetProperty(u => u.AnonymisedAt, DateTimeOffset.UtcNow)));
        await Ok(await org.Admin.PostAsJsonAsync("/api/service-accounts", new { fullName = "Robot", roleIds = new[] { manager }, isActive = true }));
        Assert.Equal(1, (await Ok(await org.Admin.GetAsync("/api/users/seats"))).GetProperty("office").GetInt32());
        await Ok(await AddAsync(org.Admin, manager));
        await Bad(await AddAsync(org.Admin, manager));
    }

    [SkippableFact]
    public async Task Seats_endpoint_reports_counts_and_limits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var technician = await UserAsync(fx, org.Admin, "Technician");
        await UserAsync(fx, org.Admin, "Requester");
        await UserAsync(fx, org.Admin, "Requester");
        // Invited people (active, no password yet) count.
        await DbAsync(fx, db => db.Users.Where(u => u.Id == technician.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.InvitedAt, DateTimeOffset.UtcNow).SetProperty(u => u.PasswordHash, (string?)null)));
        await SetLimitsAsync(org.Tenant, 5, 15);
        var seats = await Ok(await org.Admin.GetAsync("/api/users/seats"));
        Assert.Equal((1, 5, 1, 15, 2), (seats.GetProperty("office").GetInt32(), seats.GetProperty("officeLimit").GetInt32(),
            seats.GetProperty("technicians").GetInt32(), seats.GetProperty("technicianLimit").GetInt32(), seats.GetProperty("requesters").GetInt32()));
        await SetLimitsAsync(org.Tenant, null, null);
        Assert.Equal(JsonValueKind.Null, (await Ok(await org.Admin.GetAsync("/api/users/seats"))).GetProperty("officeLimit").ValueKind);
        // Only people who manage users may look.
        Assert.Equal(HttpStatusCode.Forbidden, (await technician.Client.GetAsync("/api/users/seats")).StatusCode);
    }

    [SkippableFact]
    public async Task Limit_messages_have_Arabic()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var manager = await RoleIdAsync(org.Admin, "Maintenance Manager");
        var technician = await RoleIdAsync(org.Admin, "Technician");
        await Ok(await AddAsync(org.Admin, manager));
        await Ok(await AddAsync(org.Admin, technician));
        await Ok(await AddAsync(org.Admin, technician));
        await SetLimitsAsync(org.Tenant, 2, 2);
        var english = new[] { await TitleAsync(await AddAsync(org.Admin, manager)), await TitleAsync(await AddAsync(org.Admin, technician)) };
        org.Admin.DefaultRequestHeaders.Add("Accept-Language", "ar");
        var arabic = new[] { await TitleAsync(await AddAsync(org.Admin, manager)), await TitleAsync(await AddAsync(org.Admin, technician)) };
        for (var i = 0; i < 2; i++)
        {
            Assert.NotEqual(english[i], arabic[i]);
            Assert.DoesNotContain("Your plan", arabic[i]);
            Assert.Contains("2", arabic[i]);
        }
    }

    [SkippableFact]
    public async Task A_role_edit_that_moves_one_person_uses_the_singular_sentence()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        string[] technicianPerms = [Permissions.WorkOrdersView, Permissions.AssetsView];
        var role = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name = "Field crew", permissions = technicianPerms })));
        await Ok(await AddAsync(org.Admin, role));
        await SetLimitsAsync(org.Tenant, 1, null);
        Assert.Equal("This change would make 1 more person an office user, and your plan includes 1. Ask CWorks to add more.",
            await TitleAsync(await org.Admin.PutAsJsonAsync($"/api/roles/{role}", new { name = "Field crew", permissions = Perms(technicianPerms, Permissions.WorkOrdersEdit) })));
        // A requester role: one person becomes a technician.
        var desk = Id(await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name = "Desk", permissions = new[] { Permissions.RequestsCreate } })));
        await Ok(await AddAsync(org.Admin, desk));
        await SetLimitsAsync(org.Tenant, null, 0);
        Assert.Equal("This change would make 1 more person a technician, and your plan includes 0. Ask CWorks to add more.",
            await TitleAsync(await org.Admin.PutAsJsonAsync($"/api/roles/{desk}", new { name = "Desk", permissions = new[] { Permissions.RequestsCreate, Permissions.WorkOrdersView } })));
    }
}
