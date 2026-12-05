using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Pm;

namespace FourC.Cmms.Tests;

/// <summary>0.39.0: RPN bands, occurrence suggestion, PM-interval scaling and PM review rules, no database.</summary>
public class FmeaMathTests
{
    [Fact]
    public void Rpn_and_bands()
    {
        Assert.Equal(252, FmeaMath.Rpn(9, 7, 4));
        Assert.Equal(RpnBand.High, FmeaMath.Band(200));
        Assert.Equal(RpnBand.Medium, FmeaMath.Band(199));
        Assert.Equal(RpnBand.Medium, FmeaMath.Band(100));
        Assert.Equal(RpnBand.Low, FmeaMath.Band(99));
        Assert.True(FmeaMath.Severe(9));
        Assert.False(FmeaMath.Severe(8));
    }

    [Theory]
    [InlineData(9, 8, true, 7)]
    [InlineData(1, 30, true, 3)]
    [InlineData(0, 5, true, 2)]
    [InlineData(24, 2, true, 10)]
    [InlineData(5, 0, true, null)]
    [InlineData(5, 5, false, null)]
    [InlineData(12, 1, true, 10)]
    [InlineData(6, 1, true, 9)]
    [InlineData(3, 1, true, 8)]
    [InlineData(1, 1, true, 7)]
    [InlineData(1, 2, true, 6)]
    [InlineData(1, 5, true, 5)]
    [InlineData(1, 10, true, 4)]
    [InlineData(1, 11, true, 3)]
    public void Suggested_occurrence_pins(int breakdowns, int assets, bool linked, int? expected)
        => Assert.Equal(expected, FmeaMath.SuggestedOccurrence(breakdowns, assets, linked));

    [Fact]
    public void Per_asset_year()
    {
        Assert.Equal(1.125m, FmeaMath.PerAssetYear(9, 8));
        Assert.Null(FmeaMath.PerAssetYear(3, 0));
    }

    [Theory]
    [InlineData(1, FrequencyUnit.Month, 0.5, 15, FrequencyUnit.Day)]
    [InlineData(1, FrequencyUnit.Month, 1.5, 45, FrequencyUnit.Day)]
    [InlineData(3, FrequencyUnit.Month, 0.5, 45, FrequencyUnit.Day)]
    [InlineData(3, FrequencyUnit.Month, 1.5, 135, FrequencyUnit.Day)]
    [InlineData(2, FrequencyUnit.Week, 0.5, 1, FrequencyUnit.Week)]
    [InlineData(2, FrequencyUnit.Week, 1.5, 3, FrequencyUnit.Week)]
    [InlineData(1, FrequencyUnit.Year, 0.5, 183, FrequencyUnit.Day)]
    [InlineData(1, FrequencyUnit.Year, 1.5, 548, FrequencyUnit.Day)]
    [InlineData(1, FrequencyUnit.Day, 0.5, null, null)]
    [InlineData(4, FrequencyUnit.Year, 1.5, 5, FrequencyUnit.Year)]
    [InlineData(5, FrequencyUnit.Year, 1.5, null, null)]
    [InlineData(3, FrequencyUnit.Year, 1.5, 55, FrequencyUnit.Month)]
    [InlineData(25, FrequencyUnit.Month, 1.5, 38, FrequencyUnit.Month)]
    [InlineData(2, FrequencyUnit.Month, 0.5, 1, FrequencyUnit.Month)]
    [InlineData(6, FrequencyUnit.Week, 0.5, 3, FrequencyUnit.Week)]
    public void Scaled_interval_pins(int frequency, FrequencyUnit unit, double factor, int? expectedFrequency, FrequencyUnit? expectedUnit)
    {
        var result = FmeaMath.Scaled(frequency, unit, (decimal)factor);
        if (expectedFrequency is null)
        {
            Assert.Null(result);
            return;
        }
        Assert.Equal(new FmeaMath.Interval(expectedFrequency.Value, expectedUnit!.Value), result);
    }

    [Theory]
    [InlineData(1, 0, 0, 1, 0, 3, false, false, ReviewSuggestion.TooNew)]
    [InlineData(6, 2, 2, 8, 0, 2, false, false, ReviewSuggestion.GetDone)]
    [InlineData(8, 2, 0, 10, 0, 2, false, false, ReviewSuggestion.Shorten)]
    [InlineData(11, 1, 0, 12, 0, 3, false, false, ReviewSuggestion.Shorten)]
    [InlineData(9, 1, 0, 10, 0, 0, false, false, ReviewSuggestion.Lengthen)]
    [InlineData(4, 0, 0, 4, 0, 0, false, false, ReviewSuggestion.Lengthen)]
    [InlineData(3, 0, 0, 3, 0, 0, false, false, ReviewSuggestion.None)]
    [InlineData(9, 1, 0, 10, 1, 0, false, false, ReviewSuggestion.None)]
    [InlineData(9, 1, 0, 10, 0, 1, false, false, ReviewSuggestion.None)]
    [InlineData(9, 1, 0, 10, 0, 0, true, false, ReviewSuggestion.None)]
    [InlineData(9, 1, 0, 10, 0, 0, false, true, ReviewSuggestion.None)]
    [InlineData(8, 1, 1, 9, 0, 0, false, false, ReviewSuggestion.None)]
    public void Review_rules(int onTime, int late, int missed, int completed, int findings, int linked, bool critical, bool severe, ReviewSuggestion expected)
        => Assert.Equal(expected, FmeaMath.Review(new ReviewFacts(onTime, late, missed, completed, findings, linked, critical, severe)));
}
