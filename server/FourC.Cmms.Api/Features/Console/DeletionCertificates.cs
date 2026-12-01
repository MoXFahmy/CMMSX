using System.Text.Json;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Platform;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The certificate of a finished client deletion (0.30.0): what was deleted and when, with a verification code anyone can check on the public
/// verify page (<see cref="TrustEndpoints"/>). The code is set when the deletion completes (<see cref="ClientDeletionWorker"/>); a record from before
/// 0.30.0 gets one the first time its certificate is opened. The date of the deletion is <c>CompletedAt</c> (when the data went), not the day it was asked
/// for. It is <b>provisional</b> until the Ireland purge is marked, then final. The console reads these (any operator) and an Owner e-mails one to an address
/// typed at that moment, which is kept only until that e-mail is sent. Nothing here is about one organization's data: the deletion record is platform data
/// (no tenant), read through the platform context.
/// </summary>
public static class DeletionCertificates
{
    public const string EmailKey = "deletion.certificate";
    public const string EmailedAction = "EmailedDeletionCertificate";
    public const string NotFinished = "The deletion hasn't finished yet.";
    public const string NeedAddress = "Type a valid e-mail address.";
    public const string EmailOff = "E-mail isn't set up on this server.";

    public sealed record EmailRequest(string? To);

    /// <summary>
    /// Final means the Ireland purge is marked and no file was left behind (R67): files the storage refused to delete are never retried, so a
    /// certificate that said they were erased would be false. Used by the certificate, the e-mail and the public verify answer alike.
    /// </summary>
    public static bool IsFinal(DateTimeOffset? irelandPurgedAt, int filesNotDeleted) => irelandPurgedAt is not null && filesNotDeleted == 0;

    /// <summary>One certificate's facts, built once from the record so the page, the e-mail and anything else can't drift apart.</summary>
    public sealed record Facts(string Code, bool Final, string ClientName, Guid ClientId, DateTimeOffset CreatedAt, DateTimeOffset DeletedAt, string DeletedBy,
        JsonElement Counts, bool ExportUsed, string? SkippedExportReason, DateTimeOffset? LondonFilesErasedAt, int FilesNotDeleted, DateOnly LondonVersionsGoneBy,
        DateTimeOffset? IrelandPurgedAt, DateOnly DatabaseCopiesGoneBy, string TimeZone)
    {
        public static Facts Of(ClientDeletion d, string code) => new(code, IsFinal(d.IrelandPurgedAt, d.FilesNotDeleted), d.ClientName, d.ClientId, d.ClientCreatedAt, d.CompletedAt!.Value, "CWorks",
            JsonSerializer.Deserialize<JsonElement>(d.Counts), d.ExportId is not null, d.SkippedExportReason, d.FilesNotDeleted == 0 ? d.CompletedAt : null, d.FilesNotDeleted,
            d.LondonFileVersionsGoneBy, d.IrelandPurgedAt, d.DatabaseCopiesGoneBy, d.TimeZone ?? "UTC");

        /// <summary>The records removed, biggest first, "12 assets, 3 parts"; kinds with none are left out.</summary>
        public string RemovedText()
        {
            var kinds = Counts.ValueKind == JsonValueKind.Object ? Counts.EnumerateObject().Where(p => p.Value.GetInt64() > 0).OrderByDescending(p => p.Value.GetInt64()).ThenBy(p => p.Name, StringComparer.Ordinal).ToList() : [];
            return kinds.Count == 0 ? "None" : string.Join(", ", kinds.Select(p => $"{p.Value.GetInt64():N0} {p.Name}"));
        }
    }

    /// <summary>Copies in Ireland go at about day 35 (an export copy is hidden at day 30, its locked version a few days later): never say 30.</summary>
    public const string IrelandWithin = "within 35 days (about five weeks)";

    public static void Map(RouteGroupBuilder console)
    {
        console.MapGet("/deletions/{id:guid}/certificate", CertificateAsync);
        console.MapPost("/deletions/{id:guid}/certificate/email", EmailAsync).RequireAuthorization(OperatorAuth.OwnerPolicy);
    }

