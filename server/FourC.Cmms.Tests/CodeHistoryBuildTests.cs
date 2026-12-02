using FourC.Cmms.Api.Features.CodeQuality;

namespace FourC.Cmms.Tests;

/// <summary>0.31.0: the code history in tiers, without a database.</summary>
public class CodeHistoryBuildTests
{
    private static readonly Guid Cat = Guid.NewGuid(), Asset = Guid.NewGuid(), S1 = Guid.NewGuid(), C1 = Guid.NewGuid(), R1 = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private static HistoryJob Job(Guid? asset = null, Guid? cat = null, string? maker = null, string? model = null, int daysAgo = 1, Guid? symptom = null, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), asset, cat, maker, model, symptom ?? S1, C1, R1, Now.AddDays(-daysAgo));

    [Fact]
    public void Build_tiers_by_asset_model_category()
    {
        var onAsset = Job(Asset, Cat, "Grundfos", "CR5");
        var sameModel = Job(Guid.NewGuid(), Cat, "grundfos", "cr5");
        var sameCategory = Job(Guid.NewGuid(), Cat, "Other", "X");
        var elsewhere = Job(Guid.NewGuid(), Guid.NewGuid(), "Grundfos", "CR5");
        var h = CodeHistory.Build([onAsset, sameModel, sameCategory, elsewhere], [], new HistoryKey(Asset, Cat, "Grundfos", "CR5"), null);
        Assert.Equal(1, h.Asset.Sum(r => r.Count));
        Assert.Equal(2, h.Model.Sum(r => r.Count));
        Assert.Equal(3, h.Category.Sum(r => r.Count));
    }

    [Fact]
    public void Build_skips_tiers_without_keys()
    {
        var jobs = new[] { Job(Asset, Cat, "Grundfos", "CR5"), Job(null, Cat, "Grundfos", null) };
        var noAsset = CodeHistory.Build(jobs, [], new HistoryKey(null, Cat, "Grundfos", "CR5"), null);
        Assert.Empty(noAsset.Asset);
        var noModel = CodeHistory.Build(jobs, [], new HistoryKey(Asset, Cat, "Grundfos", null), null);
        Assert.Empty(noModel.Model);
        Assert.NotEmpty(noModel.Category);
        var blank = CodeHistory.Build(jobs, [], new HistoryKey(Asset, Cat, "Grundfos", "  "), null);
        Assert.Empty(blank.Model);
        var trimmed = CodeHistory.Build(jobs, [], new HistoryKey(Asset, Cat, "Grundfos ", "CR5"), null);
        Assert.Equal(1, trimmed.Model.Sum(r => r.Count));
        Assert.Equal("grundfos", new HistoryKey(null, null, "x", "y").ModelKey is null ? "grundfos" : "bad");
    }

    [Fact]
    public void Build_caps_each_tier_at_newest_200()
    {
        var old = Enumerable.Range(0, 50).Select(n => Job(Asset, Cat, daysAgo: 1000 + n, symptom: Guid.Empty));
        var recent = Enumerable.Range(0, 200).Select(n => Job(Asset, Cat, daysAgo: 1 + n));
        var h = CodeHistory.Build(old.Concat(recent), [], new HistoryKey(Asset, Cat, null, null), null);
        Assert.Equal(200, h.Asset.Sum(r => r.Count));
        Assert.DoesNotContain(h.Asset, r => r.SymptomId == Guid.Empty);
        Assert.Equal(200, h.Category.Sum(r => r.Count));
    }

    [Fact]
    public void Build_leaves_out_the_excluded_job()
    {
        var mine = Job(Asset, Cat, id: Guid.NewGuid());
        var other = Job(Asset, Cat);
        var h = CodeHistory.Build([mine, other], [], new HistoryKey(Asset, Cat, null, null), mine.Id);
        Assert.Equal(1, h.Asset.Sum(r => r.Count));
        Assert.Equal(1, h.Category.Sum(r => r.Count));
    }

    [Fact]
    public void Group_drops_uncoded_jobs_and_keeps_last_used()
    {
        var uncoded = new HistoryJob(Guid.NewGuid(), Asset, Cat, null, null, null, null, null, Now);
        var rows = CodeHistory.Group([uncoded, Job(Asset, daysAgo: 5), Job(Asset, daysAgo: 2), Job(Asset, daysAgo: 9)]);
        var row = Assert.Single(rows);
        Assert.Equal(3, row.Count);
        Assert.Equal(Now.AddDays(-2), row.LastUsed);
    }

    [Fact]
    public void Organization_rows_break_ties_on_the_ids_as_text()
    {
        var a = new Guid("00000000-0000-0000-0000-000000000001");
        var b = new Guid("00000000-0000-0000-0000-000000000002");
        var jobs = new[] { Job(symptom: b), Job(symptom: a) }.Select(j => j with { CompletedAt = Now });
        var rows = CodeHistory.OrganizationRows(jobs, null);
        Assert.Equal([a, b], rows.Select(r => r.SymptomId!.Value));
    }

    [Fact]
    public void Build_cuts_ties_at_the_cap_the_way_sql_server_orders_ids()
    {
        // Same completion time everywhere: the id decides which job falls off the 200. SQL Server compares the last six bytes of a
        // uniqueidentifier first, so this one is the oldest there (and the newest in .NET's Guid order).
        var sqlOldest = new Guid("00000001-0000-0000-0000-000000000000");
        var odd = Guid.NewGuid();
        var jobs = Enumerable.Range(1, 200).Select(n => Job(Asset, Cat, id: new Guid($"00000000-0000-0000-0000-{n:x12}")) with { CompletedAt = Now })
            .Append(Job(Asset, Cat, symptom: odd, id: sqlOldest) with { CompletedAt = Now });
        var h = CodeHistory.Build(jobs, [], new HistoryKey(Asset, Cat, null, null), null);
        Assert.Equal(200, h.Asset.Sum(r => r.Count));
        Assert.DoesNotContain(h.Asset, r => r.SymptomId == odd);
    }
}
