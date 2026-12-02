using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FourC.Cmms.Api.Features.CodeQuality;
using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using static FourC.Cmms.Tests.Loop;

namespace FourC.Cmms.Tests;

/// <summary>
/// 0.31.0 "Done means": the release's promise checked end to end on one realistic, seeded organization. Thirty assets (three categories,
/// two models each, five assets per model), about 400 finished corrective and breakdown jobs over eleven months, and twenty planted errors.
/// Everything comes from one <c>Random(310)</c>, dates are relative to one <c>now</c>, and the ids are drawn from the same generator, so a
/// run measures the same numbers every time.
/// </summary>
public class CleanCodesSeededTests(ApiFixture fx, ITestOutputHelper output) : IClassFixture<ApiFixture>
{
    private const string Runs = "/api/code-check/runs";
    private const int BaseJobs = 380, ExtraOnAssets = 20, PlantedEach = 5;

    private static readonly string[] Notes =
    [
        "Replaced the seal and tested", "Cleaned the strainer, running normally", "Tightened the coupling and re-aligned", "Reset the controller and checked the readings",
        "Changed the belt and tensioned it", "Flushed the line and refilled",
    ];

    /// <summary>A model's dominant triple (70 %) and its second (20 %): indexes into the usable symptoms, causes and remedies.</summary>
    private sealed record Model(Guid CategoryId, string Maker, string Name, (int S, int C, int R) Dominant, (int S, int C, int R) Second);

    private sealed class Job
    {
        public Guid Id { get; init; }
        public int Asset { get; init; }
        public string Scenario { get; init; } = "";
        public Guid Symptom { get; init; }
        public Guid Cause { get; init; }
        public Guid Remedy { get; init; }
        public DateTimeOffset At { get; init; }
        public WorkType Type { get; init; }
        public bool Down { get; init; }
        public string? Notes { get; init; }
        /// <summary>The reason this job was planted to trip (null for a clean job).</summary>
        public CodeCheckReason? Planted { get; init; }
    }

    private static Guid Next(Random rng)
    {
        var bytes = new byte[16];
        rng.NextBytes(bytes);
        return new Guid(bytes);
    }

    private static void Shuffle<T>(IList<T> list, Random rng)
    {
        for (var i = list.Count - 1; i > 0; i--) { var j = rng.Next(i + 1); (list[i], list[j]) = (list[j], list[i]); }
    }

    private async Task DrainAsync()
    {
        var worker = fx.Factory!.Services.GetRequiredService<CodeCheckRunWorker>();
        while (await worker.RunNextAsync(CancellationToken.None)) { }
    }

    private async Task<JsonElement> RunAsync(HttpClient c, string mode)
    {
        var r = await c.PostAsJsonAsync(Runs, new { mode });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var queued = await Ok(r);
        await DrainAsync();
        var run = await Ok(await c.GetAsync($"{Runs}/latest"));
        Assert.Equal(Id(queued), Id(run));
        Assert.Equal("Done", run.GetProperty("status").GetString());
        return run;
    }