    /// <summary>A finished deletion's code: the one kept, or (an older record) a new one kept now. Two opens at once end with the same code.</summary>
    internal static async Task<string> CodeAsync(CmmsDbContext db, Guid id, string? current, CancellationToken ct)
    {
        if (current is not null) return current;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var candidate = VerificationCodes.New();
            try
            {
                // Only a record still without a code takes it: an open that came second changes nothing and reads the first one's.
                if (await db.ClientDeletions.Where(x => x.Id == id && x.CertificateCode == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.CertificateCode, candidate), ct) == 1)
                    return candidate;
            }
            catch (Exception e) when (IsUniqueViolation(e)) { continue; } // the same code was drawn for another record: draw again
            if (await db.ClientDeletions.AsNoTracking().Where(x => x.Id == id).Select(x => x.CertificateCode).FirstOrDefaultAsync(ct) is { } kept) return kept;
        }
        throw new InvalidOperationException("A certificate code could not be kept.");
    }

    private static bool IsUniqueViolation(Exception e) =>
        e is SqlException { Number: 2601 or 2627 } || e.InnerException is SqlException { Number: 2601 or 2627 };

    private static async Task<(ClientDeletion? Record, IResult? Refusal)> FinishedAsync(CmmsDbContext db, Guid id, CancellationToken ct)
    {
        var d = await db.ClientDeletions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return (null, OperatorAuth.Problem(ConsoleClientEndpoints.DeletionNotFound, StatusCodes.Status404NotFound));
        if (d.CompletedAt is null) return (null, OperatorAuth.Problem(NotFinished, StatusCodes.Status404NotFound));
        return (d, null);
    }

    private static async Task<IResult> CertificateAsync(Guid id, HttpContext http, CancellationToken ct)
    {
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        var (d, refusal) = await FinishedAsync(db, id, ct);
        if (d is null) return refusal!;
        var code = await CodeAsync(db, id, d.CertificateCode, ct);
        var f = Facts.Of(d, code);
        return Results.Ok(new
        {
            code, final = f.Final, clientName = f.ClientName, clientId = f.ClientId, createdAt = f.CreatedAt, deletedAt = f.DeletedAt, deletedBy = f.DeletedBy,
            counts = f.Counts, exportUsed = f.ExportUsed, skippedExportReason = f.SkippedExportReason, londonFilesErasedAt = f.LondonFilesErasedAt, filesNotDeleted = f.FilesNotDeleted,
            londonVersionsGoneBy = f.LondonVersionsGoneBy, irelandPurgedAt = f.IrelandPurgedAt, databaseCopiesGoneBy = f.DatabaseCopiesGoneBy, timeZone = f.TimeZone,
        });
    }

    /// <summary>
    /// An Owner e-mails the certificate to an address typed now. The address is in the queued outbox row alone, until the sender has sent it (or given up):
    /// then the row's address is blanked (<see cref="EmailSenderService"/>). It is in no log: the operator log says only that the certificate was e-mailed.
    /// </summary>
    private static async Task<IResult> EmailAsync(Guid id, [FromBody] EmailRequest? body, HttpContext http, CancellationToken ct)
    {
        var to = body?.To?.Trim();
        if (!EmailText.IsAddress(to)) return OperatorAuth.Problem(NeedAddress);
        var outbox = http.RequestServices.GetRequiredService<EmailOutbox>();
        if (!outbox.Available) return OperatorAuth.Problem(EmailOff);
        await using var db = OperatorAuth.PlatformDb(http.RequestServices);
        var (d, refusal) = await FinishedAsync(db, id, ct);
        if (d is null) return refusal!;
        var code = await CodeAsync(db, id, d.CertificateCode, ct);
        var me = await OperatorAuth.CurrentAsync(db, http.User, ct);
        var config = http.RequestServices.GetRequiredService<IConfiguration>();
        var origin = config["App:PublicUrl"] is { Length: > 0 } url ? url.TrimEnd('/') : $"{http.Request.Scheme}://{http.Request.Host}";
        EmailContent content;
        using (Translator.Use(Languages.English)) // the console is English only
            content = EmailTemplates.DeletionCertificate(Facts.Of(d, code), $"{origin}/trust/verify?code={Uri.EscapeDataString(code)}");
        await outbox.QueuePlatformAsync(db, EmailKey, to!, null, content, ct);
        OperatorLog.Add(db, me.FullName, me.Id, EmailedAction, d.ClientId, d.ClientName, new { deletionId = id });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { ok = true });
    }
}
