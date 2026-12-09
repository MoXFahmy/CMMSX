using System.Text;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Imports;

namespace FourC.Cmms.Api.Features;

/// <summary>An e-mail's subject and bodies (HTML and plain text).</summary>
public sealed record EmailContent(string Subject, string Html, string Text);

/// <summary>Facts about a work order that e-mails mention.</summary>
/// <summary>A word in both languages, read in the language of the e-mail being written (0.21.0: the organization's names for priorities).</summary>
public sealed record LocalWords(string En, string Ar)
{
    public override string ToString() => Translator.CurrentLanguage == "ar" ? Ar : En;
}

/// <summary>0.40.0: what a permit's e-mails say: the permit, its type and work order (both languages), the reason it stopped and when it is valid until.</summary>
public sealed record PermitFacts(string Number, LocalWords Type, string WorkOrderNumber, LocalWords WorkOrderTitle, string? Reason, DateTimeOffset? ValidTo, string? TimeZone);

/// <remarks>0.28.0: the title and the place in both languages too (each recipient reads their own).</remarks>
public sealed record WorkOrderFacts(string Number, LocalWords Title, LocalWords Priority, DateOnly? DueDate, LocalWords? Place, string? Description, string? CompletionNotes,
    LocalWords? Safety = null);

/// <summary>Facts about a purchase order for internal e-mails.</summary>
public sealed record PoFacts(string Number, string? Supplier, string Total, string? RequestedBy);
/// <summary>A purchase request in an e-mail (0.16.0).</summary>
public sealed record PrFacts(string Number, string? Site, string? RequestedBy, string Lines, string? Estimate);

/// <summary>A contract that needs attention (0.17.0).</summary>
public sealed record ContractFacts(string Number, string Title, string Company, string? Site, DateOnly End, DateOnly Deadline, bool AutoRenew);

/// <summary>A purchase order as the supplier sees it.</summary>
public sealed record PoDocument(string Number, string OrderDate, string? ExpectedDate, string? DeliverTo, string? PaymentTerms, string? QuoteRef, string? Contact,
    IReadOnlyList<PoDocumentLine> Lines, IReadOnlyList<(string Label, string Value)> Totals);

public sealed record PoDocumentLine(int Number, string Description, string Quantity, string UnitPrice, string Total);

/// <summary>
/// A purchase order e-mail shaped by the order's print layout (0.23.0): the facts, supplier lines, line columns and totals the
/// layout shows, and its texts already chosen for the e-mail's language. Labels are English, translated when rendered.
/// </summary>
public sealed record PoEmailLayout(IReadOnlyList<(string Label, string? Value)> Facts, IReadOnlyList<string> SupplierLines, IReadOnlyList<string> Columns,
    IReadOnlyList<PoEmailLine> Lines, IReadOnlyList<(string Label, string Value)> Totals, string? Notes, string? Header, string? Footer, string? Terms);

/// <summary>A line of a laid-out order e-mail, every column as text (unit price is after discount when the discount column is hidden).</summary>
public sealed record PoEmailLine(int Number, string? PartNumber, string Description, string? SupplierPartNumber, string Quantity, string Unit,
    string UnitPrice, string Discount, string Total);

/// <summary>Facts about a work request that e-mails mention.</summary>
public sealed record RequestFacts(string Number, string Title, LocalWords Priority, LocalWords? Place);

/// <summary>
/// The text of every notification. One short layout: heading, a few facts, an optional paragraph, a button to the
/// record (when the server knows its own address) and a footer naming the organization. All user text is encoded.
/// </summary>
public static class EmailTemplates
{
    /// <summary>The link that confirms a new organization's owner's e-mail address (0.29.0).</summary>
    public static EmailContent ConfirmSignUp(string org, string link) => Layout(org,
        "Confirm your e-mail address for CMX", "Confirm your e-mail address",
        [("Organization", org)],
        "Select the button to confirm your e-mail address and start using CMX. The link works for 48 hours and once only. If you didn't sign up, you can ignore this e-mail.",
        link, "Confirm e-mail address", system: true);

    /// <summary>The link that lets an invited person choose their password (0.29.4).</summary>
    public static EmailContent Invitation(string org, string link) => Layout(org,
        "You're invited to CMX", "Set your password to start using CMX",
        [("Organization", org)],
        "Select the button to choose your password. The link works for 7 days and once only.",
        link, "Set your password", system: true);

    /// <summary>The link that lets someone who forgot their password choose a new one (0.29.4).</summary>
    public static EmailContent PasswordReset(string org, string link) => Layout(org,
        "Reset your CMX password", "Choose a new password",
        [("Organization", org)],
        "Select the button to choose a new password. The link works for 1 hour and once only. If you didn't ask for this, you can ignore this e-mail; your password stays the same.",
        link, "Choose a new password", system: true);

