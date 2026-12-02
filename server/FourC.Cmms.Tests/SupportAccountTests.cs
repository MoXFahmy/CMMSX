using FourC.Cmms.Api.Features.Support;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>The hidden per-organization support account and the visit records (0.30.1).</summary>
public class SupportAccountTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    [Fact]
    public void People_leaves_out_the_support_account()
    {
        var person = new AppUser { FullName = "Person" };
        var service = new AppUser { FullName = "Service", IsServiceAccount = true };
        var support = new AppUser { FullName = "CWorks support", IsSupportAccount = true };
        var people = new List<AppUser> { person, service, support }.AsQueryable().People().ToList();
        Assert.Equal([person], people);
    }

    [SkippableFact]
    public async Task Ensure_creates_one_hidden_account()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var first = await DbAsync(fx, db => SupportAccounts.EnsureAsync(db, org.Tenant, default));
        var second = await DbAsync(fx, db => SupportAccounts.EnsureAsync(db, org.Tenant, default));
        Assert.Equal(first.Id, second.Id);
        var row = await DbAsync(fx, db => db.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == first.Id));
        Assert.True(row.IsSupportAccount);
        Assert.Equal("CWorks support", row.FullName);
        Assert.Null(row.PasswordHash);
        Assert.Empty(row.SiteIds);
        Assert.Equal(0, await DbAsync(fx, db => db.UserRoles.CountAsync(r => r.UserId == first.Id)));

        // Two organizations at once: still one row each, even when two calls race.
        var other = await OrgAsync(fx);
        var both = await Task.WhenAll(
            DbAsync(fx, db => SupportAccounts.EnsureAsync(db, other.Tenant, default)),
            DbAsync(fx, db => SupportAccounts.EnsureAsync(db, other.Tenant, default)));
        Assert.Equal(both[0].Id, both[1].Id);
        Assert.Equal(1, await DbAsync(fx, db => db.Users.IgnoreQueryFilters().CountAsync(u => u.TenantId == other.Tenant && u.IsSupportAccount)));
    }

    [SkippableFact]
    public async Task Support_account_has_every_permission()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var account = await DbAsync(fx, db => SupportAccounts.EnsureAsync(db, org.Tenant, default));
        var granted = await fx.Factory!.Services.GetRequiredService<PermissionService>().GetAsync(account.Id);
        Assert.Equal(FourC.Cmms.Core.Identity.Permissions.All.Select(p => p.Code).ToHashSet(), granted);
    }

    [SkippableFact]
    public async Task Schema_has_support_visits()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var visit = new SupportVisit
        {
            TenantId = org.Tenant, OperatorId = Guid.NewGuid(), OperatorName = "Operator", OperatorSessionId = Guid.NewGuid(), StartedAt = DateTimeOffset.UtcNow,
            EndedAt = DateTimeOffset.UtcNow, EndedHow = SupportVisitEnds.Left, Reason = "Help with a report",
        };
        var session = new UserSession { TenantId = org.Tenant, UserId = org.AdminId, DeviceName = "Test", SupportVisitId = visit.Id };
        await DbAsync(fx, async db => { db.SupportVisits.Add(visit); db.UserSessions.Add(session); return await db.SaveChangesAsync(); });
        var back = await DbAsync(fx, db => db.SupportVisits.IgnoreQueryFilters().SingleAsync(v => v.Id == visit.Id));
        Assert.Equal(SupportVisitEnds.Left, back.EndedHow);
        Assert.Equal("Operator", back.OperatorName);
        Assert.Equal(visit.Id, await DbAsync(fx, db => db.UserSessions.IgnoreQueryFilters().Where(s => s.Id == session.Id).Select(s => s.SupportVisitId).SingleAsync()));
    }
}
