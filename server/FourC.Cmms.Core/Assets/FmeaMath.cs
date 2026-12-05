using FourC.Cmms.Core.Pm;

namespace FourC.Cmms.Core.Assets;

/// <summary>0.39.0: where an RPN falls. High is 200 and over, Medium 100 to 199, Low under 100.</summary>
public enum RpnBand { Low = 1, Medium = 2, High = 3 }

/// <summary>0.39.0: what the PM review suggests for one PM.</summary>
public enum ReviewSuggestion { None = 0, GetDone = 1, Shorten = 2, Lengthen = 3, TooNew = 4 }

/// <summary>0.39.0: one PM's history, worked out by the review (visits, not work orders).</summary>
public sealed record ReviewFacts(int OnTime, int Late, int Missed, int CompletedVisits, int Findings, int LinkedBreakdowns, bool HasCriticalAsset, bool HasSevereMode);

/// <summary>0.39.0: the database-free arithmetic of failure modes and the PM review.</summary>
public static class FmeaMath
{
    private const int MaxDays = 1825;
    private const int MaxFrequency = 1000;

    public readonly record struct Interval(int Frequency, FrequencyUnit Unit);

    public static int Rpn(int s, int o, int d) => s * o * d;

    public static RpnBand Band(int rpn) => rpn >= 200 ? RpnBand.High : rpn >= 100 ? RpnBand.Medium : RpnBand.Low;

    /// <summary>Severity 9 and over, whatever the band.</summary>
    public static bool Severe(int severity) => severity >= 9;

    /// <summary>Failures per counted asset per year, unrounded; null when the category has no counted asset.</summary>
    public static decimal? PerAssetYear(int breakdowns, int countedAssets)
        => countedAssets == 0 ? null : (decimal)breakdowns / countedAssets;

    /// <summary>The occurrence rating history suggests; null when no cause code is linked or no counted asset exists.</summary>
    public static int? SuggestedOccurrence(int breakdowns, int countedAssets, bool hasLinkedCodes)
    {
        if (!hasLinkedCodes || PerAssetYear(breakdowns, countedAssets) is not { } rate) return null;
        return rate >= 12m ? 10
            : rate >= 6m ? 9
            : rate >= 3m ? 8
            : rate >= 1m ? 7
            : rate >= 0.5m ? 6
            : rate >= 0.2m ? 5
            : rate >= 0.1m ? 4
            : rate > 0m ? 3
            : 2;
    }

    public static int Days(int frequency, FrequencyUnit unit) => frequency * unit switch
    {
        FrequencyUnit.Week => 7,
        FrequencyUnit.Month => 30,
        FrequencyUnit.Year => 365,
        _ => 1,
    };

    /// <summary>
    /// A PM's interval scaled by a factor: days rounded away from zero and clamped to 1..1825, then written in the largest unit that
    /// divides it exactly (else days; over 1000 days with no such unit, rounded months so the frequency stays within 1..1000).
    /// Null when the result is the current length.
    /// </summary>
    public static Interval? Scaled(int frequency, FrequencyUnit unit, decimal factor)
    {
        var current = Days(frequency, unit);
        var target = (int)Math.Clamp(Math.Round(current * factor, MidpointRounding.AwayFromZero), 1m, MaxDays);
        if (target == current) return null;
        if (target % 365 == 0) return new Interval(target / 365, FrequencyUnit.Year);
        if (target % 30 == 0) return new Interval(target / 30, FrequencyUnit.Month);
        if (target % 7 == 0) return new Interval(target / 7, FrequencyUnit.Week);
        if (target > MaxFrequency)
            return new Interval((int)Math.Round(target / 30m, MidpointRounding.AwayFromZero), FrequencyUnit.Month);
        return new Interval(target, FrequencyUnit.Day);
    }

    /// <summary>On time out of every visit that fell due; null when none did.</summary>
    public static decimal? Compliance(ReviewFacts f)
    {
        var due = f.OnTime + f.Late + f.Missed;
        return due == 0 ? null : (decimal)f.OnTime / due;
    }

    public static ReviewSuggestion Review(ReviewFacts f)
    {
        if (f.OnTime + f.Late + f.Missed < 2) return ReviewSuggestion.TooNew;
        var compliance = Compliance(f)!.Value;
        if (f.LinkedBreakdowns >= 2 && compliance < 0.80m) return ReviewSuggestion.GetDone;
        if (f.LinkedBreakdowns >= 2) return ReviewSuggestion.Shorten;
        if (f.CompletedVisits >= 4 && compliance >= 0.90m && f.Findings == 0 && f.LinkedBreakdowns == 0 && !f.HasCriticalAsset && !f.HasSevereMode)
            return ReviewSuggestion.Lengthen;
        return ReviewSuggestion.None;
    }
}
