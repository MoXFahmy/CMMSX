using FourC.Cmms.Core.Tenancy;

namespace FourC.Cmms.Core.Inventory;

/// <summary>0.38.0: use over the counted months of a level: the total, the daily rate and the daily spread (standard deviation).</summary>
public record Demand(decimal Total, int CountedMonths, int CountedDays, int MonthsWithUse, decimal Daily, decimal DailySpread);

/// <summary>0.38.0: a part's lead time in days, its spread, and where it came from.</summary>
public record LeadTime(decimal Days, decimal Spread, LeadTimeSource Source, int Samples);

/// <summary>0.38.0: the four levels of a store level.</summary>
public record Levels(decimal Min, decimal Reorder, decimal Max, decimal ReorderQuantity);

/// <summary>0.38.0: what <see cref="StockMath.KindOf"/> decides on.</summary>
public record KindInput(bool Covered, bool EverMoved, bool EverUsed, int CountedMonths, int MonthsWithUse, decimal Daily, decimal OnHand, int DaysSinceLastUseOrStart, StockSettings S);

/// <summary>0.38.0: the average stock value and the expected stock-outs a year under one set of levels.</summary>
public record Outlook(decimal AverageValue, decimal? StockoutsPerYear);

/// <summary>0.38.0: the stock-level arithmetic (design §2 to §6). Pure: no database, no clock.</summary>
public static class StockMath
{
    /// <summary>The average month length used to turn a monthly spread into a daily one.</summary>
    private const double DaysPerMonth = 30.4375;

    private static readonly IReadOnlyDictionary<decimal, decimal> ZTable = new Dictionary<decimal, decimal>
    {
        [90m] = 1.2816m,
        [95m] = 1.6449m,
        [97.5m] = 1.9600m,
        [98m] = 2.0537m,
        [99m] = 2.3263m,
        [99.5m] = 2.5758m,
    };

    /// <summary>The service levels (percent) a setting may hold: the keys of the z table.</summary>
    public static IReadOnlyList<decimal> ServiceLevelChoices { get; } = ZTable.Keys.ToList();

    /// <summary>z for a service level in the fixed table; any other value throws.</summary>
    public static decimal Z(decimal serviceLevel) =>
        ZTable.TryGetValue(serviceLevel, out var z)
            ? z
            : throw new ArgumentOutOfRangeException(nameof(serviceLevel), serviceLevel, "Not one of the service level choices.");

    /// <summary>The share of cycles with no stock-out: the normal distribution function through erf (Abramowitz and Stegun 7.1.26), 4 places.</summary>
    public static double Phi(double k)
    {
        var x = Math.Abs(k) / Math.Sqrt(2);
        // 7.1.26 holds for x >= 0 only; erf(-x) = -erf(x) covers k < 0.
        const double p = 0.3275911, a1 = 0.254829592, a2 = -0.284496736, a3 = 1.421413741, a4 = -1.453152027, a5 = 1.061405429;
        var t = 1.0 / (1.0 + p * x);
        var erf = 1.0 - (((((a5 * t + a4) * t) + a3) * t + a2) * t + a1) * t * Math.Exp(-x * x);
        if (k < 0) erf = -erf;
        return Math.Round(0.5 * (1.0 + erf), 4);
    }

    /// <summary>Daily rate and spread from the counted months (their days and use). Returns can make the total negative, so the rate is floored at 0.</summary>
    public static Demand Rates(IReadOnlyList<(int Days, decimal Use)> countedMonths)
    {
        if (countedMonths.Count == 0) return new Demand(0m, 0, 0, 0, 0m, 0m);
        var total = countedMonths.Sum(m => m.Use);
        var days = countedMonths.Sum(m => m.Days);
        var mean = total / countedMonths.Count;
        var variance = countedMonths.Sum(m => (double)((m.Use - mean) * (m.Use - mean))) / countedMonths.Count;
        var sigmaMonthly = Math.Sqrt(variance);
        return new Demand(
            total,
            countedMonths.Count,
            days,
            countedMonths.Count(m => m.Use > 0),
            Math.Max(total, 0m) / days,
            (decimal)(sigmaMonthly / Math.Sqrt(DaysPerMonth)));
    }

    /// <summary>Measured when there are enough received orders; otherwise the first set of the catalogue, part and default days, with no spread.</summary>
    public static LeadTime Lead(IReadOnlyList<int> samples, int? catalogueDays, int? partDays, int defaultDays)
    {
        if (samples.Count >= StockSettings.LeadTimeSamplesNeeded)
        {
            var mean = samples.Average(x => (double)x);
            var sigma = Math.Sqrt(samples.Sum(x => (x - mean) * (x - mean)) / samples.Count);
            return new LeadTime((decimal)mean, (decimal)sigma, LeadTimeSource.Actual, samples.Count);
        }
        if (catalogueDays is { } c) return new LeadTime(c, 0m, LeadTimeSource.Catalogue, samples.Count);
        if (partDays is { } p) return new LeadTime(p, 0m, LeadTimeSource.Part, samples.Count);
        return new LeadTime(defaultDays, 0m, LeadTimeSource.Default, samples.Count);
    }

