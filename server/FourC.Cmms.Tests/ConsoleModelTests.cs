using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Platform;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.29.4: the plan, subscription and console tables.</summary>
public class ConsoleModelTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    [SkippableFact]
    public async Task Existing_organizations_start_paid_unlimited_and_active()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var t = await DbAsync(fx, db => db.Tenants.AsNoTracking().FirstAsync(x => x.Id == org.Tenant));
        Assert.Equal(PlanKind.Paid, t.Kind);
        Assert.Null(t.OfficeUserLimit);
        Assert.Null(t.TechnicianLimit);
        Assert.Null(t.StartsOn);
        Assert.Null(t.EndsOn);
        Assert.Equal(SubscriptionState.Active, t.State);
        Assert.True(t.IsActive);
        Assert.False(t.SuspendedManually);
        Assert.True(t.State < SubscriptionState.ReadOnly);
    }

    [SkippableFact]
    public async Task Console_records_have_no_organization_id()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        Type[] platform = [typeof(Operator), typeof(OperatorSession), typeof(OperatorLogEntry), typeof(ClientDeletion)];
        foreach (var type in platform) Assert.Null(type.GetProperty("TenantId"));
        Assert.False(typeof(ITenantOwned).IsAssignableFrom(typeof(Operator)));
        await DbAsync(fx, db =>
        {
            foreach (var type in platform)
            {
                var et = db.Model.FindEntityType(type)!;
                Assert.Null(et.FindProperty("TenantId"));
                Assert.Empty(et.GetForeignKeys());
                Assert.DoesNotContain(db.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()), fk => fk.PrincipalEntityType == et);
            }
            return Task.FromResult(0);
        });
    }

    [SkippableFact]
    public async Task New_tables_round_trip()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx);
        var now = DateTimeOffset.UtcNow;
        var day = new DateOnly(2027, 3, 1);
        var opId = Guid.CreateVersion7();
        var clientId = Guid.CreateVersion7();
        using var scope = fx.Factory!.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();

        var link = new PasswordLink { UserId = org.AdminId, Purpose = PasswordLinkPurpose.Invite, TokenHash = new string('a', 64), CreatedAt = now, ExpiresAt = now.AddDays(7) };
        var usage = new UsageDay { Day = day, OfficeUsers = 4, Technicians = 12, Requesters = 31, ActivePeople30 = 20, StorageBytes = 5_000_000_000L, WorkOrders30 = 99, AiActionsMonth = 7, AiCostMonth = 1.2345m, Devices = 3 };
        var export = new OrganizationExport { RequestedAt = now, RequestedBy = "Operator", Status = ExportStatus.Ready, StorageKey = "exports/x.zip", Size = 123456789012L, ReadyAt = now, ExpiresAt = now.AddDays(7), Error = "none" };
        await using (var db = new CmmsDbContext(options, new FixedTenantContext(org.Tenant, org.AdminId, "Admin", "Test")))
        {
            db.Add(link); db.Add(usage); db.Add(export);
            var admin = await db.Users.FirstAsync(u => u.Id == org.AdminId);
            admin.InvitedAt = now;
            var tenant = await db.Tenants.FirstAsync(x => x.Id == org.Tenant);
            tenant.Kind = PlanKind.Trial; tenant.OfficeUserLimit = 5; tenant.TechnicianLimit = 15; tenant.StartsOn = day; tenant.EndsOn = day.AddDays(30);
            tenant.PlanNotes = "notes"; tenant.State = SubscriptionState.EndingSoon; tenant.StateChangedAt = now; tenant.SuspendedManually = true; tenant.SuspendedOn = day; tenant.ReminderSent = 14;
            await db.SaveChangesAsync();
        }

        var op = new Operator { Id = opId, Email = "Op@x.test", NormalizedEmail = "OP@X.TEST", FullName = "Op", Role = OperatorRole.Owner, ProtectedTotpSecret = "p", TotpConfirmedAt = now, LastTotpStep = 57_000_000L, RecoveryCodeHashes = ["h1", "h2"], CreatedAt = now };
        var session = new OperatorSession { OperatorId = opId, CreatedAt = now, LastSeenAt = now, ExpiresAt = now.AddHours(8) };
        var deletion = new ClientDeletion { ClientId = clientId, ClientName = "Gone Co", Slug = "gone", ClientCreatedAt = now.AddYears(-1), DeletedAt = now, DeletedBy = "Op", Counts = "{\"assets\":3}", DatabaseCopiesGoneBy = day, LondonFileVersionsGoneBy = day.AddDays(30), FilesNotDeleted = 2 };
        await using (var db = new CmmsDbContext(options, new FixedTenantContext(null, null, "Console", "Console")))
        {
            db.Add(op); db.Add(session); db.Add(deletion);
            OperatorLog.Add(db, "Op", opId, "client.edit", clientId, "Gone Co", new { limit = 5 }, "because");
            await db.SaveChangesAsync();
        }

        await using (var db = new CmmsDbContext(options, new FixedTenantContext(org.Tenant)))
        {
            var l = await db.PasswordLinks.AsNoTracking().SingleAsync(x => x.Id == link.Id);
            Assert.Equal((org.Tenant, org.AdminId, PasswordLinkPurpose.Invite), (l.TenantId, l.UserId, l.Purpose));
            Assert.Equal(new string('a', 64), l.TokenHash); Assert.Null(l.UsedAt);
            var u = await db.UsageDays.AsNoTracking().SingleAsync(x => x.Id == usage.Id);
            Assert.Equal((org.Tenant, day, 4, 12, 31, 20, 5_000_000_000L, 99, 7, 1.2345m, 3), (u.TenantId, u.Day, u.OfficeUsers, u.Technicians, u.Requesters, u.ActivePeople30, u.StorageBytes, u.WorkOrders30, u.AiActionsMonth, u.AiCostMonth, u.Devices));
            var e = await db.OrganizationExports.AsNoTracking().SingleAsync(x => x.Id == export.Id);
            Assert.Equal((org.Tenant, ExportStatus.Ready, 123456789012L, "exports/x.zip"), (e.TenantId, e.Status, e.Size, e.StorageKey));
            Assert.NotNull((await db.Users.AsNoTracking().FirstAsync(x => x.Id == org.AdminId)).InvitedAt);
            var t = await db.Tenants.AsNoTracking().FirstAsync(x => x.Id == org.Tenant);
            Assert.Equal((PlanKind.Trial, 5, 15, day, day.AddDays(30), "notes", SubscriptionState.EndingSoon, true, day, 14), (t.Kind, t.OfficeUserLimit, t.TechnicianLimit, t.StartsOn, t.EndsOn, t.PlanNotes, t.State, t.SuspendedManually, t.SuspendedOn, t.ReminderSent));
            Assert.Equal(1, await db.Tenants.Writable().CountAsync(x => x.Id == org.Tenant));
        }

        await using (var db = new CmmsDbContext(options, new FixedTenantContext(null)))
        {
            var o = await db.Operators.AsNoTracking().SingleAsync(x => x.Id == opId);
            Assert.Equal(("OP@X.TEST", OperatorRole.Owner, 57_000_000L, true), (o.NormalizedEmail, o.Role, o.LastTotpStep, o.IsActive));
            Assert.Equal(["h1", "h2"], o.RecoveryCodeHashes);
            Assert.Equal(0, o.FailedAttempts);
            Assert.NotNull(await db.OperatorSessions.AsNoTracking().SingleAsync(x => x.OperatorId == opId));
            var entry = await db.OperatorLogEntries.AsNoTracking().SingleAsync(x => x.ClientId == clientId);
            Assert.Equal(("client.edit", "Op", "Gone Co", "because"), (entry.Action, entry.OperatorName, entry.ClientName, entry.Reason));
            Assert.Contains("\"limit\":5", entry.Changes);
            var d = await db.ClientDeletions.AsNoTracking().SingleAsync(x => x.ClientId == clientId);
            Assert.Equal(("Gone Co", "gone", 2, "{\"assets\":3}"), (d.ClientName, d.Slug, d.FilesNotDeleted, d.Counts));
            // Two operators can't share an e-mail.
            db.Add(new Operator { Email = "other@x.test", NormalizedEmail = "OP@X.TEST", FullName = "Dup", Role = OperatorRole.Support, CreatedAt = now });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    /// <summary>
    /// 0.46.3 hotfix: the client page and the daily usage job count one organization's work orders by when they were made. Without an
    /// index on (organization, made) the count read the whole table: after MEG's first copy every client page timed out (11 Dec 2026).
    /// IsDeleted rides along so the count never goes back to the table.
    /// </summary>
    [Fact]
    public void Work_orders_are_indexed_by_organization_and_creation_date()
    {
        using var db = new CmmsDbContext(new DbContextOptionsBuilder<CmmsDbContext>().UseSqlServer("Server=none;Database=none").Options, new FixedTenantContext(null));
        var model = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>(db).Model;
        var index = Assert.Single(model.FindEntityType(typeof(FourC.Cmms.Core.Work.WorkOrder))!.GetIndexes(),
            i => i.Properties.Select(p => p.Name).SequenceEqual(["TenantId", "CreatedAt"]));
        Assert.Null(index.GetFilter());
        Assert.Equal(["IsDeleted"], index.GetIncludeProperties() ?? []);
    }
}