    /// <summary>A plain notice that a person's two-step sign-in changed (0.30.0): no link, no token. <paramref name="actorName"/> is the administrator who reset it.</summary>
    public static EmailContent TwoStepChanged(string org, TwoStepNotice kind, string? actorName)
    {
        var facts = new List<(string, string?)> { ("Organization", org) };
        if (kind == TwoStepNotice.ResetByAdmin) facts.Add(("Reset by", actorName));
        return kind switch
        {
            TwoStepNotice.TurnedOn => Layout(org, "Two-step sign-in was turned on for your CMX account", "Two-step sign-in is on", facts,
                "Two-step sign-in was turned on for your account. From now on, signing in needs a code from your authenticator app. If this wasn't you, contact your administrator right away.",
                null, "", system: true),
            TwoStepNotice.TurnedOff => Layout(org, "Two-step sign-in was turned off for your CMX account", "Two-step sign-in is off", facts,
                "Two-step sign-in was turned off for your account. If this wasn't you, change your password and contact your administrator right away.", null, "", system: true),
            TwoStepNotice.ResetByAdmin => Layout(org, "Your CMX two-step sign-in was reset", "Two-step sign-in was reset", facts,
                "An administrator reset two-step sign-in for your account. You may need to set it up again the next time you sign in.", null, "", system: true),
            TwoStepNotice.CodesReplaced => Layout(org, "Your CMX recovery codes were replaced", "New recovery codes", facts,
                "New recovery codes were made for your account. The old ones no longer work. If this wasn't you, contact your administrator right away.", null, "", system: true),
            TwoStepNotice.AuthenticatorReplaced => Layout(org, "Your CMX authenticator app was changed", "Authenticator app changed", facts,
                "The authenticator app for your account was changed: codes now come from the new one, and the old one no longer works. If this wasn't you, contact your administrator right away.", null, "", system: true),
            _ => Layout(org, "A passkey was added to your CMX account", "Passkey added", facts,
                "A passkey was added to your account. If this wasn't you, remove it in My account and contact your administrator right away.", null, "", system: true),
        };
    }

    /// <summary>
    /// A sign-in from a device or country the person hasn't used (0.30.0): when (the organization's time zone), which device, which country.
    /// The country's name is read in the e-mail's language. Never an address.
    /// </summary>
    public static EmailContent SignInAlert(string org, DateTimeOffset at, string? timeZone, string device, string? country, string? devicesLink)
    {
        var zone = FourC.Cmms.Core.Work.Sla.Zone(timeZone);
        var culture = Translator.CurrentLanguage == "ar" ? System.Globalization.CultureInfo.GetCultureInfo("ar-EG") : System.Globalization.CultureInfo.InvariantCulture;
        var when = $"{TimeZoneInfo.ConvertTime(at, zone).ToString("d MMM yyyy HH:mm", culture)} ({zone.Id})";
        return Layout(org, "New sign-in to your CMX account", "New sign-in to your account",
            [("Organization", org), ("Time", when), ("Device", device), ("Country", country is null ? null : SignInAlerts.CountryName(country))],
            "Your account was just signed in to from a device or country you haven't used lately. If this was you, there is nothing to do. If it wasn't, sign out the devices you don't know and change your password, then tell your administrator.",
            devicesLink, "See your devices", system: true);
    }

    /// <summary>
    /// CWorks support opened the organization (0.30.1): when (the organization's time zone), who, and why when they said. Every change they make
    /// shows in the activity log as CWorks (operator).
    /// </summary>
    public static EmailContent SupportVisitStarted(string org, string operatorName, DateTimeOffset at, string? reason, string? timeZone)
    {
        var zone = FourC.Cmms.Core.Work.Sla.Zone(timeZone);
        var culture = Translator.CurrentLanguage == "ar" ? System.Globalization.CultureInfo.GetCultureInfo("ar-EG") : System.Globalization.CultureInfo.InvariantCulture;
        var when = $"{TimeZoneInfo.ConvertTime(at, zone).ToString("d MMM yyyy HH:mm", culture)} ({zone.Id})";
        var lines = new List<string> { Translator.T($"CWorks support ({operatorName}) opened your CMX organization at {when} to help you.") };
        if (!string.IsNullOrWhiteSpace(reason)) lines.Add(Translator.T($"Reason: {reason}"));
        lines.Add(Translator.T($"Every change they make is listed in your activity log as CWorks ({operatorName})."));
        return Layout(org, "CWorks support opened your CMX organization", "CWorks support opened your CMX organization",
            [("Organization", org)], string.Join("\n", lines), null, "", system: true, paragraphTranslated: true);
    }

    /// <summary>The quarterly access review has fallen due (0.30.0): sent to the people who manage settings, once for each due date.</summary>
    public static EmailContent AccessReviewDue(string org, DateOnly dueOn, string? link) => Layout(org,
        "Your CMX access review is due", "Your access review is due",
        [("Organization", org), ("Due on", Translator.Date(dueOn))],
        "It has been three months since the last access review was signed off. Go through who can sign in and what they can reach, then sign it off.",
        link, "Open the security overview", system: true);

    /// <summary>The monthly copy of the organization's data is ready (0.30.0): sent to the administrators who see every site.</summary>
    public static EmailContent MonthlyExportReady(string org, DateOnly downloadUntil, string? link) => Layout(org,
        "Your monthly copy of CMX data is ready", "Your monthly copy of CMX data is ready",
        [("Organization", org), ("Download until", Translator.Date(downloadUntil))],
        "Your monthly copy of CMX data is ready. Download it within 7 days from Settings > Your data (you need to sign in).",
        link, "Open Your data", system: true);

