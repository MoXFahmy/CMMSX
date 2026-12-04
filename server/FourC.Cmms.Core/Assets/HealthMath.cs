using FourC.Cmms.Core.Locations;

namespace FourC.Cmms.Core.Assets;

/// <summary>0.37.0: the eight health contributors, in the order weights and scores are always passed.</summary>
public static class HealthKeys
{
    public static readonly IReadOnlyList<string> All = ["age", "pm", "breakdowns", "readings", "backlog", "downtime", "cost", "steps"];
}

/// <summary>One contributor's share of the lost points; Score and weight are the ones used.</summary>
public record ContributorLoss(string Key, byte? Score, int Weight, double PointsLost);

/// <summary>The combined health (null = not enough data) and the contributors that took points off, most first.</summary>
public record HealthResult(byte? Health, IReadOnlyList<ContributorLoss> Losses);

/// <summary>0.37.0: plain, explainable arithmetic for asset health and risk. Pure: no database, no clock.</summary>
public static class HealthMath
{
    private static byte Score(double v) =>
        (byte)Math.Clamp(Math.Round(v, MidpointRounding.AwayFromZero), 0, 100);

    /// <summary>Age against expected life: up to half the life is 100, the whole life 40, one and a half lives 0.</summary>
    public static byte? AgeScore(decimal? effectiveAge, decimal? expectedLife)
    {
        if (effectiveAge is null || expectedLife is null || expectedLife <= 0) return null;
        var r = (double)(effectiveAge.Value / expectedLife.Value);
        if (r <= 0.5) return 100;
        if (r <= 1) return Score(100 - 120 * (r - 0.5));
        if (r <= 1.5) return Score(40 - 80 * (r - 1));
        return 0;
    }

    /// <summary>PM on time, less 20 per PM overdue now. No data when none counted and none overdue.</summary>
    public static byte? PmScore(int counted, int onTime, int overdueNow)
    {
        if (counted == 0 && overdueNow == 0) return null;
        var baseScore = counted == 0 ? 100.0 : 100.0 * onTime / counted;
        return Score(baseScore - 20 * overdueNow);
    }

    /// <summary>15 off per failure in the year, 10 more when the last half is worse than the half before.</summary>
    public static byte BreakdownsScore(int n365, int last182, int prev182) =>
        Score(100 - 15 * n365 - (last182 > prev182 ? 10 : 0));

    /// <summary>Latest reading per point: 40 off per alarm, 20 per alert. No data without readings.</summary>
    public static byte? ReadingsScore(int points, int alarms, int alerts) =>
        points <= 0 ? null : Score(100 - 40 * alarms - 20 * alerts);

    /// <summary>Open corrective work: 15 off each, 10 more for each one older than 30 days.</summary>
    public static byte BacklogScore(int open, int old) => Score(100 - 15 * open - 10 * old);

    /// <summary>Availability: each point under 100 percent costs 10. No data without planned hours.</summary>
    public static byte? DowntimeScore(double plannedHours, double downHours)
    {
        if (plannedHours <= 0) return null;
        var availability = 100 * (plannedHours - downHours) / plannedHours;
        return Score(100 - 10 * (100 - availability));
    }

    /// <summary>This year's maintenance cost against last year's: no growth is 100, 50 off per 100 percent growth.</summary>
    public static byte? CostScore(decimal c1, decimal c0)
    {
        if (c0 <= 0) return null;
        return Score(100 - 50 * ((double)(c1 / c0) - 1));
    }

    /// <summary>Checklist steps answered Not OK: 200 off per 100 percent. No data without answers.</summary>
    public static byte? StepsScore(int ok, int notOk)
    {
        if (ok + notOk <= 0) return null;
        return Score(100 - 200.0 * notOk / (ok + notOk));
    }

    /// <summary>Weighted mean over contributors with data and weight above 0. Scores and weights are in <see cref="HealthKeys.All"/> order.</summary>
    public static HealthResult Combine(IReadOnlyList<byte?> scoresInKeyOrder, IReadOnlyList<int> weights)
    {
        var n = HealthKeys.All.Count;
        if (scoresInKeyOrder.Count != n) throw new ArgumentException($"Expected {n} scores.", nameof(scoresInKeyOrder));
        if (weights.Count != n) throw new ArgumentException($"Expected {n} weights.", nameof(weights));

        double sum = 0, total = 0;
        for (var i = 0; i < n; i++)
            if (scoresInKeyOrder[i] is { } s && weights[i] > 0) { sum += weights[i] * s; total += weights[i]; }
        if (total == 0) return new HealthResult(null, []);

        var losses = new List<ContributorLoss>();
        for (var i = 0; i < n; i++)
            if (scoresInKeyOrder[i] is { } s && weights[i] > 0)
                losses.Add(new ContributorLoss(HealthKeys.All[i], s, weights[i], weights[i] / total * (100 - s)));
        return new HealthResult(Score(sum / total), losses.OrderByDescending(l => l.PointsLost).ToList());
    }

