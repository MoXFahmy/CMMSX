using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Platform;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The first console operator (0.29.4). A deploy setting, <c>Operator:BootstrapEmail</c>, names one address; at start-up, after the
/// migrations, CMX makes that address an Owner and e-mails it a 24-hour setup link. Once any operator has finished setting up, the setting
/// does nothing. A link that ran out unused is replaced at the next start, so a missed first e-mail isn't a dead end.
/// </summary>
public static class OperatorBootstrap
{
    public const string Setting = "Operator:BootstrapEmail";

    /// <summary>
    /// Does nothing when an operator has finished setting up or the setting is empty. With no operator at all: creates the Owner and sends the
    /// link. With only that address's unfinished operator, whose link has run out: sends a fresh one. Otherwise nothing. Servers starting
    /// together take turns (the decision and the save are one transaction holding the operators table), so one link is sent, not one per server.
    /// </summary>
    public static async Task RunAsync(IServiceProvider sp, DateTimeOffset now, CancellationToken ct)
    {
        await using var scope = sp.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var log = services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(OperatorBootstrap));
        var email = services.GetRequiredService<IConfiguration>()[Setting]?.Trim();
        if (string.IsNullOrEmpty(email)) return;
        await using var db = OperatorAuth.PlatformDb(services);
        if (await db.Operators.AnyAsync(o => o.TotpConfirmedAt != null, ct)) return;
        // No address in these lines (ids only): the setting is named instead.
        if (!EmailText.IsAddress(email))
        {
            log.LogWarning("{Setting} is not an e-mail address, so no console operator was created.", Setting);
            return;
        }
        if (!services.GetRequiredService<EmailOutbox>().Available)
        {
            log.LogWarning("{Setting} is set, but this server can't send e-mail (Email:Provider and Email:From), so the first console operator is created when it can.", Setting);
            return;
        }

        var normalized = email.ToUpperInvariant();
        var sent = await db.InTransactionAsync(async tk =>
        {
            await db.Database.ExecuteSqlRawAsync("SELECT Id FROM Operators WITH (UPDLOCK, HOLDLOCK)", tk);
            db.ChangeTracker.Clear();
            var operators = await db.Operators.ToListAsync(tk);
            Operator op;
            if (operators.Count == 0)
            {
                op = new Operator { Email = email, NormalizedEmail = normalized, FullName = email.Split('@')[0], Role = OperatorRole.Owner, CreatedAt = now };
                db.Operators.Add(op);
            }
            else if (operators is [var only] && only.NormalizedEmail == normalized && only.IsActive && only.TotpConfirmedAt is null && !(only.SetupTokenExpires > now))
                op = only;
            else
                return (Guid?)null;
            await OperatorAuth.SendSetupLinkAsync(db, op, now, services, tk);
            await db.SaveChangesAsync(tk);
            return op.Id;
        }, ct);
        if (sent is { } id) log.LogInformation("OperatorBootstrapSent {OperatorId}", id);
    }
}