    /// <summary>A subscription is about to end (0.29.4): sent to the organization's administrators.</summary>
    public static EmailContent SubscriptionReminder(string org, DateOnly endsOn, int days) => Layout(org,
        $"Your CMX subscription ends on {Translator.Date(endsOn)}", $"Your CMX subscription ends in {days} days",
        [("Organization", org), ("Ends on", Translator.Date(endsOn))],
        $"From {Translator.Date(endsOn)} you can only view and export your data, for 14 days. After that, nobody can sign in. Contact CWorks to renew.", null, "", system: true);

    /// <summary>CWorks' copy of a subscription reminder (0.29.4): always English, and it names the organization.</summary>
    public static EmailContent SubscriptionReminderCopy(string org, DateOnly endsOn, int days) => Layout("CMX",
        $"Subscription ending: {org} ends on {Translator.Date(endsOn)}", $"{org}'s CMX subscription ends in {days} days",
        [("Organization", org), ("Ends on", Translator.Date(endsOn))],
        "Its administrators have been sent the same reminder.", null, "", system: true);

    /// <summary>The link a CWorks operator uses to choose a console password and connect an authenticator app (0.29.4): a platform e-mail, always English.</summary>
    public static EmailContent OperatorSetup(string name, string link) => Layout("CMX",
        "Set up your CMX console sign-in", "Set up your sign-in to the CMX console",
        [("Name", name)],
        "Select the button to choose your password and connect an authenticator app. The link works for 24 hours and once only. If you weren't expecting this, you can ignore this e-mail.",
        link, "Set up your sign-in", system: true);

    /// <summary>
    /// The certificate of a finished client deletion (0.30.0), e-mailed by an Owner to an address typed at that moment: a platform e-mail, always English. It is
    /// provisional until the Ireland purge is marked. Copies in Ireland are said to go "within 35 days (about five weeks)", never at 30: an export copy is hidden at
    /// 30 days but its locked version goes a few days later. The purge is of the FILE copies there (attachments, logos, import uploads, export copies): the
    /// database snapshots in Ireland's vault expire on their own, by the "Database backups gone by" date, so the wording never says "the copies" alone.
    /// </summary>
    public static EmailContent DeletionCertificate(DeletionCertificates.Facts f, string link)
    {
        // The organization's own time zone, so the e-mail and the page date the same day.
        string Day(DateTimeOffset t) => Translator.Date(OrganizationTime.Today(t, f.TimeZone));
        var files = f.FilesNotDeleted > 0 ? $"{f.FilesNotDeleted} {(f.FilesNotDeleted == 1 ? "file" : "files")} could not be erased" : Day(f.LondonFilesErasedAt!.Value);
        var waiting = new List<string>();
        if (f.IrelandPurgedAt is null) waiting.Add($"the file copies kept in Ireland are still to be purged, {DeletionCertificates.IrelandWithin} of the deletion");
        if (f.FilesNotDeleted > 0) waiting.Add($"{files}");
        var paragraph = f.Final
            ? $"CWorks deleted {f.ClientName}'s data and files. The file copies kept in Ireland were purged on {Day(f.IrelandPurgedAt!.Value)}. Anyone can check this certificate with its code on the page below."
            : $"This certificate is provisional: {string.Join(", and ", waiting)}. The verify page below shows it as final once these are dealt with. Anyone can check this certificate with its code on that page.";
        return Layout("CMX", $"Certificate of deletion: {f.ClientName}", $"Certificate of deletion for {f.ClientName}",
            [("Client", f.ClientName), ("Client id", f.ClientId.ToString()), ("Created", Day(f.CreatedAt)), ("Deleted", Day(f.DeletedAt)), ("Deleted by", f.DeletedBy),
             ("Export", f.ExportUsed ? "An export was made before the deletion." : $"No export: {f.SkippedExportReason ?? "no reason recorded"}"), ("Records removed", f.RemovedText()),
             ("London files erased", files), ("London old versions gone by", Translator.Date(f.LondonVersionsGoneBy)),
             ("File copies in Ireland purged", f.IrelandPurgedAt is { } p ? Day(p) : "Not yet"), ("Database backups gone by", Translator.Date(f.DatabaseCopiesGoneBy)),
             ("Status", f.Final ? "Final" : "Provisional"), ("Verification code", f.Code)],
            paragraph, link, "Verify this certificate", system: true);
    }

    /// <summary>
    /// A 4CSQL check or import has ended (0.29.7): to the Owner who started it, a platform e-mail, always English. A check that finished passed; a
    /// failure points to the client's page for the reason (never quoted here: it can be SQL Server's own words, naming a client's record); an
    /// import stopped half-way keeps what it saved. For a client deleted since (<paramref name="clientDeleted"/>), the link opens the Deletions list.
    /// </summary>
    public static EmailContent LegacyJobEnded(string client, LegacyJobKind kind, LegacyJobStatus status, string link, bool clientDeleted = false)
    {
        var what = kind == LegacyJobKind.Check ? "check" : "import";
        var (outcome, heading, paragraph) = status switch
        {
            LegacyJobStatus.Done when kind == LegacyJobKind.Check =>
                ("passed", $"The 4CSQL check for {client} passed", "Its report is on the client's page, and the backup can be imported now."),
            LegacyJobStatus.Done => ("finished", $"The 4CSQL import into {client} finished",
                "Its report is on the client's page. The client stays in setup until you press Go live."),
            LegacyJobStatus.Stopped => ("stopped", $"The 4CSQL {what} for {client} was stopped",
                kind == LegacyJobKind.Import ? "Whatever was saved stays; run the import again to finish it." : null),
            _ => ("failed", $"The 4CSQL {what} for {client} didn't finish", "The reason is on the client's page in the console."),
        };
        if (clientDeleted)
            return Layout("CMX", $"4CSQL {what} {outcome}: {client}", heading, [("Client", client)],
                $"The client has been deleted since, with its report. The console's operator log records how the {what} ended.", link, "Open the deletions", system: true);
        return Layout("CMX", $"4CSQL {what} {outcome}: {client}", heading, [("Client", client)], paragraph, link, "Open the client", system: true);
    }

