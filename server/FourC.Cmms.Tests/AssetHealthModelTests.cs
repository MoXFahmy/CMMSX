using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Locations;
using FourC.Cmms.Core.Tenancy;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.37.0 Task 1: the model, the settings and the category's expected life.</summary>
public class AssetHealthModelTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private static object Cat(string code, decimal? life) => new { code, name = $"Category {code}", isActive = true, expectedLifeYears = life };

    [SkippableFact]
    public async Task Category_expected_life_round_trips()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var id = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/asset-categories", Cat("PUMP", 12.5m))));
        decimal? Life(JsonElement list) => list.EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == id).GetProperty("expectedLifeYears") is { ValueKind: JsonValueKind.Number } n ? n.GetDecimal() : null;
        Assert.Equal(12.5m, Life(await Ok(await o.Admin.GetAsync("/api/asset-categories"))));

        await Ok(await o.Admin.PutAsJsonAsync($"/api/asset-categories/{id}", Cat("PUMP", 20m)));
        Assert.Equal(20m, Life(await Ok(await o.Admin.GetAsync("/api/asset-categories"))));
        await Ok(await o.Admin.PutAsJsonAsync($"/api/asset-categories/{id}", Cat("PUMP", 12.5m)));
        Assert.Equal(12.5m, Life(await Ok(await o.Admin.GetAsync("/api/asset-categories"))));
        await Ok(await o.Admin.PutAsJsonAsync($"/api/asset-categories/{id}", Cat("PUMP", null)));
        Assert.Null(Life(await Ok(await o.Admin.GetAsync("/api/asset-categories"))));
    }

    [SkippableTheory]
    [InlineData(0.4)]
    [InlineData(101)]
    public async Task Category_expected_life_out_of_range_is_refused(double life)
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var body = await Bad(await o.Admin.PostAsJsonAsync("/api/asset-categories", Cat("BAD", (decimal)life)));
        Assert.Contains("expectedLifeYears", body);
        Assert.Contains("Enter between 0.5 and 100 years.", body);

        var id = Id(await Ok(await o.Admin.PostAsJsonAsync("/api/asset-categories", Cat("OK", 10m))));
        var put = await Bad(await o.Admin.PutAsJsonAsync($"/api/asset-categories/{id}", Cat("OK", (decimal)life)));
        Assert.Contains("Enter between 0.5 and 100 years.", put);
    }

    [SkippableFact]
    public async Task New_orgs_have_default_health_settings()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var o = await OrgAsync(fx, emailOn: false);
        var settings = JsonSerializer.Deserialize<TenantSettings>((await Ok(await o.Admin.GetAsync("/api/settings"))).GetProperty("settings").GetRawText(), Json)!;
        Assert.Equal([3, 2, 3, 2, 1, 2, 1, 1], settings.Health.Weights);
        Assert.Equal(25, settings.Health.Matrix.Count);
        Assert.Equal(30, settings.Health.MrrFlagPercent);
    }

    [Fact]
    public void Settings_stored_before_health_deserialize_to_the_defaults()
    {
        var old = JsonSerializer.Deserialize<TenantSettings>("""{"defaultLanguage":"ar"}""", Json)!;
        Assert.Equal([3, 2, 3, 2, 1, 2, 1, 1], old.Health.Weights);
        Assert.Equal(25, old.Health.Matrix.Count);
        Assert.Equal(30, old.Health.MrrFlagPercent);
    }

    [Fact]
    public void The_default_matrix_levels_follow_the_product()
    {
        var m = CriticalityMatrix.BuildDefault();
        Assert.Equal(25, m.Count);
        for (var l = 1; l <= 5; l++)
            for (var c = 1; c <= 5; c++)
            {
                var p = c * l;
                var want = p <= 4 ? Criticality.Low : p <= 9 ? Criticality.Medium : p <= 14 ? Criticality.High : Criticality.Critical;
                Assert.Equal(want, m[(l - 1) * 5 + (c - 1)]);
            }
    }
}
