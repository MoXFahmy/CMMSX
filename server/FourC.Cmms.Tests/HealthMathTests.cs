using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Locations;

namespace FourC.Cmms.Tests;

/// <summary>0.37.0: the pure arithmetic behind asset health, risk and criticality. No database.</summary>
public class HealthMathTests
{
    private static readonly int[] DefaultWeights = [3, 2, 3, 2, 1, 2, 1, 1];

    [Theory]
    [InlineData(6, 12, 100)]
    [InlineData(9, 12, 70)]
    [InlineData(12, 12, 40)]
    [InlineData(15, 12, 20)]
    [InlineData(18, 12, 0)]
    [InlineData(30, 12, 0)]
    public void Age_score(double age, double life, int expected) =>
        Assert.Equal((byte)expected, HealthMath.AgeScore((decimal)age, (decimal)life));

    [Fact]
    public void Age_has_no_data_without_age_or_life()
    {
        Assert.Null(HealthMath.AgeScore(null, 12m));
        Assert.Null(HealthMath.AgeScore(5m, null));
        Assert.Null(HealthMath.AgeScore(5m, 0m));
    }

    [Theory]
    [InlineData(10, 7, 1, 50)]
    [InlineData(0, 0, 2, 60)]
    [InlineData(4, 4, 0, 100)]
    [InlineData(2, 0, 3, 0)]
    public void Pm_score(int counted, int onTime, int overdue, int expected) =>
        Assert.Equal((byte)expected, HealthMath.PmScore(counted, onTime, overdue));

    [Fact]
    public void Pm_has_no_data_when_nothing_counted_and_nothing_overdue() =>
        Assert.Null(HealthMath.PmScore(0, 0, 0));

    [Fact]
    public void Pm_score_rounds_a_half_away_from_zero() =>
        Assert.Equal((byte)13, HealthMath.PmScore(8, 1, 0)); // 100 x 1 / 8 = 12.5: 13, not the 12 that rounding to even would give

    [Theory]
    [InlineData(4, 3, 1, 30)]
    [InlineData(0, 0, 0, 100)]
    [InlineData(2, 1, 1, 70)]
    [InlineData(8, 5, 3, 0)]
    public void Breakdowns_score(int n, int last, int prev, int expected) =>
        Assert.Equal((byte)expected, HealthMath.BreakdownsScore(n, last, prev));

    [Theory]
    [InlineData(3, 1, 1, 40)]
    [InlineData(2, 0, 0, 100)]
    public void Readings_score(int points, int alarms, int alerts, int expected) =>
        Assert.Equal((byte)expected, HealthMath.ReadingsScore(points, alarms, alerts));

    [Fact]
    public void Readings_have_no_data_without_points() => Assert.Null(HealthMath.ReadingsScore(0, 0, 0));

    [Theory]
    [InlineData(2, 1, 60)]
    [InlineData(0, 0, 100)]
    [InlineData(7, 3, 0)]
    public void Backlog_score(int open, int old, int expected) =>
        Assert.Equal((byte)expected, HealthMath.BacklogScore(open, old));

    [Theory]
    [InlineData(1000, 35, 65)]
    [InlineData(1000, 0, 100)]
    [InlineData(100, 50, 0)]
    public void Downtime_score(double planned, double down, int expected) =>
        Assert.Equal((byte)expected, HealthMath.DowntimeScore(planned, down));

    [Fact]
    public void Downtime_has_no_data_without_planned_hours() => Assert.Null(HealthMath.DowntimeScore(0, 0));

    [Theory]
    [InlineData(1500, 1000, 75)]
    [InlineData(500, 1000, 100)]
    [InlineData(3000, 1000, 0)]
    public void Cost_score(int c1, int c0, int expected) =>
        Assert.Equal((byte)expected, HealthMath.CostScore(c1, c0));

    [Fact]
    public void Cost_has_no_data_without_a_baseline() => Assert.Null(HealthMath.CostScore(100m, 0m));