    /// <summary>
    /// A client's shadow sync has failed twice in a row (0.45.0, D17): to the operator who started it, once for each streak, a platform e-mail, always
    /// English. <paramref name="error"/> is the failed sync's own error, one of the fixed words the machine puts there (never SQL Server's own, and never
    /// the link's server, login or password); at most 300 characters are quoted anyway.
    /// </summary>
    public static EmailContent ShadowSyncFailing(string client, string? error, string consoleUrl) => Layout("CMX", $"4CSQL shadow sync is failing: {client}",
        $"The nightly copy from 4CSQL into {client} has failed twice in a row",
        [("Client", client), ("Reason", error is { Length: > 300 } ? error[..299] + "…" : error)],
        "Its people still see the last good copy. Open the client, fix the cause, then press Sync now.", consoleUrl, "Open the client", system: true);

    /// <summary>A background check or import finished (0.26.0).</summary>
    public static EmailContent ImportFinished(string org, string fileName, bool import, bool ok, IReadOnlyList<(string Label, string? Value)> lines, string? link) => Layout(org,
        ok ? (import ? $"Import finished: {fileName}" : $"Check finished: {fileName}") : (import ? $"Import failed: {fileName}" : $"Check failed: {fileName}"),
        ok ? (import ? "Your import has finished" : "Your check has finished") : (import ? "Your import didn't finish" : "Your check didn't finish"),
        lines, null, link, "Open the import");

    public static EmailContent Assigned(string org, WorkOrderFacts w, string? link, bool pm) => Layout(org,
        pm ? $"PM work {w.Number}: {w.Title}" : $"Work order {w.Number}: {w.Title}",
        pm ? "Preventive maintenance has been assigned to you" : "A work order has been assigned to you",
        [.. WorkOrderLines(w), ("Safety notes", w.Safety?.ToString())], w.Description, link, "Open the work order");

    public static EmailContent WorkOrderCompleted(string org, WorkOrderFacts w, string? link) => Layout(org,
        $"Completed: {w.Number} {w.Title}", "Work you raised has been completed",
        WorkOrderLines(w), w.CompletionNotes is { } n ? $"Work done: {n}" : null, link, "Open the work order");

    public static EmailContent RequestSubmitted(string org, RequestFacts r, string? requester, string? link) => Layout(org,
        $"New request {r.Number}: {r.Title}", "A new work request is waiting for review",
        [("Request", $"{r.Number} · {r.Title}"), ("Priority", r.Priority.ToString()), ("Where", r.Place?.ToString()), ("From", requester)], null, link, "Review the request");

    public static EmailContent RequestApproved(string org, RequestFacts r, string workOrderNumber, string? link) => Layout(org,
        $"Your request {r.Number} was approved", "Your work request was approved",
        [("Request", $"{r.Number} · {r.Title}"), ("Work order", workOrderNumber), ("Where", r.Place?.ToString())],
        "The work has been planned. You'll hear from us again when it's done.", link, "View your request");

    public static EmailContent RequestRejected(string org, RequestFacts r, string reason, string? link) => Layout(org,
        $"Your request {r.Number} was not approved", "Your work request was not approved",
        [("Request", $"{r.Number} · {r.Title}"), ("Where", r.Place?.ToString())], $"Reason: {reason}", link, "View your request");

    public static EmailContent RequestCompleted(string org, RequestFacts r, string workOrderNumber, string? notes, string? link, bool askAnswer = false) => Layout(org,
        $"Done: your request {r.Number}", askAnswer ? "The work you asked for has been done. Please accept or refuse it." : "The work you asked for has been done",
        [("Request", $"{r.Number} · {r.Title}"), ("Work order", workOrderNumber), ("Where", r.Place?.ToString()), ("Work done", notes)],
        null, link, askAnswer ? "Accept or refuse the work" : "View your request");

    public static EmailContent WorkOrderOverdue(string org, WorkOrderFacts w, string? link) => Layout(org,
        $"Overdue: work order {w.Number}", "This work is past its due time",
        [("Work order", $"{w.Number} · {w.Title}"), ("Priority", w.Priority.ToString()), ("Due", w.DueDate is { } d ? Translator.Date(d) : null), ("Where", w.Place?.ToString())],
        null, link, "Open the work order");

