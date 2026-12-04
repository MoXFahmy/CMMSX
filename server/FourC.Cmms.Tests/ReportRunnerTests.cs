using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Dashboards;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Dashboards;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FourC.Cmms.Api.Features.ReportEndpoints;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>0.36.0: the report runner gives what the reports endpoint gives, and refuses what the endpoint refuses.</summary>
public class ReportRunnerTests(ApiFixture fx) : IClassFixture<ApiFixture>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly ReportChoices Period = new(null, new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 30), null, null, null, null, null, null, null, null);

    /// <summary>Runs a report for <paramref name="userId"/> the way a job does: on a database context fixed to the organization.</summary>
    private async Task<ReportOutcome> RunAsync(Guid tenant, Guid userId, string key, ReportChoices c)
    {
        using var scope = fx.Factory!.Services.CreateScope();
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(tenant, userId));
        return await new ReportRunner(db, fx.Factory.Services.GetRequiredService<PermissionService>(), scope.ServiceProvider).RunAsync(userId, key, c, CancellationToken.None);
    }

    private static JsonNode? Json(ReportResult r) => JsonSerializer.SerializeToNode(r, Web);
    /// <summary>Equal as JSON (the endpoint and a plain serializer may escape characters like the en dash differently).</summary>
    private static void SameJson(JsonElement endpoint, ReportResult runner) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(endpoint.GetRawText()), Json(runner)), $"The runner's {runner.Key} differs from the endpoint's.");

    [SkippableFact]
    public async Task Runner_matches_the_endpoint_for_every_report()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Leak", siteId = org.Site, locationId = org.Location, priority = "High", type = "Corrective" }));
        var keys = Catalog.Where(d => d.Params.All(p => p.Type != "asset")).Select(d => d.Key).ToList();
        Assert.True(keys.Count >= 24);
        foreach (var key in keys)
        {
            var http = await org.Admin.GetAsync($"/api/reports/{key}?from=2026-01-01&to=2026-06-30");
            Assert.True(http.StatusCode == HttpStatusCode.OK, $"{key}: {http.StatusCode}");
            var ok = Assert.IsType<ReportOutcome.Ok>(await RunAsync(org.Tenant, org.AdminId, key, Period));
            SameJson(await Ok(http), ok.Result);
        }
    }

    [SkippableFact]
    public async Task A_preset_wins_over_dates_at_the_endpoint()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        var http = await Ok(await org.Admin.GetAsync("/api/reports/wo-throughput?preset=last30&from=2020-01-01&to=2020-02-01"));
        var ok = Assert.IsType<ReportOutcome.Ok>(await RunAsync(org.Tenant, org.AdminId, "wo-throughput", Period with { Preset = "last30", From = null, To = null }));
        SameJson(http, ok.Result);
        var dated = Assert.IsType<ReportOutcome.Ok>(await RunAsync(org.Tenant, org.AdminId, "wo-throughput", Period with { From = new DateOnly(2020, 1, 1), To = new DateOnly(2020, 2, 1) }));
        Assert.False(JsonNode.DeepEquals(Json(dated.Result), Json(ok.Result)));
        Assert.Equal(HttpStatusCode.BadRequest, (await org.Admin.GetAsync("/api/reports/wo-throughput?preset=nonsense")).StatusCode);
    }

    [SkippableFact]
    public async Task Runner_refuses_a_report_without_its_permission()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Ok(await org.Admin.PostAsJsonAsync("/api/roles", new { name = "Report reader", description = "", permissions = new[] { "reports.view", "assets.view" } }));
        var reader = await UserAsync(fx, org.Admin, "Report reader");
        Assert.IsType<ReportOutcome.Forbidden>(await RunAsync(org.Tenant, reader.Id, "stock-valuation", Period));
        Assert.IsType<ReportOutcome.Ok>(await RunAsync(org.Tenant, reader.Id, "assets-by-category", Period));
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.Client.GetAsync("/api/reports/stock-valuation")).StatusCode);
    }

    [SkippableFact]
    public async Task Unknown_key_is_not_found()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        Assert.IsType<ReportOutcome.NotFound>(await RunAsync(org.Tenant, org.AdminId, "no-such-report", Period));
        Assert.Equal(HttpStatusCode.NotFound, (await org.Admin.GetAsync("/api/reports/no-such-report")).StatusCode);
    }

    [SkippableFact]
    public async Task Invalid_choices_throw_a_domain_error()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var org = await OrgAsync(fx, emailOn: false);
        await Assert.ThrowsAsync<DomainException>(() => RunAsync(org.Tenant, org.AdminId, "wo-throughput", Period with { Preset = "nonsense" }));
        await Assert.ThrowsAsync<DomainException>(() => RunAsync(org.Tenant, org.AdminId, "wo-throughput", Period with { From = new DateOnly(2026, 7, 1) }));
        await Assert.ThrowsAsync<DomainException>(() => RunAsync(org.Tenant, org.AdminId, "asset-work-history", Period));
    }

    private static ReportResult Sample() => new("sample", "Sample", null,
        [new("name", "Name"), new("open", "Open", "number"), new("done", "Done", "number")],
        [new() { ["name"] = "A", ["open"] = 1, ["done"] = 2 }, new() { ["name"] = "B", ["open"] = 3, ["done"] = 4 }],
        new Chart("bar", "name", ["open", "done"], true), [new("Total", 10)]);

    [Fact]
    public void Columns_apply_keeps_order_and_drops_chart_when_axis_removed()
    {
        var r = ReportColumns.Apply(Sample(), ["done", "name", "nope", "done"]);
        Assert.Equal(["done", "name"], r.Columns.Select(c => c.Key));
        Assert.All(r.Rows, row => Assert.Equal(["done", "name"], row.Keys.Order()));
        Assert.Equal(2, r.Rows[0]["done"]);
        Assert.Null(r.Chart); // "open" is a series and is gone
        Assert.Single(r.Summary);

        var kept = ReportColumns.Apply(Sample(), ["open", "done", "name"]);
        Assert.NotNull(kept.Chart);
        Assert.Null(ReportColumns.Apply(Sample(), ["open", "done"]).Chart); // the axis is gone
    }

    [Fact]
    public void A_year_report_defaults_to_the_organizations_year()
    {
        // 00:30 on 1 January in Cairo is still 31 December in UTC: the organization's date decides.
        var utc = new DateTimeOffset(2026, 12, 31, 22, 30, 0, TimeSpan.Zero);
        var orgToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utc, TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo")).DateTime);
        Assert.Equal(new DateOnly(2027, 1, 1), orgToday);
        Assert.Equal(2027, ReportRunner.DefaultYear(null, orgToday));
        Assert.Equal(2025, ReportRunner.DefaultYear(2025, orgToday));
    }

    [Fact]
    public void Columns_apply_leaves_the_report_alone_without_a_list()
    {
        var r = Sample();
        Assert.Same(r, ReportColumns.Apply(r, null));
        Assert.Same(r, ReportColumns.Apply(r, []));
    }
}
