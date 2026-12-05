using FourC.Cmms.Core.Safety;
using Xunit;

namespace FourC.Cmms.Tests;

// 0.40.0 Task 2: validity, gas tests, answers and the four-eyes rules. Pure functions, no database.
public class PermitRulesTests
{
    private static readonly DateTimeOffset Issue = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Validity()
    {
        Assert.Equal((Issue.AddHours(8), (string?)null), PermitRules.Validity(Issue, null, 8));
        Assert.Null(PermitRules.Validity(Issue, Issue.AddHours(8), 8).Error);
        Assert.Equal(Issue.AddHours(8), PermitRules.Validity(Issue, Issue.AddHours(8), 8).ValidTo);
        Assert.Equal("Valid until can't be more than 8 hours after the issue.", PermitRules.Validity(Issue, Issue.AddHours(8).AddMinutes(1), 8).Error);
        Assert.Equal("Valid until can't be in the past.", PermitRules.Validity(Issue, Issue, 8).Error);
        Assert.Equal("Valid until can't be in the past.", PermitRules.Validity(Issue, Issue.AddMinutes(-5), 8).Error);
        Assert.Null(PermitRules.Validity(Issue, Issue.AddMinutes(1), 8).Error);
    }

    private static GasValue V(string name, string unit, decimal? min, decimal? max, decimal value) => new(name, unit, min, max, value);

    [Fact]
    public void Gas_limits_are_inclusive()
    {
        Assert.Null(PermitRules.Failures([V("O₂", "%vol", 19.5m, 23.5m, 19.5m), V("O₂", "%vol", 19.5m, 23.5m, 23.5m)]));
        Assert.Equal("O₂ 19.4 %vol (limit 19.5)", PermitRules.Failures([V("O₂", "%vol", 19.5m, 23.5m, 19.4m)]));
        Assert.Equal("O₂ 23.6 %vol (limit 23.5)", PermitRules.Failures([V("O₂", "%vol", 19.5m, 23.5m, 23.6m)]));
        Assert.Null(PermitRules.Failures([V("LEL", "%LEL", null, 10m, 10m)]));
        Assert.Equal("LEL 12 %LEL (limit 10)", PermitRules.Failures([V("LEL", "%LEL", null, 10m, 12m)]));
        Assert.Null(PermitRules.Failures([V("Pressure", "bar", 1m, null, 500m)]));
        Assert.Null(PermitRules.Failures([V("Anything", "x", null, null, 999m)]));
        Assert.Equal("O₂ 19.4 %vol (limit 19.5); LEL 12 %LEL (limit 10)",
            PermitRules.Failures([V("O₂", "%vol", 19.5m, 23.5m, 19.4m), V("CO", "ppm", null, 25m, 3m), V("LEL", "%LEL", null, 10m, 12m)]));
        Assert.Equal("H₂S 10.125 ppm (limit 10)", PermitRules.Failures([V("H₂S", "ppm", null, 10m, 10.1250m)]));
        Assert.Null(PermitRules.Failures([]));
    }

    [Fact]
    public void Missing_readings()
    {
        GasReading[] limits = [new("O₂", null, "%vol", 19.5m, 23.5m), new("CO", null, "ppm", null, 25m)];
        Assert.Equal("Enter every reading: CO.", PermitRules.MissingReadings(limits, ["O₂"]));
        Assert.Equal("Enter every reading: O₂, CO.", PermitRules.MissingReadings(limits, []));
        Assert.Null(PermitRules.MissingReadings(limits, ["O₂", "CO"]));
        Assert.Null(PermitRules.MissingReadings([], []));
    }

    [Fact]
    public void Issue_gas_problem()
    {
        const string Stale = "Record a gas test taken in the last 60 minutes.";
        Assert.Equal(Stale, PermitRules.IssueGasProblem(true, null, true, null, Issue));
        Assert.Equal(Stale, PermitRules.IssueGasProblem(true, Issue.AddMinutes(-61), true, null, Issue));
        Assert.Equal(Stale, PermitRules.IssueGasProblem(true, Issue.AddMinutes(1), true, null, Issue));
        Assert.Null(PermitRules.IssueGasProblem(true, Issue.AddMinutes(-60), true, null, Issue));
        Assert.Null(PermitRules.IssueGasProblem(true, Issue, true, null, Issue));
        Assert.Equal("Gas test out of limits: LEL 12 %LEL (limit 10).", PermitRules.IssueGasProblem(true, Issue.AddMinutes(-5), false, "LEL 12 %LEL (limit 10)", Issue));
        Assert.Null(PermitRules.IssueGasProblem(false, null, false, null, Issue));
    }

    [Fact]
    public void Answers()
    {
        PermitQuestion[] qs =
        [
            new("Combustibles removed or covered within 11 m?", null),
            new("Fire extinguisher at the work?", null),
            new("Fire watch during the work and after it?", null),
        ];
        PermitAnswer[] bad = [PermitAnswer.Yes, PermitAnswer.NotApplicable, PermitAnswer.No];
        Assert.Equal("Every question must be Yes or Not applicable: Fire watch during the work and after it?", PermitRules.AnswersProblem(qs, bad));
        Assert.Equal("Answer every question.", PermitRules.AnswersProblem(qs, [PermitAnswer.Yes, PermitAnswer.Yes]));
        Assert.Null(PermitRules.AnswersProblem(qs, [PermitAnswer.Yes, PermitAnswer.NotApplicable, PermitAnswer.Yes]));
        Assert.Null(PermitRules.AnswersProblem([], []));
        // The first No is the one named.
        Assert.Contains("Fire extinguisher", PermitRules.AnswersProblem(qs, [PermitAnswer.Yes, PermitAnswer.No, PermitAnswer.No]));
    }

    [Fact]
    public void Four_eyes()
    {
        var u = Guid.NewGuid();
        Assert.False(PermitRules.MayApprove(u, u));
        Assert.True(PermitRules.MayApprove(u, Guid.NewGuid()));
        Assert.True(PermitRules.MayApprove(u, null));
        Assert.False(PermitRules.MayIssue(u, u));
        Assert.True(PermitRules.MayIssue(u, null));
        Assert.True(PermitRules.MayIssue(u, Guid.NewGuid()));
    }
}
