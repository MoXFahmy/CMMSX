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

    /// <summary>
    /// Records of each top-level kind gone from 4CSQL, none of them still used by a record that stays (R10): asset A120 goes with the work
    /// orders and the request that name it (W0120, W0240, R0120), and no parent link or transfer names it.
    /// </summary>
    private const string Deletions =
        "DELETE FROM assets WHERE AssetNumber = N'A120'; DELETE FROM sibling WHERE AssetNo = N'A120' OR Sibling = N'A120';" +
        "DELETE FROM assetstransfer WHERE AssetNo = N'A120'; DELETE FROM workorders WHERE WorkorderNo IN (N'W0120', N'W0240', N'W0300');" +
        "DELETE FROM worequest WHERE RequestNo IN (N'R0120', N'R0150'); DELETE FROM employees WHERE EmployeeNO = N'E6'; DELETE FROM location WHERE LocationNo = N'L6';";

    private static readonly string[] Gone = ["asset:A120", "wo:W0120", "wo:W0240", "wo:W0300", "wr:R0120", "wr:R0150", "employee:E6", "loc:L6"];
    private static readonly Dictionary<string, int> GoneKinds = new() { ["Asset"] = 1, ["Work order"] = 3, ["Work request"] = 2, ["Employee"] = 1, ["Location"] = 1 };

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
            foreach (var (kind, n) in GoneKinds) Assert.Equal(n, Removed(report, kind));
            Assert.All(report.Counts.Where(c => !GoneKinds.ContainsKey(c.Key)), c => Assert.Equal(0, c.Value.Removed));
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
            // Every request, and 31 of the 300 work orders (W0170-W0200: nothing that stays uses them; the requests raised into them go too).
            await LegacyKit.ExecAsync(source, "DELETE FROM worequest; DELETE FROM workorders WHERE WorkorderNo BETWEEN N'W0170' AND N'W0200';");

            var held = await LegacyKit.ImportAsync(source, options, tenantId, Sync);
            Assert.Contains(new LegacyHeld("Work request", 150, "empty"), held.Held);
            Assert.Contains(new LegacyHeld("Work order", 31, "tooMany"), held.Held);
            Assert.Equal(0, Removed(held, "Work request"));
            Assert.Equal(0, Removed(held, "Work order"));
            var live = await RefsAsync(options, tenantId);
            Assert.Equal((150, 300), (Count(live, "wr:"), Count(live, "wo:")));

            // Applied once, for this sync: both go.
            var applied = await LegacyKit.ImportAsync(source, options, tenantId, SyncApplying);
            Assert.Empty(applied.Held);
            Assert.Equal((150, 31), (Removed(applied, "Work request"), Removed(applied, "Work order")));
            live = await RefsAsync(options, tenantId);
            Assert.Equal((0, 269), (Count(live, "wr:"), Count(live, "wo:")));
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
            // A119 has no parent link and no transfer; its row is kept aside to be put back. The work orders and the request that name it go (R10).
            await LegacyKit.ExecAsync(source, "SELECT * INTO kept_asset FROM assets WHERE AssetNumber = N'A119'; DELETE FROM assets WHERE AssetNumber = N'A119';" +
                "DELETE FROM workorders WHERE WorkorderNo IN (N'W0119', N'W0239'); DELETE FROM worequest WHERE RequestNo = N'R0119';");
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
    public async Task In_use_parents_are_kept()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        using var scope = fx.Factory!.Services.CreateScope();
        var options = Options(scope);
        var tenantId = await LegacyKit.TenantAsync(options);
        var source = await Synthetic4Csql.CreateAsync(Sql);
        try
        {
            await LegacyKit.ImportAsync(source, options, tenantId);
            // Gone from 4CSQL but still used by what stays: employee E1 (labour on W0001), asset A110 (work orders W0110 and W0230), site S1.
            // R0151 has no site code: it goes to a site this sync saw (S2), not to S1.
            await LegacyKit.ExecAsync(source, "DELETE FROM employees WHERE EmployeeNO = N'E1'; DELETE FROM assets WHERE AssetNumber = N'A110'; DELETE FROM site WHERE SiteCode = N'S1';" +
                "INSERT INTO worequest VALUES (N'R0151', NULL, 1, '2024-06-01', N'No site given', '2024-06-04', 1, 2, NULL, NULL, NULL, NULL, NULL, N'Operator 151', N'1234');");

            foreach (var o in new[] { Sync, SyncApplying }) // in use is no guard hold: applying removals keeps them too
            {
                var report = await LegacyKit.ImportAsync(source, options, tenantId, o);

                Assert.Superset(new HashSet<LegacyHeld> { new("Employee", 1, "inUse"), new("Asset", 1, "inUse"), new("Site", 1, "inUse") }, report.Held.ToHashSet());
                Assert.Equal((0, 0, 0), (Removed(report, "Employee"), Removed(report, "Asset"), Removed(report, "Site")));
                await using var db = new CmmsDbContext(options, new FixedTenantContext(tenantId));
                var e1 = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.TenantId == tenantId && e.LegacyRef == "employee:E1");
                var a110 = await db.Assets.IgnoreQueryFilters().SingleAsync(a => a.TenantId == tenantId && a.LegacyRef == "asset:A110");
                var sites = await db.Sites.IgnoreQueryFilters().Where(s => s.TenantId == tenantId && s.LegacyRef != null).ToDictionaryAsync(s => s.LegacyRef!, s => s);
                Assert.Equal((false, true, false, false), (e1.IsDeleted, e1.IsActive, a110.IsDeleted, sites["site:S1"].IsDeleted));
                // The work orders still show that asset and that employee's labour.
                var w0110 = await db.WorkOrders.IgnoreQueryFilters().SingleAsync(w => w.TenantId == tenantId && w.Number == "W0110");
                Assert.Equal(a110.Id, w0110.AssetId);
                var w0001 = await db.WorkOrders.IgnoreQueryFilters().SingleAsync(w => w.TenantId == tenantId && w.Number == "W0001");
                Assert.Contains(e1.Id, await db.WorkOrderLabor.IgnoreQueryFilters().Where(l => l.WorkOrderId == w0001.Id).Select(l => l.EmployeeId).ToListAsync());
                // No live record points to a removed employee or asset.
                var goneEmployees = db.Employees.IgnoreQueryFilters().Where(e => e.TenantId == tenantId && e.IsDeleted).Select(e => e.Id);
                var goneAssets = db.Assets.IgnoreQueryFilters().Where(a => a.TenantId == tenantId && a.IsDeleted).Select(a => a.Id);
                var live = db.WorkOrders.IgnoreQueryFilters().Where(w => w.TenantId == tenantId && !w.IsDeleted).Select(w => w.Id);
                Assert.False(await db.WorkOrderLabor.IgnoreQueryFilters().AnyAsync(l => l.TenantId == tenantId && live.Contains(l.WorkOrderId) && goneEmployees.Contains(l.EmployeeId)));
                Assert.False(await db.WorkOrderAssignees.IgnoreQueryFilters().AnyAsync(x => live.Contains(x.WorkOrderId) && goneEmployees.Contains(x.EmployeeId)));
                Assert.False(await db.WorkOrders.IgnoreQueryFilters().AnyAsync(w => w.TenantId == tenantId && !w.IsDeleted && w.AssetId != null && goneAssets.Contains(w.AssetId.Value)));
                Assert.False(await db.WorkRequests.IgnoreQueryFilters().AnyAsync(r => r.TenantId == tenantId && !r.IsDeleted && r.AssetId != null && goneAssets.Contains(r.AssetId.Value)));
                // The request with no site code is on S2.
                var r0151 = await db.WorkRequests.IgnoreQueryFilters().SingleAsync(r => r.TenantId == tenantId && r.Number == "R0151");
                Assert.Equal(sites["site:S2"].Id, r0151.SiteId);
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
