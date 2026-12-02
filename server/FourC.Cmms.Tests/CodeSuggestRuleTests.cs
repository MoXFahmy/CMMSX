using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FourC.Cmms.Api.Features.CodeQuality;
using FourC.Cmms.Core.Work;

namespace FourC.Cmms.Tests;

/// <summary>The failure-code suggestion rule (0.31.0), db-free. The cases live in Data/code-suggest-cases.json and are shared with the web tests.</summary>
public class CodeSuggestRuleTests
{
    private sealed record RowDto(string? SymptomId, string? CauseId, string? RemedyId, int Count, DateTimeOffset LastUsed);
    private sealed record HistoryDto(List<RowDto> Asset, List<RowDto> Model, List<RowDto> Category, List<RowDto> Organization);
    private sealed record ExpectDto(string CodeId, SuggestConfidence Confidence, CodeTier Tier, int Count, int Of);
    private sealed record CaseDto(string Name, HistoryDto History, CodeKind Kind, string? SymptomId, string? CauseId,
        List<string> Inactive, List<ExpectDto> Expect);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static List<CaseDto> Load() => JsonSerializer.Deserialize<List<CaseDto>>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "code-suggest-cases.json")), Json)!;

    public static IEnumerable<object[]> CaseNames() => Load().Select(c => new object[] { c.Name });

    private static Guid Id(string label) => new(MD5.HashData(Encoding.UTF8.GetBytes(label)));

    private static Guid? IdOrNull(string? label) => label is null ? null : Id(label);

    private static IReadOnlyList<HistoryRow> Rows(List<RowDto> rows) =>
        rows.Select(r => new HistoryRow(IdOrNull(r.SymptomId), IdOrNull(r.CauseId), IdOrNull(r.RemedyId), r.Count, r.LastUsed)).ToList();

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Shared_cases(string name)
    {
        var c = Load().Single(x => x.Name == name);
        var h = new CodeHistoryTiers(Rows(c.History.Asset), Rows(c.History.Model), Rows(c.History.Category), Rows(c.History.Organization));

        var labels = new Dictionary<Guid, string>();
        void Add(string? l) { if (l is not null) labels[Id(l)] = l; }
        foreach (var r in new[] { c.History.Asset, c.History.Model, c.History.Category, c.History.Organization }.SelectMany(x => x))
        { Add(r.SymptomId); Add(r.CauseId); Add(r.RemedyId); }
        c.Inactive.ForEach(Add);
        c.Expect.ForEach(x => Add(x.CodeId));

        var got = CodeSuggest.Rank(h, c.Kind, IdOrNull(c.SymptomId), IdOrNull(c.CauseId), c.Inactive.Select(Id).ToHashSet())
            .Select(s => new ExpectDto(labels[s.CodeId], s.Confidence, s.Tier, s.Count, s.Of)).ToList();

        Assert.Equal(c.Expect, got);
    }

    [Fact]
    public void Max_returns_up_to_five()
    {
        var rows = Enumerable.Range(1, 6).Select(i =>
            new HistoryRow(null, Guid.NewGuid(), null, 7 - i, new DateTimeOffset(2026, 1, 10, 0, 0, 0, TimeSpan.Zero))).ToList();
        var h = new CodeHistoryTiers(rows, [], [], []);
        var none = new HashSet<Guid>();

        Assert.Equal(5, CodeSuggest.Rank(h, CodeKind.Cause, null, null, none, max: 5).Count);
        Assert.Equal(3, CodeSuggest.Rank(h, CodeKind.Cause, null, null, none).Count);
    }
}
