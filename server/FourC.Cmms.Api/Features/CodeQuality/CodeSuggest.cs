namespace FourC.Cmms.Api.Features.CodeQuality;

public enum CodeKind { Symptom, Cause, Remedy }

public enum CodeTier { Asset = 1, Model = 2, Category = 3, Organization = 4 }

public enum SuggestConfidence { Low = 1, Medium = 2, High = 3 }

/// <summary>One group of past jobs that share the same symptom, cause and remedy.</summary>
public sealed record HistoryRow(Guid? SymptomId, Guid? CauseId, Guid? RemedyId, int Count, DateTimeOffset LastUsed);

public sealed record CodeHistoryTiers(
    IReadOnlyList<HistoryRow> Asset, IReadOnlyList<HistoryRow> Model,
    IReadOnlyList<HistoryRow> Category, IReadOnlyList<HistoryRow> Organization);

/// <summary>One suggested code: how often it was used (<c>Count</c>) out of all jobs that count (<c>Of</c>) in the tier it came from.</summary>
public sealed record CodeSuggestion(Guid CodeId, SuggestConfidence Confidence, CodeTier Tier, int Count, int Of);

/// <summary>
/// The failure-code suggestion rule. Pure: the history comes in, the ranked suggestions go out.
/// The web client has a port of this rule that must give the same answers (shared cases: code-suggest-cases.json).
/// </summary>
public static class CodeSuggest
{
    public const int MaxSuggestions = 3, MinJobs = 3, HighShare = 60, MediumShare = 30, HighCount = 3;

    public static IReadOnlyList<CodeSuggestion> Rank(CodeHistoryTiers h, CodeKind kind, Guid? symptomId, Guid? causeId,
        IReadOnlySet<Guid> inactive, int max = MaxSuggestions)
    {
        var (tier, rows) = Choose(h, kind, symptomId, causeId);
        var of = rows.Sum(r => r.Count);

        return rows
            .GroupBy(r => CodeOf(r, kind)!.Value)
            .Select(g => (Code: g.Key, Count: g.Sum(r => r.Count), Last: g.Max(r => r.LastUsed)))
            .Where(x => !inactive.Contains(x.Code))
            .OrderByDescending(x => x.Count)
            .ThenByDescending(x => x.Last)
            .ThenBy(x => x.Code.ToString(), StringComparer.Ordinal)
            .Take(max)
            .Select(x => new CodeSuggestion(x.Code, ConfidenceOf(x.Count, of, tier), tier, x.Count, of))
            .ToList();
    }

    private static SuggestConfidence ConfidenceOf(int count, int of, CodeTier tier)
    {
        if (count * 100 >= HighShare * of && count >= HighCount && tier is CodeTier.Asset or CodeTier.Model) return SuggestConfidence.High;
        return count * 100 >= MediumShare * of ? SuggestConfidence.Medium : SuggestConfidence.Low;
    }

    /// <summary>The first of asset, model, category with enough jobs; otherwise the organization, however thin.</summary>
    private static (CodeTier Tier, List<HistoryRow> Rows) Choose(CodeHistoryTiers h, CodeKind kind, Guid? symptomId, Guid? causeId)
    {
        List<HistoryRow> Counting(IReadOnlyList<HistoryRow> rows) => rows
            .Where(r => CodeOf(r, kind) is not null)
            .Where(r => kind != CodeKind.Cause || symptomId is null || r.SymptomId == symptomId)
            .Where(r => kind != CodeKind.Remedy || causeId is null || r.CauseId == causeId)
            .ToList();

        foreach (var (tier, source) in new[] { (CodeTier.Asset, h.Asset), (CodeTier.Model, h.Model), (CodeTier.Category, h.Category) })
        {
            var rows = Counting(source);
            if (rows.Sum(r => r.Count) >= MinJobs) return (tier, rows);
        }
        return (CodeTier.Organization, Counting(h.Organization));
    }

    private static Guid? CodeOf(HistoryRow r, CodeKind kind) => kind switch
    {
        CodeKind.Symptom => r.SymptomId,
        CodeKind.Cause => r.CauseId,
        _ => r.RemedyId,
    };
}
