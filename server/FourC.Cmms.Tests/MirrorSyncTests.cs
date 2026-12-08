using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Migration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// Mirror mode (0.45.0 shadow sync): a sync removes what 4CSQL no longer has, in its last stage, behind the removal guard. Each test imports
/// the synthetic 4CSQL database, changes it, and syncs.
/// </summary>
public class MirrorSyncTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static string Sql => Environment.GetEnvironmentVariable("CMMS_TEST_SQL")!;
    private static readonly LegacyImportOptions Sync = new("Sync", Mirror: true);
    private static readonly LegacyImportOptions SyncApplying = new("Sync", Mirror: true, ApplyRemovals: true);

    private static DbContextOptions<CmmsDbContext> Options(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>();

    /// <summary>An employee on no work order and a location with no assets (the synthetic database has neither).</summary>
    private const string Spares =
        "INSERT INTO employees VALUES (N'E6', N'Spare Hand', N'Technician', NULL, NULL, NULL, 40, NULL, 1, N'S1', 1, 0);" +
        "INSERT INTO location VALUES (N'L6', N'Spare room', NULL, N'D1', NULL, N'S1');";

    /// <summary>One record of each top-level kind gone from 4CSQL.</summary>
    private const string Deletions =
        "DELETE FROM assets WHERE AssetNumber = N'A120'; DELETE FROM sibling WHERE AssetNo = N'A120' OR Sibling = N'A120';" +
        "DELETE FROM assetstransfer WHERE AssetNo = N'A120'; DELETE FROM workorders WHERE WorkorderNo = N'W0300';" +
        "DELETE FROM worequest WHERE RequestNo = N'R0150'; DELETE FROM employees WHERE EmployeeNO = N'E6'; DELETE FROM location WHERE LocationNo = N'L6';";

    private static readonly string[] Gone = ["asset:A120", "wo:W0300", "wr:R0150", "employee:E6", "loc:L6"];
    private static readonly string[] GoneKinds = ["Asset", "Work order", "Work request", "Employee", "Location"];

    private static int Removed(LegacyReport report, string kind) => report.Counts.GetValueOrDefault(kind)?.Removed ?? 0;

    /// <summary>The organization's 4CSQL refs of the kinds mirror mode removes: the live ones, or with <paramref name="deleted"/> the removed ones.</summary>
    private static async Task<SortedSet<string>> RefsAsync(DbContextOptions<CmmsDbContext> options, Guid tenantId, bool deleted = false)
    {
        await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
        var refs = new SortedSet<string>(StringComparer.Ordinal);
        async Task Add<T>(IQueryable<T> rows) where T : TenantEntity =>
            refs.UnionWith(await rows.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && x.LegacyRef != null && x.IsDeleted == deleted).Select(x => x.LegacyRef!).ToListAsync());
        await Add(db.Sites); await Add(db.Locations); await Add(db.AssetCategories); await Add(db.Assets); await Add(db.Trades);
        await Add(db.FailureCodes); await Add(db.Employees); await Add(db.WorkRequests); await Add(db.WorkOrders);
        if (!deleted) refs.UnionWith(await db.AssetTransfers.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && x.LegacyRef != null).Select(x => x.LegacyRef!).ToListAsync());
        return refs;
    }

    private static int Count(SortedSet<string> refs, string prefix) => refs.Count(r => r.StartsWith(prefix, StringComparison.Ordinal));

    [SkippableFact]
    public async Task Deleted_in_4CSQL_is_removed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await LegacyKit.ExecAsync(source, Spares);
            await LegacyKit.ImportAsync(source, options, tenantId);
            var before = await RefsAsync(options, tenantId);
            Assert.Superset(new SortedSet<string>(Gone), before);

            await LegacyKit.ExecAsync(source, Deletions);
            var report = await LegacyKit.ImportAsync(source, options, tenantId, Sync);

            Assert.True(report.Mirror);
            Assert.Empty(report.Held);
            // Each is soft-deleted, and counted as removed under its kind; no other kind lost anything.
            Assert.Superset(new SortedSet<string>(Gone), await RefsAsync(options, tenantId, deleted: true));
            foreach (var kind in GoneKinds) Assert.Equal(1, Removed(report, kind));
            Assert.All(report.Counts.Where(c => !GoneKinds.Contains(c.Key)), c => Assert.Equal(0, c.Value.Removed));
            // Every other record is still there.
            Assert.Equal(before.Except(Gone), await RefsAsync(options, tenantId));
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    [SkippableFact]
    public async Task The_guard_holds_and_apply_removals_lets_through()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await LegacyKit.ImportAsync(source, options, tenantId);
            // Every request, and 30 of the 120 assets (A091-A120, with their parent links and transfers: they have none).
            await LegacyKit.ExecAsync(source, "DELETE FROM worequest; DELETE FROM assets WHERE AssetNumber >= N'A091';" +
                "DELETE FROM sibling WHERE AssetNo >= N'A091' OR Sibling >= N'A091'; DELETE FROM assetstransfer WHERE AssetNo >= N'A091';");

            var held = await LegacyKit.ImportAsync(source, options, tenantId, Sync);
            Assert.Contains(new LegacyHeld("Work request", 150, "empty"), held.Held);
            Assert.Contains(new LegacyHeld("Asset", 30, "tooMany"), held.Held);
            Assert.Equal(0, Removed(held, "Work request"));
            Assert.Equal(0, Removed(held, "Asset"));
            var live = await RefsAsync(options, tenantId);
            Assert.Equal((150, 120), (Count(live, "wr:"), Count(live, "asset:")));

            // Applied once, for this sync: both go.
            var applied = await LegacyKit.ImportAsync(source, options, tenantId, SyncApplying);
            Assert.Empty(applied.Held);
            Assert.Equal((150, 30), (Removed(applied, "Work request"), Removed(applied, "Asset")));
            live = await RefsAsync(options, tenantId);
            Assert.Equal((0, 90), (Count(live, "wr:"), Count(live, "asset:")));
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    [SkippableFact]
    public async Task A_skipped_table_removes_nothing_even_with_apply_removals()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await LegacyKit.ImportAsync(source, options, tenantId);
            await LegacyKit.ExecAsync(source, "DROP TABLE worequest;");

            foreach (var o in new[] { Sync, SyncApplying })
            {
                var report = await LegacyKit.ImportAsync(source, options, tenantId, o);
                Assert.Contains(new LegacyHeld("Work request", 150, "skipped"), report.Held);
                Assert.Equal(0, Removed(report, "Work request"));
                Assert.Contains(report.Warnings, w => w.StartsWith("Legacy query skipped", StringComparison.Ordinal));
                Assert.Equal(150, Count(await RefsAsync(options, tenantId), "wr:"));
            }
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    [SkippableFact]
    public async Task What_did_not_come_from_4CSQL_is_never_touched()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await LegacyKit.ImportAsync(source, options, tenantId);
            // Made in CMX: a person with two roles and site access, their invitation, an asset, and the person linked to employee E1.
            var userId = Guid.CreateVersion7();
            Guid linkId, assetId;
            await using (var db = new CmmsDbContext(options, new FixedTenantContext(tenantId)))
            {
                var site = await db.Sites.SingleAsync(s => s.LegacyRef == "site:S1");
                var email = Addr("mirror");
                var roles = new[] { new Role { Name = "Mirror planner" }, new Role { Name = "Mirror storekeeper" } };
                db.Roles.AddRange(roles);
                db.Users.Add(new AppUser
                {
                    Id = userId, TenantId = tenantId, FullName = "Made In CMX", UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email,
                    NormalizedEmail = email.ToUpperInvariant(), SecurityStamp = Guid.NewGuid().ToString("N"), SiteIds = [site.Id], InvitedAt = DateTimeOffset.UtcNow,
                });
                foreach (var r in roles) db.UserRoles.Add(new UserRole { UserId = userId, RoleId = r.Id });
                var link = new PasswordLink { UserId = userId, Purpose = PasswordLinkPurpose.Invite, TokenHash = new string('b', 64), CreatedAt = DateTimeOffset.UtcNow,
                    ExpiresAt = DateTimeOffset.UtcNow.AddDays(7) };
                db.PasswordLinks.Add(link);
                var asset = new Asset { AssetNumber = "CMX-ONLY", Name = "Made in CMX", SiteId = site.Id };
                db.Assets.Add(asset);
                (await db.Employees.SingleAsync(e => e.Code == "E1")).UserId = userId;
                await db.SaveChangesAsync();
                (linkId, assetId) = (link.Id, asset.Id);
            }
            async Task<object> PersonAsync()
            {
                await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
                var u = await db.Users.AsNoTracking().SingleAsync(x => x.Id == userId);
                var roleIds = await db.UserRoles.Where(r => r.UserId == userId).Select(r => r.RoleId).OrderBy(r => r).ToListAsync();
                var l = await db.PasswordLinks.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == linkId);
                return (u.FullName, u.Email, u.IsActive, u.InvitedAt, string.Join(",", u.SiteIds), string.Join(",", roleIds), l.Purpose, l.ExpiresAt, l.UsedAt);
            }
            var person = await PersonAsync();
            await LegacyKit.ExecAsync(source, "UPDATE employees SET FirstName = N'Ahmed Ali Hassan' WHERE EmployeeNO = N'E1';");

            var report = await LegacyKit.ImportAsync(source, options, tenantId, Sync);

            Assert.Empty(report.Held);
            Assert.All(report.Counts, c => Assert.Equal(0, c.Value.Removed));
            Assert.Equal(person, await PersonAsync());
            await using (var db = new CmmsDbContext(options, new FixedTenantContext(tenantId)))
            {
                var asset = await db.Assets.IgnoreQueryFilters().SingleAsync(a => a.Id == assetId);
                Assert.False(asset.IsDeleted);
                Assert.Null(asset.LegacyRef);
                var e1 = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.TenantId == tenantId && e.Code == "E1");
                Assert.Equal(("Ahmed Ali Hassan", userId, false), (e1.FullName, e1.UserId, e1.IsDeleted));
            }
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    [SkippableFact]
    public async Task A_code_deleted_and_created_again_comes_back()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await LegacyKit.ImportAsync(source, options, tenantId);
            // A119 has no parent link and no transfer; its row is kept aside to be put back.
            await LegacyKit.ExecAsync(source, "SELECT * INTO kept_asset FROM assets WHERE AssetNumber = N'A119'; DELETE FROM assets WHERE AssetNumber = N'A119';");
            var removed = await LegacyKit.ImportAsync(source, options, tenantId, Sync);
            Assert.Equal(1, Removed(removed, "Asset"));
            Guid oldId;
            await using (var db = new CmmsDbContext(options, new FixedTenantContext(tenantId)))
                oldId = (await db.Assets.IgnoreQueryFilters().SingleAsync(a => a.TenantId == tenantId && a.AssetNumber == "A119" && a.IsDeleted)).Id;

            await LegacyKit.ExecAsync(source, "INSERT INTO assets SELECT * FROM kept_asset; DROP TABLE kept_asset;");
            var back = await LegacyKit.ImportAsync(source, options, tenantId, Sync);

            Assert.Equal(1, back.Counts["Asset"].Created);
            Assert.Equal(0, Removed(back, "Asset"));
            await using (var db = new CmmsDbContext(options, new FixedTenantContext(tenantId)))
            {
                var both = await db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == tenantId && a.AssetNumber == "A119").ToListAsync();
                var live = Assert.Single(both, a => !a.IsDeleted);
                Assert.Equal("asset:A119", live.LegacyRef);
                Assert.NotEqual(oldId, live.Id);
                Assert.True(both.Single(a => a.Id == oldId).IsDeleted);
                Assert.Equal(120, await db.Assets.IgnoreQueryFilters().CountAsync(a => a.TenantId == tenantId && !a.IsDeleted && a.LegacyRef != null));
            }
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    [SkippableFact]
    public async Task A_row_the_importer_skips_is_not_removed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await LegacyKit.ImportAsync(source, options, tenantId);
            Assert.Superset(new SortedSet<string> { "transfer:2", "trade:2" }, await RefsAsync(options, tenantId));
            // Transfer 2 now belongs to an asset 4CSQL doesn't have: the importer skips it with a warning, but its row was read.
            // Trade 2 lost its name: the 4CSQL read keeps the row, and the importer skips it after counting it as seen.
            await LegacyKit.ExecAsync(source, "UPDATE assetstransfer SET AssetNo = N'A999' WHERE TransferId = 2; UPDATE worktrade SET WorkTrade = NULL WHERE WorkTradeID = 2;");

            var report = await LegacyKit.ImportAsync(source, options, tenantId, Sync);

            Assert.Contains("1 transfer(s) belong to assets that no longer exist in 4CSQL; skipped.", report.Warnings);
            Assert.Equal((0, 0), (Removed(report, "Transfer"), Removed(report, "Trade")));
            Assert.Superset(new SortedSet<string> { "transfer:2", "trade:2" }, await RefsAsync(options, tenantId));
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    [SkippableFact]
    public async Task Synthetic_refs_stay()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            // With no sites in 4CSQL, the import makes site LEGACY for what has none.
            await LegacyKit.ExecAsync(source, "DELETE FROM site;");
            await LegacyKit.ImportAsync(source, options, tenantId);
            Assert.Contains("site:LEGACY", await RefsAsync(options, tenantId));

            // 4CSQL has its sites again: no 4CSQL row makes LEGACY any more, and it stays.
            await LegacyKit.ExecAsync(source, "INSERT INTO site VALUES (N'S1', N'Main plant'), (N'S2', N'North plant');");
            var report = await LegacyKit.ImportAsync(source, options, tenantId, Sync);

            Assert.Empty(report.Held);
            Assert.Equal(0, Removed(report, "Site"));
            var live = await RefsAsync(options, tenantId);
            Assert.Superset(new SortedSet<string> { "site:LEGACY", "site:S1", "site:S2" }, live);
            // The nameplate field (asset A001's "15 kW") is never removed either.
            await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
            Assert.True(await db.CustomFields.IgnoreQueryFilters().AnyAsync(f => f.TenantId == tenantId && f.LegacyRef == "nameplate:1" && !f.IsDeleted));
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }

    [SkippableFact]
    public async Task A_normal_import_removes_nothing()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await LegacyKit.ExecAsync(source, Spares);
            await LegacyKit.ImportAsync(source, options, tenantId);
            var before = await RefsAsync(options, tenantId);
            await LegacyKit.ExecAsync(source, Deletions);

            var report = await LegacyKit.ImportAsync(source, options, tenantId);

            Assert.False(report.Mirror);
            Assert.Empty(report.Held);
            Assert.All(report.Counts, c => Assert.Equal(0, c.Value.Removed));
            Assert.Equal(before, await RefsAsync(options, tenantId));
        }
        finally
        {
            await Synthetic4Csql.DropAsync(source);
        }
    }
}
