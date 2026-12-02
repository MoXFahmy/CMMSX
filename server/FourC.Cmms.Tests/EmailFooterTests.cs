using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Notifications;

namespace FourC.Cmms.Tests;

/// <summary>E-mails nobody can turn off (0.30.2) carry no "change your e-mail settings" line; ordinary notifications keep it. No database.</summary>
public class EmailFooterTests
{
    private const string Line = "Change your e-mail settings in CMX.";
    private const string Org = "Loop Co";
    private const string Link = "https://x.test/l";
    private static readonly DateTimeOffset At = new(2026, 3, 10, 9, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> SystemTemplates => new()
    {
        "ConfirmSignUp", "Invitation", "PasswordReset", "TwoStepChanged", "SignInAlert", "AccessReviewDue", "MonthlyExportReady", "SubscriptionReminder", "SupportVisitStarted",
    };

    private static EmailContent Build(string name) => name switch
    {
        "ConfirmSignUp" => EmailTemplates.ConfirmSignUp(Org, Link),
        "Invitation" => EmailTemplates.Invitation(Org, Link),
        "PasswordReset" => EmailTemplates.PasswordReset(Org, Link),
        "TwoStepChanged" => EmailTemplates.TwoStepChanged(Org, TwoStepNotice.TurnedOn, null),
        "SignInAlert" => EmailTemplates.SignInAlert(Org, At, "UTC", "Chrome on Windows", "EG", Link),
        "AccessReviewDue" => EmailTemplates.AccessReviewDue(Org, new DateOnly(2026, 4, 1), Link),
        "MonthlyExportReady" => EmailTemplates.MonthlyExportReady(Org, new DateOnly(2026, 4, 8), Link),
        "SubscriptionReminder" => EmailTemplates.SubscriptionReminder(Org, new DateOnly(2026, 4, 1), 30),
        "SupportVisitStarted" => EmailTemplates.SupportVisitStarted(Org, "Mona", At, "Fixing the PM plan", "UTC"),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(SystemTemplates))]
    public void System_emails_have_no_settings_line(string name)
    {
        var mail = Build(name);
        Assert.DoesNotContain(Line, mail.Text);
        Assert.DoesNotContain(Line, mail.Html);
        // The footer is the last line of the text and the closing paragraph of the HTML: it is the organization's name alone.
        Assert.EndsWith(Org, mail.Text.TrimEnd());
        Assert.EndsWith($">{Org}</p></body></html>", mail.Html);
    }

    [Fact]
    public void Ordinary_emails_keep_it()
    {
        var mail = EmailTemplates.Assigned(Org, new WorkOrderFacts("WO-1", new LocalWords("Fix pump", "Fix pump"), new LocalWords("High", "High"), null, null, null, null), Link, false);
        Assert.Contains(Line, mail.Text);
        Assert.Contains(Line, mail.Html);
    }
}
