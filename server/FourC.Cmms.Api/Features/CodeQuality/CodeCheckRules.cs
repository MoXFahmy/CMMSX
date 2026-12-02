using FourC.Cmms.Core.Work;

namespace FourC.Cmms.Api.Features.CodeQuality;

/// <summary>What the rules read about one finished job: its type, codes and notes, and the history around it.</summary>
public sealed record CodeCheckInput(WorkType Type, bool AssetWasDown, Guid? SymptomId, Guid? CauseId, Guid? RemedyId, string? CompletionNotes,
    CodeHistoryTiers History, IReadOnlySet<Guid> CatchAll, IReadOnlySet<Guid> Inactive);

/// <summary>The reasons that fired (in enum order, empty when none) and each kind's top suggestion (null when there is none).</summary>
public sealed record CodeCheckOutcome(List<CodeCheckReason> Reasons, CodeSuggestion? Symptom, CodeSuggestion? Cause, CodeSuggestion? Remedy);

/// <summary>The code check's rules (0.31.0, spec §4). Pure: the job and its history come in, the reasons go out.</summary>
public static class CodeCheckRules
{
    /// <summary>A tier needs this many jobs with both codes of a pair before an unseen pair counts as unusual.</summary>
    public const int UnusualPairMinJobs = 10;

    /// <summary>Breakdown and corrective work, and any work the asset was down for.</summary>
    public static bool IsChecked(WorkType type, bool assetWasDown) => type is WorkType.Breakdown or WorkType.Corrective || assetWasDown;

    public static CodeCheckOutcome Evaluate(CodeCheckInput i)
    {
        // Each kind's top suggestion, conditioned as on the page: the cause on the chosen symptom, the remedy on the chosen cause.
        IReadOnlyList<CodeSuggestion> Shown(CodeKind kind) => CodeSuggest.Rank(i.History, kind, i.SymptomId, i.CauseId, i.Inactive);
        var (symptoms, causes, remedies) = (Shown(CodeKind.Symptom), Shown(CodeKind.Cause), Shown(CodeKind.Remedy));
        var (symptom, cause, remedy) = (symptoms.FirstOrDefault(), causes.FirstOrDefault(), remedies.FirstOrDefault());
        var chosen = new (Guid? Code, IReadOnlyList<CodeSuggestion> Shown)[] { (i.SymptomId, symptoms), (i.CauseId, causes), (i.RemedyId, remedies) };

        var reasons = new List<CodeCheckReason>();
        if ((i.Type == WorkType.Breakdown || i.AssetWasDown) && (i.CauseId is null || (i.SymptomId is not null && i.RemedyId is null)))
            reasons.Add(CodeCheckReason.Missing);
        if (Unusual(i.History, i.SymptomId, i.CauseId, r => r.SymptomId, r => r.CauseId) || Unusual(i.History, i.CauseId, i.RemedyId, r => r.CauseId, r => r.RemedyId))
            reasons.Add(CodeCheckReason.UnusualPair);
        // Passed over: a High suggestion existed and the code chosen is none of the suggestions the page shows for that kind.
        if (chosen.Any(x => x.Code is { } code && x.Shown.FirstOrDefault() is { Confidence: SuggestConfidence.High } && x.Shown.All(s => s.CodeId != code)))
            reasons.Add(CodeCheckReason.PassedOver);
        if (chosen.Any(x => x.Code is { } code && i.CatchAll.Contains(code)))
            reasons.Add(CodeCheckReason.CatchAll);
        if (chosen.Any(x => x.Code is not null) && string.IsNullOrWhiteSpace(i.CompletionNotes))
            reasons.Add(CodeCheckReason.NoNotes);
        return new CodeCheckOutcome(reasons, symptom, cause, remedy);
    }

    /// <summary>
    /// Both codes set, and the first of the asset, model and category tiers with <see cref="UnusualPairMinJobs"/> jobs that have both codes
    /// of the pair has none with this exact pair. No such tier: thin history never fires it.
    /// </summary>
    private static bool Unusual(CodeHistoryTiers h, Guid? first, Guid? second, Func<HistoryRow, Guid?> firstOf, Func<HistoryRow, Guid?> secondOf)
    {
        if (first is null || second is null) return false;
        foreach (var tier in new[] { h.Asset, h.Model, h.Category })
        {
            var paired = tier.Where(r => firstOf(r) is not null && secondOf(r) is not null).ToList();
            if (paired.Sum(r => r.Count) < UnusualPairMinJobs) continue;
            return !paired.Any(r => firstOf(r) == first && secondOf(r) == second);
        }
        return false;
    }
}
