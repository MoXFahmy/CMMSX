using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Background job: sends queued e-mails (the outbox) for every organization, retrying failures after 1, 5, 30 and 120
/// minutes and giving up after the fifth. Rows are claimed before sending, so two app instances never send one twice.
/// </summary>
public sealed class EmailSenderService(IServiceScopeFactory scopes, IOptions<EmailOptions> options, ILogger<EmailSenderService> log) : BackgroundService
{
    private const int BatchSize = 20;
    private const int MaxAttempts = 5;
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(120)];
    private static readonly TimeSpan ClaimFor = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan KeepSent = TimeSpan.FromDays(90);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var o = options.Value;
        if (!o.Available || !o.AutoSend) return;
        var interval = TimeSpan.FromSeconds(Math.Max(1, o.PollSeconds));
        while (!stop.IsCancellationRequested)
        {
            // Keep going while there's a backlog, with a short pause between batches so the mail service isn't hammered.
            try { await SendBacklogAsync(() => RunOnceAsync(ct: stop), BatchSize, () => Task.Delay(TimeSpan.FromSeconds(Math.Max(0, o.BacklogPauseSeconds)), stop)); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogError("E-mail sender run failed ({Error}) {StackTrace}", ex.GetType().Name, ex.StackTrace); } // only shutdown ends the loop
            try { await Task.Delay(interval, stop); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Runs batches until one comes back short of a full batch, pausing between full ones.</summary>
    public static async Task SendBacklogAsync(Func<Task<int>> runOnce, int batchSize, Func<Task> pause)
    {
        while (await runOnce() == batchSize) await pause();
    }

    /// <summary>Sends up to one batch of due e-mails; returns how many were sent. <paramref name="now"/> lets tests move the clock.</summary>
    public async Task<int> RunOnceAsync(DateTimeOffset? now = null, CancellationToken ct = default)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        using var scope = scopes.CreateScope();
        var sender = scope.ServiceProvider.GetService<IEmailSender>();
        if (sender is null) return 0;
        await using var db = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(null));
        var all = db.OutboundEmails.IgnoreQueryFilters();

        var ids = await all.Where(e => e.Status == EmailStatus.Pending && e.NextAttemptAt <= at && (e.LockedUntil == null || e.LockedUntil < at))
            .OrderBy(e => e.NextAttemptAt).ThenBy(e => e.CreatedAt).Select(e => e.Id).Take(BatchSize).ToListAsync(ct);
        var sent = 0;
        if (ids.Count > 0)
        {
            // Claim: only rows nobody else claimed meanwhile get this run's marker (a lock time unique to this run).
            var claim = at + ClaimFor + TimeSpan.FromTicks(Random.Shared.Next(1, 10_000_000));
            await all.Where(e => ids.Contains(e.Id) && e.Status == EmailStatus.Pending && (e.LockedUntil == null || e.LockedUntil < at))
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.LockedUntil, claim), ct);
            // In the order they were queued, so e-mails about the same record never arrive swapped.
            var rows = await all.Where(e => ids.Contains(e.Id) && e.LockedUntil == claim).OrderBy(e => e.NextAttemptAt).ThenBy(e => e.CreatedAt).ToListAsync(ct);
            var budget = System.Diagnostics.Stopwatch.StartNew();
            var tenantIds = rows.Select(r => r.TenantId).Distinct().ToList();
            var orgs = await db.Tenants.Where(t => tenantIds.Contains(t.Id)).Select(t => new { t.Id, t.Name, t.Practice }).ToListAsync(ct);
            var orgNames = orgs.ToDictionary(t => t.Id, t => t.Name);
            var practice = orgs.Where(t => t.Practice).Select(t => t.Id).ToHashSet();
            // The files of the claimed e-mails, loaded once (a plain e-mail has none).
            var rowIds = rows.Select(r => r.Id).ToList();
            var files = (await db.OutboundEmailAttachments.AsNoTracking().Where(a => rowIds.Contains(a.OutboundEmailId)).OrderBy(a => a.Id).ToListAsync(ct))
                .ToLookup(a => a.OutboundEmailId, a => new EmailAttachment(a.FileName, a.ContentType, a.Content));
            var o = options.Value;
            var protection = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>();
            foreach (var row in rows)
            {
                // A slow mail service must not outlast the claim, or another instance could claim and send these too:
                // stop well before it expires and hand the rest back.
                if (budget.Elapsed.TotalSeconds > o.BatchTimeLimitSeconds)
                {
                    foreach (var rest in rows.Where(r => r.LockedUntil == claim)) rest.LockedUntil = null; // not started yet
                    await db.SaveChangesAsync(ct);
                    break;
                }
                row.Attempts++;
                row.LockedUntil = null;
                // A practice copy sends nothing (D20): what was queued before it was marked is failed, never sent.
                if (practice.Contains(row.TenantId))
                {
                    row.Status = EmailStatus.Failed;
                    row.LastError = EmailOutbox.PracticeNotSent;
                    ForgetKeyText(row);
                    await db.SaveChangesAsync(ct);
                    continue;
                }
                try
                {
                    // A platform e-mail (0.29.4) belongs to no organization: it is from CMX itself.
                    var fromName = row.TenantId == Guid.Empty ? "CMX" : EmailText.SenderName(row.FromName ?? orgNames.GetValueOrDefault(row.TenantId), o.FromName);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, o.SendTimeoutSeconds)));
                    // A link e-mail holds a slot where its token goes (0.30.0): the token is put into a copy, never into the stored row.
                    var (html, text) = (row.HtmlBody, row.TextBody);
                    if (row.ProtectedToken is not null)
                    {
                        var token = LinkMail.Unprotect(protection, row.ProtectedToken);
                        (html, text) = (LinkMail.Fill(html, token), LinkMail.Fill(text, token));
                    }
                    else if (html.Contains(LinkMail.TokenSlot) || text.Contains(LinkMail.TokenSlot))
                        throw new InvalidOperationException("The link's token is gone, so the e-mail can't be sent.");
                    await sender.SendAsync(new EmailMessage(row.ToAddress, row.ToName, o.From!, fromName, row.ReplyTo, row.Subject, html, text,
                        files[row.Id].ToList() is { Count: > 0 } mine ? mine : null), timeout.Token);
                    row.Status = EmailStatus.Sent;
                    row.SentAt = DateTimeOffset.UtcNow;
                    row.LastError = null;
                    ForgetKeyText(row);
                    sent++;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) // a timeout is a failed attempt; only shutdown stops the batch
                {
                    row.LastError = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
                    if (row.Attempts >= MaxAttempts)
                    {
                        row.Status = EmailStatus.Failed;
                        ForgetKeyText(row);
                    }
                    else row.NextAttemptAt = at + RetryDelays[Math.Min(row.Attempts, RetryDelays.Length) - 1];
                    // Ids only: neither the address nor the error text (which can name it) goes to the log; the row keeps the error.
                    log.LogWarning("E-mail {Id} of organization {Tenant} failed (attempt {Attempt}): {Error}", row.Id, row.TenantId, row.Attempts, ex.GetType().Name);
                }
                await db.SaveChangesAsync(ct);
            }
        }
        var cutoff = at - KeepSent;
        await all.Where(e => e.Status == EmailStatus.Sent && e.SentAt < cutoff).ExecuteDeleteAsync(ct);
        return sent;
    }

    /// <summary>
    /// A link e-mail (an invitation, a reset, the sign-up confirmation, a console setup link) is a key to an account: once its e-mail is sent,
    /// or has failed for good, its protected token is forgotten (0.30.0). The stored text only ever held the slot, so the row and its text stay
    /// as the record that it was sent.
    /// </summary>
    private static void ForgetKeyText(OutboundEmail row)
    {
        // A deletion certificate goes to an address typed once (0.30.0): it lives in this row until the e-mail is sent or has failed for good, then not at all
        // (and the error, which can quote it, goes too).
        if (row.EventKey == DeletionCertificates.EmailKey)
        {
            row.ToAddress = ""; row.ToName = null; row.ReplyTo = null;
            if (row.LastError is not null) row.LastError = "The e-mail could not be sent.";
        }
        if (!LinkMail.IsLinkKey(row.EventKey)) return;
        row.ProtectedToken = null;
        // A row queued before 0.30.0 (or by a 0.29.x task during the deploy) holds its raw token in the text: not kept either.
        if (!row.HtmlBody.Contains(LinkMail.TokenSlot) && !row.TextBody.Contains(LinkMail.TokenSlot)) { row.HtmlBody = ""; row.TextBody = ""; }
    }
}