    /// <summary>Design §4.1: safety stock, re-order point and order quantity for a part with use.</summary>
    public static Levels Regular(decimal daily, decimal dailySpread, LeadTime lt, decimal z, decimal unitCost, StockSettings s, decimal? packSize, int? minPacks)
    {
        var sigmaLt = (decimal)Math.Round(
            Math.Sqrt((double)(lt.Days * dailySpread * dailySpread + daily * daily * lt.Spread * lt.Spread)), 6);
        var ss = z * sigmaLt;
        var rop = daily * lt.Days + ss;

        decimal q;
        if (s.OrderingCost is { } ordering && unitCost > 0m)
        {
            var h = s.HoldingRatePercent / 100m;
            q = (decimal)Math.Sqrt((double)(2m * daily * 365m * ordering / (h * unitCost)));
        }
        else q = daily * s.OrderCoverDays;
        q = Math.Max(q, 1m);
        q = Math.Ceiling(q);
        if (packSize is > 0m)
        {
            var packs = Math.Ceiling(q / packSize.Value);
            q = packSize.Value * Math.Max(minPacks ?? 0, packs);
        }

        var reorder = Math.Ceiling(rop);
        var quantity = Math.Ceiling(q);
        return new Levels(Math.Ceiling(ss), reorder, reorder + quantity, quantity);
    }

    /// <summary>Design §4.3: a critical spare's insurance levels.</summary>
    public static Levels Insurance(int n) => new(n, n - 1, n, 1);

    /// <summary>A covered level with use keeps at least n at its minimum and n - 1 at its re-order level.</summary>
    public static Levels WithInsuranceFloor(Levels l, int n)
    {
        var reorder = Math.Max(l.Reorder, n - 1);
        return new Levels(Math.Max(l.Min, n), reorder, reorder + l.ReorderQuantity, l.ReorderQuantity);
    }

    /// <summary>Design §4.2: stop re-ordering.</summary>
    public static Levels Stop { get; } = new(0m, 0m, 0m, 0m);

    /// <summary>Design §4: exactly one kind per level, the table's rows in order; a level no row matches is New.</summary>
    public static StockKind KindOf(KindInput i)
    {
        var s = i.S;
        var d = i.Daily;
        if (i.Covered && (d == 0m || i.CountedMonths < StockSettings.MinHistoryMonths || !i.EverMoved)) return StockKind.CriticalInsurance;
        if (!i.EverMoved) return StockKind.New;
        if (!i.EverUsed && i.DaysSinceLastUseOrStart < s.SlowMovingDays) return StockKind.New;
        if (d > 0m)
        {
            if (i.CountedMonths < StockSettings.MinHistoryMonths) return StockKind.NotEnoughHistory;
            return i.MonthsWithUse < 3 ? StockKind.Sporadic : StockKind.Regular;
        }
        if (i.OnHand > 0m)
        {
            if (i.DaysSinceLastUseOrStart >= s.ObsoleteDays) return StockKind.Obsolete;
            if (i.DaysSinceLastUseOrStart >= s.SlowMovingDays) return StockKind.SlowMoving;
        }
        else if (i.DaysSinceLastUseOrStart >= s.SlowMovingDays) return StockKind.NoUse;
        return StockKind.New;
    }

    /// <summary>Design §6: average stock value and expected stock-outs a year for one level under the given levels. A level with no re-order quantity is not re-ordered.</summary>
    public static Outlook Outlook(Levels levels, decimal daily, LeadTime lt, decimal dailySpread, decimal onHand, decimal unitCost)
    {
        if (levels.ReorderQuantity <= 0m)
        {
            decimal? outs = daily > 0m ? Math.Round(Math.Min(daily * 365m / Math.Max(onHand, 1m), 12m), 1) : null;
            return new Outlook(Math.Round(onHand * unitCost, 2), outs);
        }

        var q = Math.Max(levels.ReorderQuantity, levels.Max - levels.Reorder);
        var ss = levels.Reorder - daily * lt.Days;
        var value = Math.Round((Math.Max(ss, 0m) + q / 2m) * unitCost, 2);
        if (daily <= 0m) return new Outlook(value, null);

        var sigmaLt = Math.Sqrt((double)(lt.Days * dailySpread * dailySpread + daily * daily * lt.Spread * lt.Spread));
        double miss = sigmaLt == 0 ? (ss >= 0m ? 0.0 : 1.0) : 1.0 - Phi((double)ss / sigmaLt);
        var stockouts = Math.Round(daily * 365m / q * (decimal)miss, 1);
        return new Outlook(value, stockouts);
    }
}