    [Theory]
    [InlineData(9, 1, 80)]
    [InlineData(1, 1, 0)]
    public void Steps_score(int ok, int notOk, int expected) =>
        Assert.Equal((byte)expected, HealthMath.StepsScore(ok, notOk));

    [Fact]
    public void Steps_have_no_data_without_answers() => Assert.Null(HealthMath.StepsScore(0, 0));

    [Fact]
    public void Keys_are_in_the_agreed_order() =>
        Assert.Equal(["age", "pm", "breakdowns", "readings", "backlog", "downtime", "cost", "steps"], HealthKeys.All);

    [Fact]
    public void Combine_weights_the_scores_and_ranks_the_losses()
    {
        byte?[] scores = [70, 50, 30, null, 60, 65, 75, 80];
        var r = HealthMath.Combine(scores, DefaultWeights);
        Assert.Equal((byte)57, r.Health);
        Assert.Equal(7, r.Losses.Count);
        Assert.DoesNotContain(r.Losses, l => l.Key == "readings");
        Assert.Equal("breakdowns", r.Losses[0].Key);
        Assert.Equal(16.15, r.Losses[0].PointsLost, 2);
        Assert.Equal(42.69, r.Losses.Sum(l => l.PointsLost), 2);
        Assert.Equal(r.Losses.OrderByDescending(l => l.PointsLost).Select(l => l.Key), r.Losses.Select(l => l.Key));
    }

    [Fact]
    public void Combine_with_no_data_has_no_health()
    {
        var r = HealthMath.Combine(new byte?[8], DefaultWeights);
        Assert.Null(r.Health);
        Assert.Empty(r.Losses);
    }

    [Fact]
    public void Combine_ignores_contributors_with_weight_zero()
    {
        byte?[] scores = [70, 50, 30, null, 60, 65, 75, 80];
        var r = HealthMath.Combine(scores, [0, 0, 0, 0, 0, 0, 0, 1]);
        Assert.Equal((byte)80, r.Health);
        Assert.Single(r.Losses);
        Assert.Equal("steps", r.Losses[0].Key);
    }

    [Fact]
    public void Combine_refuses_a_wrong_number_of_weights() =>
        Assert.Throws<ArgumentException>(() => HealthMath.Combine(new byte?[8], [1, 2, 3]));

    [Theory]
    [InlineData(100, 1)]
    [InlineData(80, 1)]
    [InlineData(79, 2)]
    [InlineData(40, 3)]
    [InlineData(39, 4)]
    [InlineData(19, 5)]
    public void Likelihood_from_health(int health, int expected) =>
        Assert.Equal((byte)expected, HealthMath.LikelihoodFromHealth((byte)health));

    [Fact]
    public void Likelihood_from_no_health_is_null() => Assert.Null(HealthMath.LikelihoodFromHealth(null));

    [Theory]
    [InlineData(80, "good")]
    [InlineData(79, "fair")]
    [InlineData(60, "fair")]
    [InlineData(59, "poor")]
    [InlineData(39, "veryPoor")]
    [InlineData(19, "failing")]
    public void Health_band(int health, string expected) => Assert.Equal(expected, HealthMath.HealthBand((byte)health));

    [Theory]
    [InlineData(4, "low")]
    [InlineData(5, "medium")]
    [InlineData(9, "medium")]
    [InlineData(10, "high")]
    [InlineData(14, "high")]
    [InlineData(15, "veryHigh")]
    public void Risk_band(int risk, string expected) => Assert.Equal(expected, HealthMath.RiskBand(risk));

    [Fact]
    public void Risk_is_consequence_times_likelihood()
    {
        Assert.Equal((byte)12, HealthMath.Risk(4, 3));
        Assert.Null(HealthMath.Risk(4, null));
    }