    public static EmailContent WorkOrderCancelled(string org, WorkOrderFacts w, LocalWords? reason, string? note, string? link, bool forRequester = false) => Layout(org,
        $"Cancelled: work order {w.Number}", forRequester ? "The work you asked for was cancelled" : "This work was cancelled",
        [("Work order", $"{w.Number} · {w.Title}"), ("Where", w.Place?.ToString()), ("Reason", reason?.ToString()), ("Note", note)], null, link,
        forRequester ? "View your request" : "Open the work order");

    public static EmailContent RequestRefused(string org, RequestFacts r, string workOrderNumber, string? byName, string? reason, string? link) => Layout(org,
        $"Refused: work order {workOrderNumber}", "The requester refused the finished work. The work order was reopened.",
        [("Request", $"{r.Number} · {r.Title}"), ("Work order", workOrderNumber), ("Where", r.Place?.ToString()), ("Refused by", byName), ("Reason", reason)],
        null, link, "Open the work order");

    public static EmailContent RequestComment(string org, RequestFacts r, string? author, string body, string? link) => Layout(org,
        $"New comment on request {r.Number}", "A new comment on the request",
        [("Request", $"{r.Number} · {r.Title}"), ("Where", r.Place?.ToString()), ("From", author), ("Comment", body)], null, link, "View the request");

    public static EmailContent PoSubmitted(string org, PoFacts po, string? link) => Layout(org,
        $"Approve purchase order {po.Number} ({po.Total})", "A purchase order is waiting for your approval",
        [("Order", po.Number), ("Supplier", po.Supplier), ("Total", po.Total), ("Requested by", po.RequestedBy)], null, link, "Review the order");

    public static EmailContent PoApprovalWaiting(string org, PoFacts po, string level, string? link) => Layout(org,
        $"Sign purchase order {po.Number} ({po.Total})", "A purchase order is waiting for your signature",
        [("Order", po.Number), ("Supplier", po.Supplier), ("Total", po.Total), ("Requested by", po.RequestedBy), ("Level", level)], null, link, "Review the order");

    public static EmailContent PoApproved(string org, PoFacts po, string? link) => Layout(org,
        $"Purchase order {po.Number} approved", "Your purchase order was approved",
        [("Order", po.Number), ("Supplier", po.Supplier), ("Total", po.Total)], "You can now send it to the supplier.", link, "Open the order");

    public static EmailContent PoRejected(string org, PoFacts po, string reason, string? link) => Layout(org,
        $"Purchase order {po.Number} returned", "Your purchase order was returned for changes",
        [("Order", po.Number), ("Supplier", po.Supplier), ("Total", po.Total)], $"Reason: {reason}", link, "Open the order");

    // ---------------- Purchase requests (0.16.0) ----------------

    private static IEnumerable<(string, string?)> PrLines(PrFacts r) =>
        [("Request", r.Number), ("Site", r.Site), ("Requested by", r.RequestedBy), ("Items", r.Lines), ("Estimate", r.Estimate)];

    /// <summary>The last day to stop an automatic renewal, or the end of a contract that doesn't renew, is near (0.17.0).</summary>
    public static EmailContent ContractAlert(string org, ContractFacts c, string? link) => Layout(org,
        c.AutoRenew ? $"Contract {c.Number} · {c.Title}: last day to stop the renewal is {Translator.Date(c.Deadline)}"
                    : $"Contract {c.Number} · {c.Title} ends on {Translator.Date(c.End)}",
        c.AutoRenew ? "This contract renews itself unless it is stopped" : "This contract is about to end",
        [("Contract", $"{c.Number} · {c.Title}"), ("Company", c.Company), ("Site", c.Site), ("Ends", Translator.Date(c.End)),
         ("Last day to stop the renewal", c.AutoRenew ? Translator.Date(c.Deadline) : null)],
        null, link, "Open the contract");

    /// <summary>A permit was suspended (0.40.0): its validity ended, a gas test failed or a person suspended it; the work on it is held.</summary>
    public static EmailContent PermitSuspended(string org, PermitFacts p, string? link) => Layout(org,
        $"Permit {p.Number} suspended", "A permit was suspended",
        [("Permit", p.Number), ("Type", p.Type.ToString()), ("Work order", $"{p.WorkOrderNumber} · {p.WorkOrderTitle}"), ("Reason", Translator.T(p.Reason)),
         ("Valid until", p.ValidTo is { } v ? When(v, p.TimeZone) : null)],
        null, link, "Open the work order");

    /// <summary>A permit ends in 30 minutes (0.40.0): sent once for each validity.</summary>
    public static EmailContent PermitEnding(string org, PermitFacts p, string? link) => Layout(org,
        $"Permit {p.Number} ends in 30 minutes", "A permit ends in 30 minutes",
        [("Permit", p.Number), ("Type", p.Type.ToString()), ("Work order", $"{p.WorkOrderNumber} · {p.WorkOrderTitle}"),
         ("Valid until", p.ValidTo is { } v ? When(v, p.TimeZone) : null)],
        "Issue the permit again before it ends, or finish the work.", link, "Open the work order");

    /// <summary>A qualification ends soon or ended (0.41.0): one sentence, already in the reader's language, as subject and heading.</summary>
    public static EmailContent QualificationNotice(string org, string sentence) => Layout(org, sentence, sentence, [], null, null, "");

