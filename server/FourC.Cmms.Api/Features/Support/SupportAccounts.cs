using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;

namespace FourC.Cmms.Api.Features.Support;

/// <summary>
/// The hidden support account (0.30.1): one per organization, made the first time CWorks goes in. It has no password and no roles but
/// carries every permission, never appears where people are listed or chosen, and is what CWorks support visits sign in as.
/// </summary>
public static class SupportAccounts
{
    /// <summary>The account's name, the same in every language.</summary>
    public const string FullName = "CWorks support";

    /// <summary>The name changes made during a visit are recorded under, for example "CWorks (Mona)".</summary>
    public static string ActorName(string operatorName) => $"CWorks ({operatorName})";

    /// <summary>The refusal (403) the person's own two-step, passkey and password endpoints give the support account.</summary>
    public const string NotHere = "Not available in a CWorks support visit.";

    /// <summary>Makes the endpoints it is added to refuse the support account with <see cref="NotHere"/>: they are the person's own sign-in settings.</summary>
    public static TBuilder NotForSupport<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.RequestServices.GetRequiredService<ITenantContext>().UserId is { } userId
                && await http.RequestServices.GetRequiredService<CmmsDbContext>().Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.IsSupportAccount, http.RequestAborted))
                return Results.Problem(title: Translator.T(NotHere), statusCode: StatusCodes.Status403Forbidden);
            return await next(context);
        });

    /// <summary>The made-up address the account carries (sign-in names must be unique); nothing is ever sent to it.</summary>
    private static string EmailOf(Guid id) => $"support-{id}@support.invalid";

    /// <summary>The organization's support account, made on first use; a second (or racing) call returns the same row.</summary>
    public static async Task<AppUser> EnsureAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct)
    {
        var existing = await FindAsync(db, tenantId, ct);
        if (existing is not null) return existing;
        var id = Guid.CreateVersion7();
        var account = TenantProvisioning.NewUser(tenantId, FullName, EmailOf(id));
        account.Id = id;
        account.IsSupportAccount = true;
        db.Users.Add(account);
        try
        {
            await db.SaveChangesAsync(ct);
            return account;
        }
        catch (DbUpdateException e) when (e.InnerException is SqlException { Number: 2601 or 2627 })
        {
            // Another call made it first (one per organization): read theirs.
            db.Entry(account).State = EntityState.Detached;
            return await FindAsync(db, tenantId, ct) ?? throw new InvalidOperationException("The support account could not be made.");
        }
    }

    private static Task<AppUser?> FindAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct) =>
        db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.TenantId == tenantId && u.IsSupportAccount, ct);
}
