using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using FourC.Cmms.Api.Features.Specifications;
using FourC.Cmms.Core.Assets;
using Xunit.Abstractions;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.32.0 "Done means" (Task 18): the specification filter on a realistic, seeded organization. Ten categories, 5,000 assets with a power and a
/// voltage rating written the way people write them, and the list filtered by both ratings in under a second. Everything comes from one
/// <c>Random(320)</c>; the expected count is worked out from the numbers drawn, not from the code under test.
/// </summary>
[Collection("Timed imports")]
public class SpecSeededTests(ApiFixture fx, ITestOutputHelper output) : IClassFixture<ApiFixture>
{
    private const int Assets = 5000, Categories = 10, MotorCategories = 6;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    private enum Kind { Single, Pair, Range, Junk, Empty }

    /// <summary>One generated rating: what is stored, and the numbers it stands for (null when it holds none a filter can read).</summary>
    private sealed record Drawn(Kind Kind, string? Text, decimal[] Numbers)
    {
        /// <summary>A single or a pair matches when any of its numbers is inside the limits; a range when it overlaps them. Junk and empty never match.</summary>
        public bool Within(decimal from, decimal to) => Kind switch
        {
            Kind.Single or Kind.Pair => Numbers.Any(n => n >= from && n <= to),
            Kind.Range => Numbers[0] <= to && Numbers[1] >= from,
            _ => false,
        };
    }

    private static string Num(decimal v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>40 % single values, 30 % pairs, 10 % ranges, 5 % junk text, 15 % empty.</summary>
    private static Drawn Draw(Random rng, Func<decimal> single, Func<decimal[]> pair, Func<decimal[]> range)
    {
        var roll = rng.Next(100);
        if (roll < 40) { var v = single(); return new(Kind.Single, Num(v), [v]); }
        if (roll < 70) { var p = pair(); return new(Kind.Pair, string.Join('/', p.Select(Num)), p); }
        if (roll < 80) { var r = range(); return new(Kind.Range, $"{Num(r[0])}..{Num(r[1])}", r); }
        if (roll < 85) return new(Kind.Junk, new[] { "see plate", "15 kW", "n/a", "TBC", "approx. 400V" }[rng.Next(5)], []);
        return new(Kind.Empty, null, []);
    }

    private static Drawn DrawPower(Random rng) => Draw(rng,
        () => rng.Next(1, 120) / 2m,                                    // 0.5 to 59.5 kW
        () => { var low = rng.Next(2, 40) / 2m; return [low, low * 2]; }, // two-speed motors: 7.5/15
        () => { var low = rng.Next(2, 80) / 2m; return [low, low + rng.Next(1, 20)]; });

    private static readonly decimal[] Voltages = [220, 230, 380, 400, 415, 440, 690];
    private static readonly decimal[][] VoltagePairs = [[230, 400], [400, 690], [380, 660], [220, 380], [415, 720]];

    private static Drawn DrawVoltage(Random rng) => Draw(rng,
        () => Voltages[rng.Next(Voltages.Length)],
        () => VoltagePairs[rng.Next(VoltagePairs.Length)],
        () => { var low = Voltages[rng.Next(Voltages.Length - 1)]; return [low, low + new[] { 10m, 20m, 35m, 60m }[rng.Next(4)]]; });

    private static Guid Next(Random rng)
    {
        var bytes = new byte[16];
        rng.NextBytes(bytes);
        return new Guid(bytes);
    }

    [SkippableFact]
    public async Task Filter_on_5000_assets_is_under_a_second()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var rng = new Random(320);
        var org = await OrgAsync(fx, emailOn: false);

        // ---- Ten categories; the motor template goes on the first six, the pump template on the last six (power is shared, so all ten get it).
        var categories = Enumerable.Range(0, Categories).Select(i => new AssetCategory { Id = Next(rng), TenantId = org.Tenant, Code = $"SPC{i}", Name = $"Category {i}" }).ToList();
        await DbAsync(fx, async db => { db.AssetCategories.AddRange(categories); await db.SaveChangesAsync(); return 0; });
        var ids = categories.Select(c => c.Id).ToList();
        await Ok(await org.Admin.PostAsJsonAsync("/api/specifications/starters/motor/attach", new { categoryIds = ids.Take(MotorCategories), ratingKeys = new[] { "power_kw", "voltage_v" } }));
        await Ok(await org.Admin.PostAsJsonAsync("/api/specifications/starters/centrifugal_pump/attach", new { categoryIds = ids.Skip(Categories - MotorCategories), ratingKeys = new[] { "power_kw" } }));

        // ---- 5,000 assets, inserted straight through the context. Voltage only on the motor categories (the pump template has none).
        var power = new List<Drawn>(Assets);
        var volts = new List<Drawn?>(Assets);
        var assets = new List<Asset>(Assets);
        for (var i = 0; i < Assets; i++)
        {
            var cat = i % Categories;
            var p = DrawPower(rng);
            var v = cat < MotorCategories ? DrawVoltage(rng) : null;
            power.Add(p);
            volts.Add(v);
            var custom = new Dictionary<string, string?>();
            if (p.Text is not null) custom["spec_power_kw"] = p.Text;
            if (v?.Text is not null) custom["spec_voltage_v"] = v.Text;
            assets.Add(new Asset { Id = Next(rng), TenantId = org.Tenant, AssetNumber = $"SP-{i:00000}", Name = $"Unit {i:00000}", SiteId = org.Site, LocationId = org.Location, CategoryId = ids[cat], CustomFields = custom });
        }
        await DbAsync(fx, async db =>
        {
            foreach (var batch in assets.Chunk(500)) { db.Assets.AddRange(batch); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); }
            return 0;
        });