    /// <summary>A tool is past its due-back time (0.41.0): one sentence, already in the reader's language, as subject and heading.</summary>
    public static EmailContent ToolOverdue(string org, string sentence) => Layout(org, sentence, sentence, [], null, null, "");

    /// <summary>A moment in the organization's time zone, in the reader's language (digits 0-9, the zone named).</summary>
    internal static string When(DateTimeOffset at, string? timeZone)
    {
        var zone = FourC.Cmms.Core.Work.Sla.Zone(timeZone);
        var culture = Translator.CurrentLanguage == "ar" ? System.Globalization.CultureInfo.GetCultureInfo("ar-EG") : System.Globalization.CultureInfo.InvariantCulture;
        return $"{TimeZoneInfo.ConvertTime(at, zone).ToString("d MMM yyyy HH:mm", culture)} ({zone.Id})";
    }

    /// <summary>
    /// A saved report or dashboard sent on its schedule (0.36.0): the name people gave it heads the e-mail, the parts come worked out for the
    /// recipient (<see cref="Dashboards.ScheduleRender"/>), and the footer says who scheduled it, with the way to stop it.
    /// </summary>
    public static EmailContent ScheduledReport(string org, string name, IEnumerable<(string Label, string? Value)> facts, string bodyHtml, string bodyText,
        string? link, string why, string? settingsLink) =>
        Layout(org, name, name, facts, null, link, "Open in CMX", bodyHtml, bodyText, why: why, settingsLink: settingsLink);

    public static EmailContent PrSubmitted(string org, PrFacts r, string? link) => Layout(org,
        $"Approve purchase request {r.Number}", "A purchase request is waiting for approval", PrLines(r), null, link, "Review the request");

    public static EmailContent PrApproved(string org, PrFacts r, string? link) => Layout(org,
        $"Purchase request {r.Number} approved", "Your purchase request was approved", PrLines(r), "Purchasing will order it.", link, "Open the request");

    public static EmailContent PrRejected(string org, PrFacts r, string reason, string? link) => Layout(org,
        $"Purchase request {r.Number} returned", "Your purchase request was returned", PrLines(r), $"Reason: {reason}", link, "Open the request");

    public static EmailContent PrOrdered(string org, PrFacts r, IReadOnlyList<string> orders, string? link) => Layout(org,
        $"Purchase request {r.Number} ordered", "Items you asked for were ordered", [.. PrLines(r), ("Orders", string.Join(", ", orders))], null, link, "Open the request");

    public static EmailContent PrReceived(string org, PrFacts r, IReadOnlyList<string> lines, string? link) => Layout(org,
        $"Items arrived for purchase request {r.Number}", "Items you asked for have arrived", PrLines(r), string.Join("\n", lines), link, "Open the request");

    public static EmailContent PartsReceived(string org, WorkOrderFacts w, string poNumber, IReadOnlyList<string> lines, string? link) => Layout(org,
        $"Parts arrived for {w.Number} {w.Title}", "Parts ordered for your job have arrived",
        [.. WorkOrderLines(w), ("Order", poNumber)], string.Join("\n", lines), link, "Open the work order");

    /// <summary>The order itself, for a supplier with no account: every line and the totals in the e-mail, no link.</summary>
    public static EmailContent PurchaseOrder(string org, PoDocument po, PoEmailLayout? layout = null)
    {
        if (layout is not null) return LaidOutPurchaseOrder(org, po.Number, layout);
        var table = new StringBuilder("<table role=\"presentation\" style=\"width:100%;border-collapse:collapse;margin:8px 0 16px;font-size:14px\">");
        var (start, end) = Translator.CurrentLanguage == "ar" ? ("right", "left") : ("left", "right");
        table.Append($"<tr style=\"background:#e9edf1\"><th align=\"{start}\" style=\"padding:6px\">#</th><th align=\"{start}\" style=\"padding:6px\">{EmailText.Html(Translator.T("Item"))}</th>"
            + $"<th align=\"{end}\" style=\"padding:6px\">{EmailText.Html(Translator.T("Qty"))}</th><th align=\"{end}\" style=\"padding:6px\">{EmailText.Html(Translator.T("Unit price"))}</th><th align=\"{end}\" style=\"padding:6px\">{EmailText.Html(Translator.T("Total"))}</th></tr>");
        var text = new StringBuilder();
        foreach (var l in po.Lines)
        {
            table.Append($"<tr><td style=\"padding:6px;border-top:1px solid #d3dae1\">{l.Number}</td><td style=\"padding:6px;border-top:1px solid #d3dae1\">{EmailText.Html(l.Description)}</td>"
                + $"<td align=\"{end}\" style=\"padding:6px;border-top:1px solid #d3dae1\">{EmailText.Html(l.Quantity)}</td><td align=\"{end}\" style=\"padding:6px;border-top:1px solid #d3dae1\">{EmailText.Html(l.UnitPrice)}</td>"
                + $"<td align=\"{end}\" style=\"padding:6px;border-top:1px solid #d3dae1\">{EmailText.Html(l.Total)}</td></tr>");
            text.AppendLine($"{l.Number}. {l.Description} — {l.Quantity} × {l.UnitPrice} = {l.Total}");
        }
        foreach (var (label, value) in po.Totals)
        {
            table.Append($"<tr><td colspan=\"4\" align=\"{end}\" style=\"padding:6px\">{EmailText.Html(label)}</td><td align=\"{end}\" style=\"padding:6px\">{EmailText.Html(value)}</td></tr>");
            text.AppendLine($"{label}: {value}");
        }
        table.Append("</table>");
        return Layout(org, $"Purchase order {po.Number} from {org}", $"Purchase order {po.Number}",
            [("Order date", po.OrderDate), ("Deliver by", po.ExpectedDate), ("Deliver to", po.DeliverTo), ("Payment terms", po.PaymentTerms),
             ("Your quote", po.QuoteRef), ("Contact", po.Contact)],
            "Please confirm the order and delivery date by replying to this e-mail.", null, "", table.ToString(), text.ToString());
    }

