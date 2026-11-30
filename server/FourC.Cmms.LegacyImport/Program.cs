// 4CSQL → CMX cloud importer, command line.
// The import itself is FourC.Cmms.Migration's LegacyImporter (0.29.7); this program reads the options, prepares the target
// (migrations, and a new tenant with --create-tenant), runs the import and prints its report.
// Idempotent: every imported record carries a LegacyRef, so re-running updates instead of duplicating.
using System.Diagnostics;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Identity;
using FourC.Cmms.Core.Services;
using FourC.Cmms.Migration;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

var opts = Options.Parse(args);
if (opts is null) { Options.PrintUsage(); return 2; }
var sw = Stopwatch.StartNew();

await using var legacy = new SqlConnection(opts.Source);
await legacy.OpenAsync();
Console.WriteLine($"Source: {legacy.Database} (4CSQL {await Legacy.VersionAsync(legacy, Skipped) ?? "unknown version"})");

var dbOptions = new DbContextOptionsBuilder<CmmsDbContext>().UseSqlServer(opts.Target, s => s.CommandTimeout(300)).Options;
Guid tenantId;
await using (var probe = new CmmsDbContext(dbOptions, new FixedTenantContext(null)))
{
    await probe.Database.MigrateAsync();
    if (opts.CreateTenant is not null)
    {
        tenantId = Guid.CreateVersion7();
        await using var tdb = new CmmsDbContext(dbOptions, new FixedTenantContext(tenantId));
        await TenantProvisioning.CreateAsync(tdb, new PasswordHasher<AppUser>(), tenantId, opts.CreateTenant, opts.AdminName ?? "Administrator",
            opts.AdminEmail!, opts.AdminPassword!, seedCategories: false);
        Console.WriteLine($"Created tenant '{opts.CreateTenant}' ({tenantId})");
    }
    else
    {
        var t = await probe.Tenants.FirstOrDefaultAsync(x => x.Slug == opts.Tenant || x.Id.ToString() == opts.Tenant);
        if (t is null) { Console.Error.WriteLine($"Tenant '{opts.Tenant}' not found."); return 1; }
        tenantId = t.Id;
        Console.WriteLine($"Target tenant: {t.Name} ({t.Slug})");
    }
}

// --dry-run is a command-line feature only: the whole import runs in one transaction on the target, rolled back at the end.
// On a live database that holds everything uncommitted for the whole run, so the app never uses it.
await using var db = LegacyImporter.ContextFor(dbOptions, tenantId, "4CSQL import");
await using var tx = opts.DryRun ? await db.Database.BeginTransactionAsync() : null;
var report = await LegacyImporter.RunAsync(legacy, db, tenantId, new LegacyImportOptions("4CSQL import"), progress: null, log: Console.WriteLine, CancellationToken.None);

Console.WriteLine();
Print(report);
if (tx is not null) { await tx.RollbackAsync(); Console.WriteLine("\nDry run: all changes were rolled back."); }
Console.WriteLine($"Finished in {sw.Elapsed.TotalSeconds:0.0}s");
return 0;

static void Skipped(string message) => Console.WriteLine($"  ! {message}");

static void Print(LegacyReport r)
{
    Console.WriteLine($"{"Record",-16}{"Created",10}{"Updated",10}");
    foreach (var (k, v) in r.Counts) Console.WriteLine($"{k,-16}{v.Created,10}{v.Updated,10}");
    if (r.Warnings.Count == 0) return;
    Console.WriteLine($"\n{r.Warnings.Count} warning(s):");
    foreach (var w in r.Warnings.Take(50)) Console.WriteLine($"  - {w}");
    if (r.Warnings.Count > 50) Console.WriteLine($"  … and {r.Warnings.Count - 50} more");
}

sealed record Options(string Source, string Target, string? Tenant, string? CreateTenant, string? AdminEmail, string? AdminName, string? AdminPassword, bool DryRun)
{
    public static Options? Parse(string[] args)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dry = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dry-run") { dry = true; continue; }
            if (args[i].StartsWith("--") && i + 1 < args.Length) d[args[i][2..]] = args[++i];
        }
        string? Get(string k) => d.GetValueOrDefault(k) ?? Environment.GetEnvironmentVariable("CMMS_IMPORT_" + k.Replace('-', '_').ToUpperInvariant());
        var o = new Options(Get("source") ?? "", Get("target") ?? "", Get("tenant"), Get("create-tenant"), Get("admin-email"), Get("admin-name"), Get("admin-password"), dry);
        if (o.Source == "" || o.Target == "" || (o.Tenant is null && o.CreateTenant is null)) return null;
        if (o.CreateTenant is not null && (o.AdminEmail is null || o.AdminPassword is null || dry)) return null;
        return o;
    }

    public static void PrintUsage() => Console.WriteLine("""
        Usage:
          LegacyImport --source <4CSQL connection string> --target <CMMS connection string> --tenant <slug|id> [--dry-run]
          LegacyImport --source ... --target ... --create-tenant "Org name" --admin-email a@b.com --admin-password ... [--admin-name "Name"]
        Values can also be supplied as environment variables: CMMS_IMPORT_SOURCE, CMMS_IMPORT_TARGET, CMMS_IMPORT_ADMIN_PASSWORD, ...
        """);
}