        // ---- The expected counts, worked out from the numbers drawn (an independent computation, not Rating.Matches).
        bool Hit(int i) => power[i].Within(15m, 22m) && volts[i] is { } v && v.Within(380m, 415m);
        var inCategory = Enumerable.Range(0, Assets).Count(i => i % Categories == 0 && Hit(i));
        var inOrg = Enumerable.Range(0, Assets).Count(Hit);
        output.WriteLine($"Mix: {string.Join(", ", power.GroupBy(d => d.Kind).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}"))} (power); expected {inCategory} in the category, {inOrg} in the organization");
        Assert.InRange(inCategory, 1, 500);   // a check that matches nothing would prove little
        Assert.InRange(inOrg, 1, Assets);

        var query = "spec=spec_power_kw:15..22&spec=spec_voltage_v:380..415";
        var withCategory = $"/api/assets?categoryId={ids[0]}&{query}";
        var wholeOrg = $"/api/assets?{query}";

        async Task<TimeSpan> TimedAsync(string url, int expected)
        {
            var clock = Stopwatch.StartNew();
            var res = await org.Admin.GetAsync(url);
            var body = await Ok(res);
            clock.Stop();
            Assert.Equal(expected, body.GetProperty("total").GetInt32());
            return clock.Elapsed;
        }

        // One warm-up call each, then five timed calls; the slowest is what is asserted.
        await TimedAsync(withCategory, inCategory);
        var categoryTimes = new List<TimeSpan>();
        for (var n = 0; n < 5; n++) categoryTimes.Add(await TimedAsync(withCategory, inCategory));
        await TimedAsync(wholeOrg, inOrg);
        var orgTimes = new List<TimeSpan>();
        for (var n = 0; n < 5; n++) orgTimes.Add(await TimedAsync(wholeOrg, inOrg));

        output.WriteLine($"Category filter ({inCategory} found of 500): {string.Join(", ", categoryTimes.Select(t => $"{t.TotalMilliseconds:0} ms"))}");
        output.WriteLine($"Whole organization ({inOrg} found of {Assets}): {string.Join(", ", orgTimes.Select(t => $"{t.TotalMilliseconds:0} ms"))}");

        Assert.True(categoryTimes.Max() < Limit, $"the category filter took {categoryTimes.Max().TotalMilliseconds:0} ms");
        Assert.True(orgTimes.Max() < Limit, $"the whole-organization filter took {orgTimes.Max().TotalMilliseconds:0} ms");
    }
}