    /// <summary>The column headings of a laid-out order, by column key.</summary>
    private static readonly Dictionary<string, string> PoColumnTitles = new()
    {
        ["lineNumber"] = "#", ["partNumber"] = "Part no.", ["description"] = "Item", ["supplierPartNumber"] = "Your part no.", ["quantity"] = "Qty",
        ["unit"] = "Unit", ["unitPrice"] = "Unit price", ["discount"] = "Discount", ["lineTotal"] = "Total",
    };

    private static string Lines(string text) => EmailText.Html(text).Replace("\r\n", "<br>").Replace("\n", "<br>");

    private static EmailContent LaidOutPurchaseOrder(string org, string number, PoEmailLayout l)
    {
        var (start, end) = Translator.CurrentLanguage == "ar" ? ("right", "left") : ("left", "right");
        static bool Numeric(string c) => c is "quantity" or "unitPrice" or "discount" or "lineTotal";
        string Cell(PoEmailLine x, string c) => c switch
        {
            "lineNumber" => x.Number.ToString(), "partNumber" => x.PartNumber ?? "", "description" => x.Description, "supplierPartNumber" => x.SupplierPartNumber ?? "",
            "quantity" => x.Quantity, "unit" => x.Unit, "unitPrice" => x.UnitPrice, "discount" => x.Discount, _ => x.Total,
        };
        var html = new StringBuilder();
        var text = new StringBuilder();
        if (l.Header is { Length: > 0 } header) { html.Append($"<p style=\"margin:0 0 16px\">{Lines(header)}</p>"); text.AppendLine(header).AppendLine(); }
        if (l.SupplierLines.Count > 0)
        {
            html.Append($"<p style=\"margin:0 0 16px\"><strong>{EmailText.Html(Translator.T("Supplier"))}</strong><br>{string.Join("<br>", l.SupplierLines.Select(EmailText.Html))}</p>");
            text.AppendLine(Translator.T("Supplier")).AppendLine(string.Join("\n", l.SupplierLines)).AppendLine();
        }
        html.Append("<table role=\"presentation\" style=\"width:100%;border-collapse:collapse;margin:8px 0 16px;font-size:14px\"><tr style=\"background:#e9edf1\">");
        foreach (var c in l.Columns)
            html.Append($"<th align=\"{(Numeric(c) ? end : start)}\" style=\"padding:6px\">{EmailText.Html(Translator.T(PoColumnTitles[c]))}</th>");
        html.Append("</tr>");
        foreach (var x in l.Lines)
        {
            html.Append("<tr>");
            foreach (var c in l.Columns)
                html.Append($"<td align=\"{(Numeric(c) ? end : start)}\" style=\"padding:6px;border-top:1px solid #d3dae1\">{EmailText.Html(Cell(x, c))}</td>");
            html.Append("</tr>");
            text.AppendLine(string.Join(" · ", l.Columns.Select(c => Cell(x, c)).Where(v => v.Length > 0)));
        }
        foreach (var (label, value) in l.Totals)
        {
            html.Append($"<tr><td colspan=\"{Math.Max(1, l.Columns.Count - 1)}\" align=\"{end}\" style=\"padding:6px\">{EmailText.Html(label)}</td><td align=\"{end}\" style=\"padding:6px\">{EmailText.Html(value)}</td></tr>");
            text.AppendLine($"{label}: {value}");
        }
        html.Append("</table>");
        if (l.Notes is { Length: > 0 } notes)
        {
            html.Append($"<p style=\"margin:0 0 16px\"><strong>{EmailText.Html(Translator.T("Notes"))}</strong><br>{Lines(notes)}</p>");
            text.AppendLine().AppendLine($"{Translator.T("Notes")}: {notes}");
        }
        if (l.Terms is { Length: > 0 } terms)
        {
            html.Append($"<p style=\"margin:0 0 16px\"><strong>{EmailText.Html(Translator.T("Terms"))}</strong><br>{Lines(terms)}</p>");
            text.AppendLine().AppendLine(Translator.T("Terms")).AppendLine(terms);
        }
        if (l.Footer is { Length: > 0 } footer) { html.Append($"<p style=\"margin:16px 0 0;font-size:12px;color:#56636f\">{Lines(footer)}</p>"); text.AppendLine().AppendLine(footer); }
        return Layout(org, $"Purchase order {number} from {org}", $"Purchase order {number}", l.Facts,
            "Please confirm the order and delivery date by replying to this e-mail.", null, "", html.ToString(), text.ToString());
    }

