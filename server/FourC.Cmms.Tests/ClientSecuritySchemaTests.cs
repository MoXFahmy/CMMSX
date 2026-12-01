using System.Text.Json;
using System.Text.Json.Serialization;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>The 0.30.0 columns and tables (client security controls): defaults that change nothing, and the schema itself.</summary>
public class ClientSecuritySchemaTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static void AssertDefaults(TenantSettings s)
    {
        Assert.Equal(TwoStepGroups.None, s.Security.RequireTwoStepFor);
        Assert.Empty(s.Security.AllowedNetworks);
        Assert.False(s.Security.NetworksCoverApiKeys);
        Assert.Null(s.Security.IdleMinutes);
        Assert.Null(s.Security.MaxSessionHours);
        Assert.False(s.Security.SignInAlerts);
        Assert.Null(s.Security.AccessReviewReminderSentFor);
        Assert.False(s.MonthlyExport);
    }

    [Fact]
    public void New_settings_default_to_todays_behaviour() => AssertDefaults(new TenantSettings());

    [Fact]
    public void Old_settings_json_reads_with_new_defaults()
    {
        var s = JsonSerializer.Deserialize<TenantSettings>("""{"currency":"EUR","security":{"passwordMinLength":10,"passwordExpiryDays":90,"passwordHistory":3,"oneSessionPerUser":true,"activityRetentionMonths":24}}""", Json)!;
        Assert.Equal(10, s.Security.PasswordMinLength);
        AssertDefaults(s);
    }

    [Fact]
    public void Model_from_plain_options_has_no_pending_changes()
    {
        using var db = new FourC.Cmms.Core.Data.CmmsDbContext(new DbContextOptionsBuilder<FourC.Cmms.Core.Data.CmmsDbContext>().UseSqlServer("Server=none;Database=none").Options,
            new FourC.Cmms.Core.Common.FixedTenantContext(null));
        Assert.NotNull(db.Model.FindEntityType(typeof(Microsoft.AspNetCore.Identity.IdentityUserPasskey<Guid>)));
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [SkippableFact]
    public async Task Schema_has_the_new_tables()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var now = DateTimeOffset.UtcNow;
        var deviceId = Guid.NewGuid();
        var reviewId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        await DbAsync(fx, async db =>
        {
            db.KnownDevices.Add(new KnownDevice { Id = deviceId, TenantId = org.Tenant, UserId = org.AdminId, DeviceKeyHash = new string('a', 64), DeviceName = "Chrome on Mac", FirstSeenAt = now, LastSeenAt = now, LastCountry = "EG" });
            db.AccessReviews.Add(new AccessReview { Id = reviewId, TenantId = org.Tenant, StartedAt = now, StartedById = org.AdminId, StartedByName = "Admin", Rows = "[]", PeopleCount = 1, VerificationCode = "AAAA-BBBB-CCCC-DDDD" });
            db.Users.Add(new AppUser { Id = userId, TenantId = org.Tenant, FullName = "Two Codes", UserName = Addr("u"), Email = Addr("u"), RecoveryCodeHashes = ["h1", "h2"], MustChangePassword = true });
            await db.SaveChangesAsync();
            return 0;
        });
        await DbAsync(fx, async db =>
        {
            Assert.Equal("EG", (await db.KnownDevices.IgnoreQueryFilters().SingleAsync(d => d.Id == deviceId)).LastCountry);
            var review = await db.AccessReviews.IgnoreQueryFilters().SingleAsync(r => r.Id == reviewId);
            Assert.Equal("AAAA-BBBB-CCCC-DDDD", review.VerificationCode);
            Assert.Null(review.SignedOffAt);
            var user = await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == userId);
            Assert.Equal(["h1", "h2"], user.RecoveryCodeHashes);
            Assert.True(user.MustChangePassword);
            Assert.Null(user.ProtectedTotpSecret);
            var tables = await db.Database.SqlQueryRaw<string>("SELECT TABLE_NAME AS [Value] FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = 'AspNetUserPasskeys'").ToListAsync();
            Assert.Single(tables);
            return 0;
        });
    }
}
