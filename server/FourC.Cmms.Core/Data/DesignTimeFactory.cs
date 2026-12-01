using FourC.Cmms.Core.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;

namespace FourC.Cmms.Core.Data;

/// <summary>Used by `dotnet ef` tooling only.</summary>
public class DesignTimeFactory : IDesignTimeDbContextFactory<CmmsDbContext>
{
    /// <summary>
    /// The Identity store schema the application uses (0.30.0: version 3, which adds the passkeys table). The Identity context reads it from
    /// the application's service provider, which tooling doesn't have, so the factory supplies a provider carrying the same setting.
    /// </summary>
    public static readonly Version IdentitySchema = IdentitySchemaVersions.Version3;

    public CmmsDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<CmmsDbContext>()
            .UseSqlServer(Environment.GetEnvironmentVariable("ConnectionStrings__Cmms") ?? "Server=localhost;Database=Cmms;Trusted_Connection=True;TrustServerCertificate=True")
            .UseApplicationServiceProvider(new ServiceCollection().Configure<IdentityOptions>(o => o.Stores.SchemaVersion = IdentitySchema).BuildServiceProvider())
            .Options, new FixedTenantContext(null));
}