    private static Dictionary<string, int> Counts(JsonElement run) => run.GetProperty("counts").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32());

    private Task<Dictionary<Guid, List<CodeCheckReason>>> FlagsAsync(Loop.Org org) => DbAsync(fx, async db =>
        (await db.WorkOrderCodeChecks.IgnoreQueryFilters().AsNoTracking().Where(x => x.TenantId == org.Tenant).ToListAsync()).ToDictionary(x => x.WorkOrderId, x => x.Reasons));

    [SkippableFact]
    public async Task Done_means_on_the_seed()
    {
        Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");
        var now = DateTimeOffset.UtcNow;
        var rng = new Random(310);
        var org = await OrgAsync(fx, emailOn: false);
        await TestSettings.SetSettingsAsync(org.Admin, s => s["codeCheckEnabled"] = true);

        // ---- The codes: 8 symptoms, 10 causes and 8 remedies; the last symptom and the last cause are the catch-all "Other".
        var symptoms = Enumerable.Range(0, 8).Select(i => new Symptom { Id = Next(rng), TenantId = org.Tenant, Code = i == 7 ? "OTHER" : $"SYM{i:00}", Name = i == 7 ? "Other" : $"Symptom {i}", IsCatchAll = i == 7 }).ToList();
        var causes = Enumerable.Range(0, 10).Select(i => new FailureCode { Id = Next(rng), TenantId = org.Tenant, Code = i == 9 ? "OTHER" : $"CAU{i:00}", Name = i == 9 ? "Other" : $"Cause {i}", IsCatchAll = i == 9 }).ToList();
        var remedies = Enumerable.Range(0, 8).Select(i => new Remedy { Id = Next(rng), TenantId = org.Tenant, Code = $"REM{i:00}", Name = $"Remedy {i}" }).ToList();
        const int UsableSymptoms = 7, UsableCauses = 9, UsableRemedies = 8;

        // ---- Three categories, two models each (maker and model set), five assets per model: 30 assets.
        var categories = Enumerable.Range(0, 3).Select(i => new AssetCategory { Id = Next(rng), TenantId = org.Tenant, Code = $"CAT{i}", Name = new[] { "Pumps", "Chillers", "Compressors" }[i] }).ToList();
        var makers = new[] { ("Grundfos", "CR5"), ("KSB", "Etanorm"), ("Carrier", "30XA"), ("Trane", "RTAF"), ("Atlas Copco", "GA30"), ("Ingersoll Rand", "R37") };
        var models = Enumerable.Range(0, 6).Select(m => new Model(categories[m / 2].Id, makers[m].Item1, makers[m].Item2,
            (m % UsableSymptoms, m % UsableCauses, m % UsableRemedies), ((m + 3) % UsableSymptoms, (m + 4) % UsableCauses, (m + 3) % UsableRemedies))).ToList();
        var assets = Enumerable.Range(0, 30).Select(a => new Asset
        {
            Id = Next(rng), TenantId = org.Tenant, AssetNumber = $"CC-A{a:000}", Name = $"Asset {a:000}", SiteId = org.Site, LocationId = org.Location,
            CategoryId = models[a / 5].CategoryId, Manufacturer = models[a / 5].Maker, Model = models[a / 5].Name,
        }).ToList();
        var modelOf = (int asset) => models[asset / 5];

        // ---- The base jobs: 12 on every asset, 20 more on random assets. Dominant 70 %, second 20 %, noise 10 %; always with notes.
        var onAssets = Enumerable.Range(0, 30).SelectMany(a => Enumerable.Repeat(a, 12)).ToList();
        var spare = Enumerable.Range(0, 30).ToList();
        Shuffle(spare, rng);
        onAssets.AddRange(spare.Take(ExtraOnAssets));
        Assert.Equal(BaseJobs, onAssets.Count);
        var used = new HashSet<long>();
        DateTimeOffset When()
        {
            while (true)
            {
                var at = now.AddDays(-rng.Next(5, 335)).AddMinutes(-rng.Next(0, 1440));
                if (used.Add(at.UtcTicks)) return at;
            }
        }
        Job NewJob(int asset, string scenario, Guid symptom, Guid cause, Guid remedy, string? notes, CodeCheckReason? planted = null)
        {
            var type = rng.Next(2) == 0 ? WorkType.Corrective : WorkType.Breakdown;
            return new Job
            {
                Id = Next(rng), Asset = asset, Scenario = scenario, Symptom = symptom, Cause = cause, Remedy = remedy, At = When(), Type = type,
                Down = type == WorkType.Breakdown && rng.Next(100) < 40, Notes = notes, Planted = planted,
            };
        }
        var jobs = new List<Job>();
        foreach (var asset in onAssets)
        {
            var m = modelOf(asset);
            var roll = rng.Next(100);
            var note = Notes[rng.Next(Notes.Length)];
            jobs.Add(roll < 70 ? NewJob(asset, "dominant", symptoms[m.Dominant.S].Id, causes[m.Dominant.C].Id, remedies[m.Dominant.R].Id, note)
                : roll < 90 ? NewJob(asset, "second", symptoms[m.Second.S].Id, causes[m.Second.C].Id, remedies[m.Second.R].Id, note)
                : NewJob(asset, "noise", symptoms[rng.Next(UsableSymptoms)].Id, causes[rng.Next(UsableCauses)].Id, remedies[rng.Next(UsableRemedies)].Id, note));
        }

        // ---- The planted errors, five of each, each on its own asset, each built from its rule's definition.
        HistoryJob AsHistory(Job j) => new(j.Id, assets[j.Asset].Id, assets[j.Asset].CategoryId, assets[j.Asset].Manufacturer, assets[j.Asset].Model, j.Symptom, j.Cause, j.Remedy, j.At);
        HistoryKey KeyOf(int asset) => new(assets[asset].Id, assets[asset].CategoryId, assets[asset].Manufacturer, assets[asset].Model);
        // PassedOver: on an asset whose cause suggestion for the model's dominant symptom is High (the dominant cause), the job records a cause that
        // was recorded with that symptom here before (so it is not an UnusualPair) but is outside the top three shown. To have such a cause, three of
        // the asset's other jobs (second or noise) are made rare-cause jobs on that symptom, with the dominant remedy; each asset is checked with the rules' own functions.
        var passed = new List<(int Asset, Guid Cause)>();
        var order = Enumerable.Range(0, 30).ToList();
        Shuffle(order, rng);
        foreach (var a in order)
        {
            if (passed.Count == PlantedEach) break;
            var m = modelOf(a);
            var swap = jobs.Where(j => j.Asset == a && j.Scenario != "dominant").Take(3).ToList();
            if (swap.Count < 3) continue;
            var rare = Enumerable.Range(0, UsableCauses).Where(c => c != m.Dominant.C).ToList();
            Shuffle(rare, rng);
            var converted = swap.Select((j, i) => new Job
            {
                Id = j.Id, Asset = j.Asset, Scenario = "noise", Symptom = symptoms[m.Dominant.S].Id, Cause = causes[rare[i]].Id, Remedy = remedies[m.Dominant.R].Id,
                At = j.At, Type = j.Type, Down = j.Down, Notes = j.Notes,
            }).ToList();
            var trial = jobs.Where(j => converted.All(c => c.Id != j.Id)).Concat(converted).Select(AsHistory).ToList();
            var tiers = CodeHistory.Build(trial, CodeHistory.OrganizationRows(trial, null), KeyOf(a), null);
            var shown = CodeSuggest.Rank(tiers, CodeKind.Cause, symptoms[m.Dominant.S].Id, null, new HashSet<Guid>(), max: 20);
            if (shown.Count < 4 || shown[0].Confidence != SuggestConfidence.High || shown[0].CodeId != causes[m.Dominant.C].Id) continue;
            jobs = jobs.Where(j => converted.All(c => c.Id != j.Id)).Concat(converted).ToList();
            passed.Add((a, shown[3].CodeId));
        }
        Assert.Equal(PlantedEach, passed.Count);
        var free = Enumerable.Range(0, 30).Except(passed.Select(p => p.Asset)).ToList();
        Shuffle(free, rng);
        var planted = new List<Job>();
        string RandomNote() => Notes[rng.Next(Notes.Length)];
        foreach (var (asset, rareCause) in passed)
        {
            var m = modelOf(asset);
            planted.Add(NewJob(asset, "planted", symptoms[m.Dominant.S].Id, rareCause, remedies[m.Dominant.R].Id, RandomNote(), CodeCheckReason.PassedOver));
        }
        for (var n = 0; n < PlantedEach; n++)
        {
            // UnusualPair: a cause no job on this model ever used.
            var asset = free[n];
            var m = modelOf(asset);
            var usedOnModel = jobs.Where(j => modelOf(j.Asset) == m).Select(j => j.Cause).ToHashSet();
            var never = Enumerable.Range(0, UsableCauses).Select(i => causes[i].Id).Where(c => !usedOnModel.Contains(c)).ToList();
            Assert.NotEmpty(never);
            planted.Add(NewJob(asset, "planted", symptoms[m.Dominant.S].Id, never[rng.Next(never.Count)], remedies[m.Dominant.R].Id, RandomNote(), CodeCheckReason.UnusualPair));

            // CatchAll: the catch-all cause. NoNotes: the dominant codes and no notes (missing, empty or blank).
            var other = free[PlantedEach + n];
            var om = modelOf(other);
            planted.Add(NewJob(other, "planted", symptoms[om.Dominant.S].Id, causes[9].Id, remedies[om.Dominant.R].Id, RandomNote(), CodeCheckReason.CatchAll));
            var silent = free[2 * PlantedEach + n];
            var sm = modelOf(silent);
            planted.Add(NewJob(silent, "planted", symptoms[sm.Dominant.S].Id, causes[sm.Dominant.C].Id, remedies[sm.Dominant.R].Id, n % 3 == 0 ? null : n % 3 == 1 ? "" : "  ", CodeCheckReason.NoNotes));
        }
        Assert.Equal(4 * PlantedEach, planted.Count);
        Assert.Equal(PlantedEach, planted.Count(p => p.Planted == CodeCheckReason.PassedOver));
        jobs.AddRange(planted);

        await DbAsync(fx, async db =>
        {
            db.Symptoms.AddRange(symptoms); db.FailureCodes.AddRange(causes); db.Remedies.AddRange(remedies);
            db.AssetCategories.AddRange(categories);
            db.Assets.AddRange(assets);
            await db.SaveChangesAsync();
            foreach (var batch in jobs.OrderBy(j => j.At).Chunk(100))
            {
                db.WorkOrders.AddRange(batch.Select((j, i) => new WorkOrder
                {
                    Id = j.Id, TenantId = org.Tenant, Number = $"CC-{j.Id.ToString("N")[..12]}", Title = "Seeded job", SiteId = org.Site, AssetId = assets[j.Asset].Id, Type = j.Type, AssetWasDown = j.Down,
                    Status = WorkOrderStatus.Completed, CompletedAt = j.At, SymptomId = j.Symptom, FailureCodeId = j.Cause, RemedyId = j.Remedy, CompletionNotes = j.Notes,
                }));
                await db.SaveChangesAsync();
            }
            return 0;
        });

        // ---- 1. Suggestions: the recorded cause is in the top three for 70 % of the non-planted jobs on assets with other history.
        var all = jobs.Select(AsHistory).ToList();
        var (considered, hits) = (0, 0);
        var missesByScenario = new Dictionary<string, (int Seen, int Missed)>();
        foreach (var j in jobs.Where(j => j.Planted is null))
        {
            if (!all.Any(x => x.AssetId == assets[j.Asset].Id && x.Id != j.Id)) continue;
            var tiers = CodeHistory.Build(all, CodeHistory.OrganizationRows(all, j.Id), KeyOf(j.Asset), j.Id);
            var hit = CodeSuggest.Rank(tiers, CodeKind.Cause, j.Symptom, null, new HashSet<Guid>()).Any(s => s.CodeId == j.Cause);
            considered++;
            if (hit) hits++;
            var (seen, missed) = missesByScenario.GetValueOrDefault(j.Scenario);
            missesByScenario[j.Scenario] = (seen + 1, missed + (hit ? 0 : 1));
        }
        var topThree = (double)hits / considered;

        // ---- 2. The past check: a count, then the flagging, by the worker. Planted jobs flagged for their reason; few clean jobs flagged.
        var count = await RunAsync(org.Admin, "Count");
        Assert.Empty(await FlagsAsync(org));
        var apply = await RunAsync(org.Admin, "Apply");
        var flags = await FlagsAsync(org);
        var clean = jobs.Where(j => j.Planted is null && j.Scenario != "noise").ToList(); // dominant and second: "mostly consistent codes per model" (R16)
        var noise = jobs.Where(j => j.Scenario == "noise").ToList();
        var noiseFlagged = noise.Where(j => flags.ContainsKey(j.Id)).ToList();
        var noisePerReason = noiseFlagged.SelectMany(j => flags[j.Id]).GroupBy(r => r).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
        var cleanFlagged = clean.Where(j => flags.ContainsKey(j.Id)).ToList();
        var cleanRate = (double)cleanFlagged.Count / clean.Count;
        var notFound = jobs.Where(j => j.Planted is { } reason && !(flags.TryGetValue(j.Id, out var got) && got.Contains(reason))).ToList();
        var perReason = cleanFlagged.SelectMany(j => flags[j.Id]).GroupBy(r => r).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
        var perScenario = cleanFlagged.GroupBy(j => j.Scenario).ToDictionary(g => g.Key, g => g.Count());

        // ---- 3. A second apply adds no rows (and changes none).
        var again = await RunAsync(org.Admin, "Apply");
        var flagsAgain = await FlagsAsync(org);
        var changed = flags.Count(f => !flagsAgain.TryGetValue(f.Key, out var r) || !r.SequenceEqual(f.Value));

        // ---- 4. The phone: five open jobs (two on one model) get the same history from the bundle as from the endpoint, tier for tier.
        var me = (await EmployeeAsync(org.Admin, $"CC{Guid.NewGuid():N}"[..8], userId: org.AdminId)).Id;
        var openOn = new[] { 0, 1, 7, 12, 25 };
        var open = new List<Guid>();
        foreach (var a in openOn)
            open.Add(Id(await Ok(await org.Admin.PostAsJsonAsync("/api/work-orders", new { title = "Open job", siteId = org.Site, assetId = assets[a].Id, priority = "High", type = "Corrective", assigneeIds = new[] { me } }))));
        var bundle = await Ok(await org.Admin.GetAsync("/api/tech/bundle"));
        var history = bundle.GetProperty("codeHistory");
        static List<string> Rows(JsonElement list) => list.EnumerateArray().Select(r => r.GetRawText()).ToList();
        List<string> Keyed(JsonElement key, string name, string map) =>
            key.GetProperty(name) is { ValueKind: JsonValueKind.String } k && history.GetProperty(map).TryGetProperty(k.GetString()!, out var rows) ? Rows(rows) : [];
        var bundleRows = 0;
        var bundleDiffs = new List<string>();
        foreach (var id in open)
        {
            var key = bundle.GetProperty("jobs").EnumerateArray().Single(j => Id(j) == id).GetProperty("historyKey");
            var endpoint = await Ok(await org.Admin.GetAsync($"/api/work-orders/{id}/code-history"));
            foreach (var (tier, mine) in new[]
            {
                ("asset", Keyed(key, "assetId", "assets")), ("model", Keyed(key, "modelKey", "models")),
                ("category", Keyed(key, "categoryId", "categories")), ("organization", Rows(history.GetProperty("organization"))),
            })
            {
                var theirs = Rows(endpoint.GetProperty(tier));
                bundleRows += theirs.Count;
                if (!theirs.SequenceEqual(mine)) bundleDiffs.Add($"{id} {tier}");
            }
        }

        var planTotals = jobs.Where(j => j.Planted is not null).GroupBy(j => j.Planted!.Value).OrderBy(g => g.Key)
            .Select(g => $"{g.Key} {g.Count(j => !notFound.Contains(j))}/{g.Count()}");
        output.WriteLine($"Jobs {jobs.Count} ({clean.Count} dominant and second, {noise.Count} noise, {jobs.Count(j => j.Planted is not null)} planted) on {assets.Count} assets");
        output.WriteLine($"1. Top-3 cause hit rate {topThree:P1} ({hits}/{considered}); by scenario " +
            string.Join(", ", missesByScenario.OrderBy(k => k.Key).Select(k => $"{k.Key} {k.Value.Seen - k.Value.Missed}/{k.Value.Seen}")));
        output.WriteLine($"2. Planted found: {string.Join(", ", planTotals)}");
        output.WriteLine($"2. Clean (dominant and second) jobs flagged {cleanRate:P1} ({cleanFlagged.Count}/{clean.Count}); by reason {string.Join(", ", perReason.Select(k => $"{k.Key} {k.Value}"))}; by scenario {string.Join(", ", perScenario.Select(k => $"{k.Key} {k.Value}"))}");
        output.WriteLine($"2. Noise jobs flagged {(double)noiseFlagged.Count / noise.Count:P1} ({noiseFlagged.Count}/{noise.Count}); by reason {string.Join(", ", noisePerReason.Select(k => $"{k.Key} {k.Value}"))} (not barred)");
        output.WriteLine($"2. Count run total {count.GetProperty("total").GetInt32()} ({string.Join(", ", Counts(count).Select(k => $"{k.Key} {k.Value}"))}), apply run total {apply.GetProperty("total").GetInt32()} ({string.Join(", ", Counts(apply).Select(k => $"{k.Key} {k.Value}"))}), rows {flags.Count}");
        output.WriteLine($"3. Second apply: total {again.GetProperty("total").GetInt32()}, rows {flagsAgain.Count}, rows changed {changed}");
        output.WriteLine($"4. Bundle versus endpoint: {open.Count} jobs, {bundleRows} history rows compared, {bundleDiffs.Count} differences");

        Assert.True(topThree >= 0.70, $"top-3 hit rate {topThree:P1} is under 70 %");
        Assert.Empty(notFound.Select(j => $"{j.Planted} {j.Id}"));
        Assert.True(cleanRate <= 0.10, $"{cleanRate:P1} of the clean jobs were flagged (more than 10 %)");
        Assert.Equal(count.GetProperty("total").GetInt32(), apply.GetProperty("total").GetInt32());
        Assert.Equal(Counts(count), Counts(apply));
        Assert.Equal(apply.GetProperty("total").GetInt32(), flags.Count);
        Assert.Equal(flags.Keys.Order(), flagsAgain.Keys.Order());
        Assert.Equal(0, changed);
        Assert.Equal(apply.GetProperty("total").GetInt32(), again.GetProperty("total").GetInt32());
        Assert.True(bundleRows > 0);
        Assert.Empty(bundleDiffs);
    }
}