    /// <summary>1 (health 80 and over) to 5 (under 20); null with no health.</summary>
    public static byte? LikelihoodFromHealth(byte? health) => health switch
    {
        null => null,
        >= 80 => 1,
        >= 60 => 2,
        >= 40 => 3,
        >= 20 => 4,
        _ => 5,
    };

    public static string HealthBand(byte health) => health switch
    {
        >= 80 => "good",
        >= 60 => "fair",
        >= 40 => "poor",
        >= 20 => "veryPoor",
        _ => "failing",
    };

    /// <summary>Consequence times likelihood (1-25); null without a likelihood.</summary>
    public static byte? Risk(byte consequence, byte? likelihood) =>
        likelihood is null ? null : (byte)(consequence * likelihood.Value);

    public static string RiskBand(int risk) => risk switch
    {
        <= 4 => "low",
        <= 9 => "medium",
        <= 14 => "high",
        _ => "veryHigh",
    };

    /// <summary>Years since commissioning plus the adjustment, never below 0, to one decimal. Null without an install date.</summary>
    public static decimal? EffectiveAge(DateOnly? commissionedOn, decimal? adjustYears, DateOnly today)
    {
        if (commissionedOn is null) return null;
        var years = (decimal)(today.DayNumber - commissionedOn.Value.DayNumber) / 365.25m + (adjustYears ?? 0m);
        return Math.Round(Math.Max(0m, years), 1, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Today plus the years left, to a whole day (in the past when the asset is beyond its life). Null with no age or no life; a life of 0 or less
    /// counts as no life (0.38.0, R28), as it does in the "no expected life" data-quality queue.
    /// </summary>
    public static DateOnly? EndOfLife(decimal? effectiveAge, decimal? expectedLife, DateOnly today)
    {
        if (effectiveAge is null || expectedLife is null || expectedLife <= 0) return null;
        var days = (double)(expectedLife.Value - effectiveAge.Value) * 365.25;
        return today.AddDays((int)Math.Round(days, MidpointRounding.AwayFromZero));
    }

    /// <summary>Maintenance cost over replacement cost, percent. Falls back to the purchase price; null when the cost is missing or 0.</summary>
    public static (decimal? Mrr, string? Source) Mrr(decimal c1, decimal? replacementCost, decimal? purchasePrice)
    {
        var (cost, source) = replacementCost is not null ? (replacementCost, "replacement") : (purchasePrice, "purchase");
        if (cost is null || cost == 0) return (null, null);
        return (Math.Round(c1 / cost.Value * 100m, 1, MidpointRounding.AwayFromZero), source);
    }
}

/// <summary>0.37.0: the consequence of failure used for risk.</summary>
public static class Consequence
{
    /// <summary>Assessed: a likelihood and at least one consequence axis are rated.</summary>
    public static bool IsAssessed(Asset a) =>
        a.FailureLikelihood is not null &&
        (a.SafetyConsequence is not null || a.ProductionConsequence is not null ||
         a.CostConsequence is not null || a.EnvironmentConsequence is not null);

    /// <summary>The worst rated axis when assessed, else the figure for the asset's level.</summary>
    public static byte Of(Asset a) => !IsAssessed(a)
        ? FromLevel(a.Criticality)
        : new[] { a.SafetyConsequence, a.ProductionConsequence, a.CostConsequence, a.EnvironmentConsequence }.Max() ?? FromLevel(a.Criticality);

    public static byte FromLevel(Criticality c) => c switch
    {
        Criticality.Low => 2,
        Criticality.Medium => 3,
        Criticality.High => 4,
        _ => 5,
    };
}

public static partial class CriticalityMatrix
{
    /// <summary>The default 25 cells, read-only.</summary>
    public static readonly IReadOnlyList<Criticality> Default = BuildDefault().AsReadOnly();

    public static Criticality LevelOf(IReadOnlyList<Criticality> matrix, byte consequence, byte likelihood) =>
        matrix[(likelihood - 1) * 5 + (consequence - 1)];

    /// <summary>25 cells, each a defined level.</summary>
    public static bool IsValid(IReadOnlyList<Criticality>? m) =>
        m is { Count: 25 } && m.All(Enum.IsDefined);
}
