using System.Reflection;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Inventory;

namespace FourC.Cmms.Tests;

/// <summary>0.41.0: the pure tool rules: hours, due back, charge and shortage. No database.</summary>
public class ToolRulesTests
{
    static readonly TimeZoneInfo Cairo = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
    /// <summary>A local Cairo time as an instant.</summary>
    static DateTimeOffset Local(int y, int m, int d, int h, int min, int s = 0)
    {
        var local = new DateTime(y, m, d, h, min, s, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Cairo.GetUtcOffset(local));
    }

    [Fact]
    public void Tool_hours()
    {
        // 22:00 to 02:00 local is 4 hours, across midnight.
        var night = (Local(2026, 12, 7, 22, 0), Local(2026, 12, 8, 2, 0));
        Assert.Equal(4m, ToolRules.TimeOut(night.Item1, night.Item2));
        Assert.Equal(4m, ToolRules.DefaultHours(night.Item1, night.Item2, Cairo));

        // 08:00 on day 1 to 20:00 on day 3 is 60 hours out, capped at 12 per calendar day: 3 days = 36.
        var long3 = (Local(2026, 12, 7, 8, 0), Local(2026, 12, 9, 20, 0));
        Assert.Equal(60m, ToolRules.TimeOut(long3.Item1, long3.Item2));
        Assert.Equal(36m, ToolRules.DefaultHours(long3.Item1, long3.Item2, Cairo));

        // 61 minutes rounds up to the next quarter hour.
        var start = Local(2026, 12, 7, 9, 0);
        Assert.Equal(1.25m, ToolRules.TimeOut(start, start.AddMinutes(61)));
        Assert.Equal(1m, ToolRules.TimeOut(start, start.AddMinutes(60)));
        Assert.Equal(0.25m, ToolRules.TimeOut(start, start.AddSeconds(1)));
        // Back before (or at) out: nothing.
        Assert.Equal(0m, ToolRules.TimeOut(start, start.AddMinutes(-5)));
        Assert.Equal(0m, ToolRules.TimeOut(start, start));
        Assert.Equal(0m, ToolRules.DefaultHours(start, start.AddMinutes(-5), Cairo));

        Assert.Null(ToolRules.HoursProblem(1.25m, 1.25m));
        Assert.Null(ToolRules.HoursProblem(0m, 0m));
        Assert.Equal("Hours used can't be more than the time the tool was out (1.25 h).", ToolRules.HoursProblem(1.5m, 1.25m));
        Assert.Equal("Hours used can't be more than the time the tool was out (4 h).", ToolRules.HoursProblem(4.25m, 4m));
        Assert.Equal("Hours used must be in steps of 0.25.", ToolRules.HoursProblem(1.1m, 2m));
        Assert.Equal("Hours used must be in steps of 0.25.", ToolRules.HoursProblem(-0.25m, 2m));
    }

    [Fact]
    public void Due_back()
    {
        var nine = Local(2026, 12, 7, 9, 0);
        var (due, error) = ToolRules.DueBack(nine, null, Cairo);
        Assert.Null(error);
        Assert.Equal(Local(2026, 12, 7, 23, 59), due);

        // Out at 23:59:30: the end of that day is already past, so the end of the next day.
        var late = Local(2026, 12, 7, 23, 59, 30);
        Assert.Equal(Local(2026, 12, 8, 23, 59), ToolRules.DueBack(late, null, Cairo).DueBack);

        // A time asked for is kept, within the limits.
        var asked = nine.AddDays(2);
        Assert.Equal((asked, (string?)null), ToolRules.DueBack(nine, asked, Cairo));
        Assert.Equal((nine, (string?)null), ToolRules.DueBack(nine, nine, Cairo));
        Assert.Equal((nine.AddDays(30), (string?)null), ToolRules.DueBack(nine, nine.AddDays(30), Cairo));
        Assert.Equal(ToolRules.DueBackFar, ToolRules.DueBack(nine, nine.AddDays(31), Cairo).Error);
        Assert.Equal(ToolRules.DueBackPast, ToolRules.DueBack(nine, nine.AddMinutes(-1), Cairo).Error);
    }

    [Fact]
    public void Charge_is_hours_times_rate_to_two_places()
    {
        Assert.Equal(52.50m, ToolRules.Charge(3.5m, 15.00m));
        Assert.Equal(37.50m, ToolRules.Charge(1.5m, 25m));
        Assert.Equal(0m, ToolRules.Charge(0m, 25m));
        Assert.Equal(0.04m, ToolRules.Charge(0.25m, 0.15m)); // 0.0375
        Assert.Equal(0.03m, ToolRules.Charge(0.25m, 0.10m)); // 0.025 rounds away from zero
    }

    [Fact]
    public void Shortages()
    {
        Guid megger = Guid.NewGuid(), storeA = Guid.NewGuid(), storeB = Guid.NewGuid();
        var day = new DateOnly(2026, 12, 10);
        var supply = new Dictionary<(Guid, Guid), int> { [(megger, storeA)] = 1 };
        var demand = new[] { new ToolDemand(Guid.NewGuid(), megger, storeA, day, 1), new ToolDemand(Guid.NewGuid(), megger, storeA, day, 1) };

        Assert.Equal([new ToolShortage(megger, storeA, day, 2, 1)], ToolRules.Shortages(demand, supply));

        // Different days: each day alone fits.
        var split = new[] { demand[0], demand[1] with { Day = day.AddDays(1) } };
        Assert.Empty(ToolRules.Shortages(split, supply));

        // A store with no units at all has supply 0; a different store is its own pool.
        var elsewhere = new[] { new ToolDemand(Guid.NewGuid(), megger, storeB, day, 1) };
        Assert.Equal([new ToolShortage(megger, storeB, day, 1, 0)], ToolRules.Shortages(elsewhere, supply));
        Assert.Empty(ToolRules.Shortages([], supply));
        // Enough units: nothing short.
        Assert.Empty(ToolRules.Shortages(demand, new Dictionary<(Guid, Guid), int> { [(megger, storeA)] = 2 }));
    }

    [Fact]
    public void Rule_texts_have_arabic()
    {
        const string S0 = "QZXSAMPLEA", S1 = "QZXSAMPLEB", S2 = "QZXSAMPLEC", S3 = "QZXSAMPLED", S4 = "QZXSAMPLEE";
        var texts = typeof(ToolRules).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (f.Name, Text: (string)f.GetRawConstantValue()!)).ToList();
        Assert.True(texts.Count >= 28, $"{texts.Count} texts");
        var missing = texts
            .Select(t => (t.Name, Arabic: Translator.T(string.Format(t.Text, S0, S1, S2, S3, S4), "ar")))
            .Where(t => ArabicCoverageTests.EnglishLeft(t.Arabic.Replace(S0, " ").Replace(S1, " ").Replace(S2, " ").Replace(S3, " ").Replace(S4, " ")).Count > 0)
            .Select(t => $"{t.Name}: {t.Arabic}").ToList();
        Assert.True(missing.Count == 0, string.Join("\n", missing));

        var lost = texts.Where(t => Enumerable.Range(0, 5).Any(i => t.Text.Contains($"{{{i}}}") && !Translator.T(t.Text, "ar").Contains($"{{{i}}}")))
            .Select(t => t.Name).ToList();
        Assert.True(lost.Count == 0, string.Join(", ", lost));
        var same = texts.Where(t => Translator.T(t.Text, "ar") == t.Text).Select(t => t.Name).ToList();
        Assert.True(same.Count == 0, string.Join(", ", same));
    }
}