    [Theory]
    [InlineData(5, 1, Criticality.Medium)]
    [InlineData(3, 3, Criticality.Medium)]
    [InlineData(2, 5, Criticality.High)]
    [InlineData(4, 4, Criticality.Critical)]
    [InlineData(1, 4, Criticality.Low)]
    [InlineData(5, 5, Criticality.Critical)]
    public void Default_matrix_cells(int consequence, int likelihood, Criticality expected)
    {
        Assert.Equal(25, CriticalityMatrix.Default.Count);
        Assert.Equal(expected, CriticalityMatrix.LevelOf(CriticalityMatrix.Default, (byte)consequence, (byte)likelihood));
    }

    [Fact]
    public void Matrix_validity()
    {
        Assert.True(CriticalityMatrix.IsValid(CriticalityMatrix.Default));
        Assert.False(CriticalityMatrix.IsValid(null));
        Assert.False(CriticalityMatrix.IsValid(CriticalityMatrix.Default.Take(24).ToList()));
        Assert.False(CriticalityMatrix.IsValid(CriticalityMatrix.Default.Select((c, i) => i == 3 ? (Criticality)9 : c).ToList()));
    }

    [Fact]
    public void Assessed_asset_takes_its_highest_consequence()
    {
        var a = new Asset { AssetNumber = "A1", Name = "A", ProductionConsequence = 4, SafetyConsequence = 2, FailureLikelihood = 3, Criticality = Criticality.Low };
        Assert.True(Consequence.IsAssessed(a));
        Assert.Equal((byte)4, Consequence.Of(a));
    }

    [Fact]
    public void Unassessed_asset_follows_its_level()
    {
        var a = new Asset { AssetNumber = "A1", Name = "A", FailureLikelihood = 3, Criticality = Criticality.High };
        Assert.False(Consequence.IsAssessed(a));
        Assert.Equal((byte)4, Consequence.Of(a));
        Assert.False(Consequence.IsAssessed(new Asset { AssetNumber = "A1", Name = "A", SafetyConsequence = 3 }));
    }

    [Theory]
    [InlineData(Criticality.Low, 2)]
    [InlineData(Criticality.Medium, 3)]
    [InlineData(Criticality.High, 4)]
    [InlineData(Criticality.Critical, 5)]
    public void Consequence_from_level(Criticality c, int expected) => Assert.Equal((byte)expected, Consequence.FromLevel(c));

    [Fact]
    public void Effective_age_counts_years_since_commissioning_and_adjustment()
    {
        var today = new DateOnly(2026, 6, 1);
        var on = new DateOnly(2016, 6, 1);
        Assert.Equal(7.0m, HealthMath.EffectiveAge(on, -3m, today));
        Assert.Equal(0m, HealthMath.EffectiveAge(on, -20m, today));
        Assert.Null(HealthMath.EffectiveAge(null, null, today));
    }

    [Fact]
    public void End_of_life_is_today_plus_the_years_left()
    {
        var today = new DateOnly(2026, 6, 1);
        Assert.Equal(today.AddDays(1096), HealthMath.EndOfLife(7m, 10m, today)); // 3 x 365.25 = 1095.75
        Assert.Null(HealthMath.EndOfLife(null, 10m, today));
        Assert.Null(HealthMath.EndOfLife(7m, null, today));
    }

    [Fact]
    public void End_of_life_is_null_when_expected_life_is_zero_or_less()
    {
        // 0.38.0 (R28): a life of 0 or less is no life, not "at the end of its life today"; the data-quality queue already counts it as missing.
        var today = new DateOnly(2026, 6, 1);
        Assert.Null(HealthMath.EndOfLife(5m, 0m, today));
        Assert.Null(HealthMath.EndOfLife(5m, -1m, today));
    }

    [Fact]
    public void Mrr_prefers_replacement_cost_then_purchase_price()
    {
        Assert.Equal((10.0m, "replacement"), HealthMath.Mrr(15000m, 150000m, null));
        Assert.Equal((15.0m, "purchase"), HealthMath.Mrr(15000m, null, 100000m));
        Assert.Equal(((decimal?)null, (string?)null), HealthMath.Mrr(15000m, null, null));
        Assert.Equal(((decimal?)null, (string?)null), HealthMath.Mrr(15000m, 0m, null));
    }
}
