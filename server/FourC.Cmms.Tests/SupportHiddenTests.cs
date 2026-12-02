using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>The hidden support account (0.30.1) stays out of everything person-like in the client's organization.</summary>
public class SupportHiddenTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private const string Reviews = AccessReviewTests.Reviews;

    private async Task<AppUser> SupportOf(Loop.Org org) => await DbAsync(fx, db => SupportAccounts.EnsureAsync(db, org.Tenant, default));

    private static IEnumerable<Guid> Ids(JsonElement list) => list.EnumerateArray().Select(Id);

    [SkippableFact]
    public async Task Not_in_users_lookup_or_seats()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var seatsBefore = (await Ok(await org.Admin.GetAsync("/api/users/seats"))).GetRawText();
        var support = await SupportOf(org);

        Assert.DoesNotContain(support.Id, Ids(await Ok(await org.Admin.GetAsync("/api/users"))));
        Assert.DoesNotContain(support.Id, Ids(await Ok(await org.Admin.GetAsync("/api/users/lookup"))));
        Assert.Contains(org.AdminId, Ids(await Ok(await org.Admin.GetAsync("/api/users"))));
        // A service account is still listed (the API-keys picker reads it from here).
        var robot = await UserAsync(fx, org.Admin, "Technician", name: "Robot");
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == robot.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsServiceAccount, true)));
        Assert.Contains(robot.Id, Ids(await Ok(await org.Admin.GetAsync("/api/users"))));
        Assert.Equal(seatsBefore, (await Ok(await org.Admin.GetAsync("/api/users/seats"))).GetRawText());
    }

    [SkippableFact]
    public async Task User_endpoints_answer_not_found()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var support = await SupportOf(org);
        var id = support.Id;
        var now = DateTimeOffset.UtcNow;
        var deviceId = await DbAsync(fx, async db =>
        {
            var session = new UserSession { TenantId = org.Tenant, UserId = id, DeviceName = "Chrome on Windows", CreatedAt = now, LastSeenAt = now, ExpiresAt = now.AddHours(8) };
            db.UserSessions.Add(session);
            await db.SaveChangesAsync();
            return session.Id;
        });
        var edit = new { fullName = "Changed", email = Addr("changed"), isActive = true, roleIds = Array.Empty<Guid>() };

        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PutAsJsonAsync($"/api/users/{id}", edit)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PostAsync($"/api/users/{id}/invite", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PostAsJsonAsync($"/api/users/{id}/password", new { password = "Passw0rd!new" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.GetAsync($"/api/users/{id}/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PostAsync($"/api/users/{id}/devices/{deviceId}/sign-out", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PostAsync($"/api/users/{id}/sign-out-everywhere", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.GetAsync($"/api/anonymise/preview?userId={id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.PostAsJsonAsync("/api/anonymise", new { userId = id, confirm = "x" })).StatusCode);

        Assert.Null(await DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().Where(x => x.Id == deviceId).Select(x => x.RevokedAt).SingleAsync()));
        // Nothing changed: still the hidden account, active, not anonymised.
        var row = await DbAsync(fx, db => db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == id));
        Assert.Equal(SupportAccounts.FullName, row.FullName);
        Assert.True(row.IsActive);
        Assert.Null(row.AnonymisedAt);
    }

    [SkippableFact]
    public async Task Not_an_access_review_row()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var support = await SupportOf(org);

        var review = await Ok(await org.Admin.PostAsync(Reviews, null));
        var rows = review.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("personId").GetGuid()).ToList();
        Assert.DoesNotContain(support.Id, rows);
        Assert.Contains(org.AdminId, rows);

        var decision = await org.Admin.PutAsJsonAsync($"{Reviews}/{Id(review)}/rows/{support.Id}", new { decision = "deactivate" });
        Assert.Contains(decision.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.NotFound });
        Assert.True((await DbAsync(fx, db => db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == support.Id))).IsActive);
    }

    [SkippableFact]
    public async Task Not_in_usage_devices()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var support = await SupportOf(org);
        using var scope = fx.Factory!.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();
        var before = (await ClientUsage.MeasureAsync(options, org.Tenant, DateTimeOffset.UtcNow, default)).Devices;
        Assert.True(before >= 1); // the admin's own sign-in

        var now = DateTimeOffset.UtcNow;
        await DbAsync(fx, async db =>
        {
            db.UserSessions.Add(new UserSession { TenantId = org.Tenant, UserId = support.Id, DeviceName = "Chrome on Windows", CreatedAt = now, LastSeenAt = now, ExpiresAt = now.AddHours(8), SupportVisitId = Guid.NewGuid() });
            return await db.SaveChangesAsync();
        });
        Assert.Equal(before, (await ClientUsage.MeasureAsync(options, org.Tenant, DateTimeOffset.UtcNow, default)).Devices);
    }

    [SkippableFact]
    public async Task Never_required_two_step()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var support = await SupportOf(org);
        await Ok(await org.Admin.PutAsJsonAsync("/api/settings/security/two-step", new { requireFor = new[] { "everyone" } }));
        var (admin, account) = await DbAsync(fx, async db =>
        {
            var perms = new PermissionService(new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()),
                fx.Factory!.Services.GetRequiredService<IServiceScopeFactory>());
            var a = await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == org.AdminId);
            var s = await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == support.Id);
            return (await TwoStepRules.RequiredAsync(db, perms, a, default), await TwoStepRules.RequiredAsync(db, perms, s, default));
        });
        Assert.True(admin);
        Assert.False(account);
        // The preview counts only people: the admin alone.
        var preview = await Ok(await org.Admin.PostAsJsonAsync("/api/settings/security/two-step/preview", new { requireFor = new[] { "everyone" } }));
        Assert.Equal(1, preview.GetProperty("asked").GetInt32());
    }

    [SkippableFact]
    public async Task Cannot_ask_for_a_password_link()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var support = await SupportOf(org);
        var anon = fx.Client();
        var unknown = await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = Addr("nobody") });
        var known = await anon.PostAsJsonAsync("/api/auth/forgot-password", new { email = support.Email });
        Assert.Equal(HttpStatusCode.OK, known.StatusCode);
        Assert.Equal(await unknown.Content.ReadAsStringAsync(), await known.Content.ReadAsStringAsync());
        Assert.False(await DbAsync(fx, db => db.PasswordLinks.IgnoreQueryFilters().AnyAsync(l => l.UserId == support.Id)));
        Assert.Empty(await RowsAsync(fx, support.Email!));
        // And it cannot sign in with anything.
        Assert.False((await anon.PostAsJsonAsync("/api/auth/login", new { email = support.Email, password = Password, rememberMe = false })).IsSuccessStatusCode);
    }

    [SkippableFact]
    public async Task Own_two_step_passkey_and_password_endpoints_refuse_it()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        // A signed-in person made the support account (it has no sign-in of its own until a visit exists).
        var visitor = await UserAsync(fx, org.Admin, "Technician", name: "Visitor");
        await DbAsync(fx, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == visitor.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsSupportAccount, true)));

        foreach (var (path, body) in new (string, object?)[]
        {
            ("/api/auth/me/two-step/authenticator/start", new { }),
            ("/api/auth/me/two-step/recovery-codes", new { code = "123456" }),
            ("/api/auth/me/two-step/off", new { password = Password, code = "123456" }),
            ("/api/auth/me/passkeys/options", null),
            ("/api/auth/change-password", new { currentPassword = Password, newPassword = "Passw0rd!new" }),
        })
        {
            var r = await visitor.Client.PostAsJsonAsync(path, body);
            Assert.True(r.StatusCode == HttpStatusCode.Forbidden, $"{path}: {(int)r.StatusCode}");
            Assert.Equal("Not available in a CWorks support visit.", JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("title").GetString());
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.Client.GetAsync("/api/auth/me/two-step")).StatusCode);
    }

    [SkippableFact]
    public async Task Activity_log_still_names_it_once()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var support = await SupportOf(org);
        var people = await Ok(await org.Admin.GetAsync("/api/activity/people"));
        var named = people.GetRawText();
        Assert.Equal(1, named.Split(SupportAccounts.FullName).Length - 1);
        Assert.Contains(support.Id.ToString(), named, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The copy of the organization's data leaves the support account and its visits out.</summary>
    public class Exported(OrganizationExportFixture fx) : IClassFixture<OrganizationExportFixture>
    {
        [SkippableFact]
        public async Task Left_out_of_the_export()
        {
            Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
            var org = await OrgAsync(fx);
            var support = await DbAsync(fx, db => SupportAccounts.EnsureAsync(db, org.Tenant, default));
            await DbAsync(fx, async db =>
            {
                db.Set<SupportVisit>().Add(new SupportVisit { TenantId = org.Tenant, OperatorId = Guid.NewGuid(), OperatorName = "Mona", OperatorSessionId = Guid.NewGuid(), StartedAt = DateTimeOffset.UtcNow });
                return await db.SaveChangesAsync();
            });
            var id = Id(await Ok(await org.Admin.PostAsync("/api/organization-exports", null)));
            var until = DateTime.UtcNow.AddMinutes(1);
            ExportStatus status;
            while ((status = await DbAsync(fx, db => db.OrganizationExports.IgnoreQueryFilters().AsNoTracking().Where(x => x.Id == id).Select(x => x.Status).FirstAsync())) is ExportStatus.Queued or ExportStatus.Running)
            {
                Assert.True(DateTime.UtcNow < until, "the export is still running");
                await Task.Delay(100);
            }
            Assert.Equal(ExportStatus.Ready, status);
            var r = await org.Admin.GetAsync($"/api/organization-exports/{id}/download");
            using var zip = new ZipArchive(new MemoryStream(await r.Content.ReadAsByteArrayAsync()), ZipArchiveMode.Read);
            var names = zip.Entries.Select(e => e.FullName).ToList();
            Assert.DoesNotContain("data/SupportVisit.json", names);
            using var users = new StreamReader(zip.GetEntry("data/AppUser.json")!.Open());
            var text = await users.ReadToEndAsync();
            Assert.Contains(org.AdminEmail, text);
            Assert.DoesNotContain(support.Id.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(SupportAccounts.FullName, text);
        }
    }

    /// <summary>Confirming a new organization's e-mail signs in its owner, never the support account.</summary>
    public class SignUp(ConfirmFixture fx) : IClassFixture<ConfirmFixture>
    {
        [SkippableFact]
        public async Task Sign_up_owner_is_a_person()
        {
            Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
            var c = fx.Client();
            var email = Addr("owner");
            await Ok(await c.PostAsJsonAsync("/api/auth/register", new { organizationName = "Confirm Co", fullName = "Owner", email, password = "Passw0rd!x" }));
            var (tenantId, ownerId) = await DbAsync(fx, async db =>
            {
                var o = await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Email == email);
                return (o.TenantId, o.Id);
            });
            // The support account first in line: the lowest id there can be, where the owner pick would take it.
            await DbAsync(fx, async db =>
            {
                var s = TenantProvisioning.NewUser(tenantId, SupportAccounts.FullName, "support-low@support.invalid");
                s.Id = new Guid("00000000-0000-0000-0000-000000000001");
                s.IsSupportAccount = true;
                db.Users.Add(s);
                return await db.SaveChangesAsync();
            });
            var row = (await RowsAsync(fx, email)).OrderBy(r => r.CreatedAt).Last();
            var token = System.Text.RegularExpressions.Regex.Match(WithToken(fx, row), @"/confirm-email\?token=([A-Za-z0-9_\-]+)").Groups[1].Value;
            await Ok(await c.PostAsJsonAsync("/api/auth/confirm-email", new { token }));
            var me = await Ok(await c.GetAsync("/api/auth/me"));
            Assert.Equal(ownerId, me.GetProperty("user").GetProperty("id").GetGuid());
        }
    }
}