    private static (string, string?)[] WorkOrderLines(WorkOrderFacts w) =>
        [("Work order", $"{w.Number} · {w.Title}"), ("Priority", w.Priority.ToString()), ("Due", w.DueDate is { } d ? Translator.Date(d) : null), ("Where", w.Place?.ToString())];

    /// <summary>
    /// Builds both bodies. Facts with no value are left out. <paramref name="system"/>: an e-mail nobody can turn off (CWorks' own platform e-mails and the
    /// client's system e-mails); no settings line. <paramref name="paragraphTranslated"/>: the caller already translated the paragraph, line by line.
    /// </summary>
    public static EmailContent Layout(string org, string subject, string heading, IEnumerable<(string Label, string? Value)> facts, string? paragraph,
        string? link, string linkText, string? extraHtml = null, string? extraText = null, bool system = false, bool paragraphTranslated = false,
        string? why = null, string? settingsLink = null)
    {
        // In the language set for this recipient (EmailOutbox): fixed words translated, people's own text left as typed.
        subject = Translator.T(subject); heading = Translator.T(heading); linkText = Translator.T(linkText);
        if (!paragraphTranslated && paragraph is not null) paragraph = Translator.T(paragraph);
        var rtl = Translator.CurrentLanguage == "ar";
        var rows = facts.Where(f => !string.IsNullOrWhiteSpace(f.Value)).Select(f => (Label: Translator.T(f.Label), Value: TranslateFixed(f.Label, f.Value))).ToList();
        // A system e-mail is one nobody can turn off (CWorks' own platform e-mails, the client's sign-up, sign-in and security notices): no settings line.
        var settings = Translator.T("Change your e-mail settings in CMX.");
        var footer = system ? org : $"{org} · {settings}";
        // 0.36.0: why the person gets it (already in their language), and a link to the settings where they can stop it.
        var footerHtml = EmailText.Html(footer);
        if (why is not null)
        {
            footerHtml = $"{EmailText.Html(org)} · {EmailText.Html(why)} "
                + (settingsLink is null ? EmailText.Html(settings) : $"<a href=\"{EmailText.Html(settingsLink)}\" style=\"color:#0b6b88\">{EmailText.Html(settings)}</a>");
            footer = $"{org} · {why}\n{settings}" + (settingsLink is null ? "" : $" {settingsLink}");
        }
        var h = new StringBuilder();
        h.Append(rtl
            ? "<!doctype html><html dir=\"rtl\" lang=\"ar\"><body dir=\"rtl\" style=\"margin:0;padding:24px;background:#f4f6f8;font-family:Segoe UI,Tahoma,Arial,sans-serif;color:#17212b;text-align:right\">"
            : "<!doctype html><html><body style=\"margin:0;padding:24px;background:#f4f6f8;font-family:Segoe UI,Arial,sans-serif;color:#17212b\">");
        h.Append("<table role=\"presentation\" width=\"100%\" style=\"max-width:600px;margin:0 auto;background:#fff;border-radius:8px;border:1px solid #d3dae1\"><tr><td style=\"padding:24px\">");
        h.Append($"<h1 style=\"font-size:20px;margin:0 0 16px\">{EmailText.Html(heading)}</h1>");
        if (rows.Count > 0)
        {
            h.Append("<table role=\"presentation\" style=\"border-collapse:collapse;margin-bottom:16px\">");
            foreach (var (label, value) in rows)
                h.Append($"<tr><td style=\"padding:{(rtl ? "4px 0 4px 16px" : "4px 16px 4px 0")};color:#56636f;vertical-align:top\">{EmailText.Html(label)}</td><td style=\"padding:4px 0\">{EmailText.Html(value)}</td></tr>");
            h.Append("</table>");
        }
        if (paragraph is { Length: > 0 }) h.Append($"<p style=\"margin:0 0 16px;white-space:pre-wrap\">{EmailText.Html(paragraph)}</p>");
        if (extraHtml is not null) h.Append(extraHtml);
        if (link is not null)
            h.Append($"<p style=\"margin:8px 0 0\"><a href=\"{EmailText.Html(link)}\" style=\"display:inline-block;background:#0b6b88;color:#fff;text-decoration:none;padding:10px 16px;border-radius:6px\">{EmailText.Html(linkText)}</a></p>");
        h.Append($"</td></tr></table><p style=\"max-width:600px;margin:12px auto 0;font-size:12px;color:#56636f\">{footerHtml}</p></body></html>");

        var t = new StringBuilder();
        t.AppendLine(heading).AppendLine();
        foreach (var (label, value) in rows) t.AppendLine($"{label}: {value}");
        if (paragraph is { Length: > 0 }) t.AppendLine().AppendLine(paragraph);
        if (extraText is not null) t.AppendLine().AppendLine(extraText);
        if (link is not null) t.AppendLine().AppendLine($"{linkText}: {link}");
        t.AppendLine().AppendLine(footer);
        return new EmailContent(EmailText.OneLine(subject), h.ToString(), t.ToString());
    }

    /// <summary>Values are shown as given: a priority already reads in the e-mail's language (<see cref="LocalWords"/>).</summary>
    private static string? TranslateFixed(string label, string? value) => value;
}
