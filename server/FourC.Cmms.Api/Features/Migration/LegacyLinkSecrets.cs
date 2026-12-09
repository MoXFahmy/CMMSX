using System.Text.Json;
using System.Text.RegularExpressions;
using Amazon;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;
using FourC.Cmms.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// What a client's live 4CSQL link needs to open its database (0.45.0). It exists only in the secret store (<see cref="ILegacyLinkSecrets"/>):
/// no table, log line, job, operator-log entry or API answer ever carries any of it. <see cref="ToString"/> prints none of it either (a record
/// prints every field by default), so a failed assertion or a careless log line shows nothing.
/// </summary>
public sealed record LegacyLinkDetails(string Server, int Port, string Database, string Login, string Password)
{
    public override string ToString() => nameof(LegacyLinkDetails) + " { details not shown }";
}

/// <summary>
/// Where the link's details are kept (D1, D4): AWS Secrets Manager in production (<see cref="AwsLegacyLinkSecrets"/>), a folder next to the
/// uploaded backups locally and in tests (<see cref="FolderLegacyLinkSecrets"/>). The database keeps only the secret's name. Registered by
/// <see cref="LegacyLinkSecretsSetup"/> for the web app and for the import machine's own host.
/// </summary>
public interface ILegacyLinkSecrets
{
    /// <summary>Saves the details of the organization's own link, replacing any earlier ones; the secret's name, <c>cmms/legacy-link/{organizationId}</c>.</summary>
    Task<string> SaveAsync(Guid organizationId, LegacyLinkDetails details, CancellationToken ct);

    /// <summary>The details held under <paramref name="secretName"/>; null when there is no such secret.</summary>
    Task<LegacyLinkDetails?> ReadAsync(string secretName, CancellationToken ct);

    /// <summary>Deletes the secret for good, with no recovery window. A secret that is not there is not an error.</summary>
    Task DeleteAsync(string secretName, CancellationToken ct);
}

/// <summary>The secret names and the JSON the details are kept as (camelCase), shared by both stores.</summary>
public static class LegacyLinkSecretNames
{
    public const string Prefix = "cmms/legacy-link/";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Regex OwnName = new("^cmms/legacy-link/[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static string Of(Guid organizationId) => $"{Prefix}{organizationId}";

    /// <summary>Whether this is the name of a link's secret (and nothing else: no folders, no climbing out of one).</summary>
    public static bool IsLinkName(string? name) => name is not null && OwnName.IsMatch(name);

    public static string ToJson(LegacyLinkDetails d) => JsonSerializer.Serialize(d, Json);

    /// <summary>The details in <paramref name="json"/>; null when it isn't them (never an exception: its text could carry a part of the value).</summary>
    public static LegacyLinkDetails? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var d = JsonSerializer.Deserialize<LegacyLinkDetails>(json, Json);
            return d is { Server: not null, Database: not null, Login: not null, Password: not null } ? d : null;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// The details as AWS Secrets Manager secrets (<c>CreateSecret</c>, then <c>PutSecretValue</c> when the secret exists), with no tags. A thin wrapper:
/// the client is made on first use, in <c>Storage:Region</c> when set (the stack's region), as the ECS client is, so an app that never saves a
/// link needs no credentials. Never exercised by the tests, which use <see cref="FolderLegacyLinkSecrets"/>.
/// </summary>
public sealed class AwsLegacyLinkSecrets : ILegacyLinkSecrets, IDisposable
{
    private readonly Lazy<IAmazonSecretsManager> _sm;

    /// <param name="sm">Secrets Manager itself in tests; else a client made on first use.</param>
    public AwsLegacyLinkSecrets(IConfiguration config, IAmazonSecretsManager? sm = null)
    {
        var region = config["Storage:Region"];
        _sm = sm is not null ? new Lazy<IAmazonSecretsManager>(sm) : new Lazy<IAmazonSecretsManager>(() =>
            region is { Length: > 0 } r ? new AmazonSecretsManagerClient(RegionEndpoint.GetBySystemName(r)) : new AmazonSecretsManagerClient());
    }

    public async Task<string> SaveAsync(Guid organizationId, LegacyLinkDetails d, CancellationToken ct)
    {
        var name = LegacyLinkSecretNames.Of(organizationId);
        var value = LegacyLinkSecretNames.ToJson(d);
        try { await _sm.Value.CreateSecretAsync(new CreateSecretRequest { Name = name, SecretString = value }, ct); }
        catch (ResourceExistsException) { await _sm.Value.PutSecretValueAsync(new PutSecretValueRequest { SecretId = name, SecretString = value }, ct); }
        return name;
    }

    public async Task<LegacyLinkDetails?> ReadAsync(string secretName, CancellationToken ct)
    {
        if (!LegacyLinkSecretNames.IsLinkName(secretName)) throw new ArgumentException("Not a link's secret name.", nameof(secretName));
        try { return LegacyLinkSecretNames.FromJson((await _sm.Value.GetSecretValueAsync(new GetSecretValueRequest { SecretId = secretName }, ct)).SecretString); }
        catch (ResourceNotFoundException) { return null; }
    }

    public async Task DeleteAsync(string secretName, CancellationToken ct)
    {
        if (!LegacyLinkSecretNames.IsLinkName(secretName)) throw new ArgumentException("Not a link's secret name.", nameof(secretName));
        try { await _sm.Value.DeleteSecretAsync(new DeleteSecretRequest { SecretId = secretName, ForceDeleteWithoutRecovery = true }, ct); }
        catch (ResourceNotFoundException) { } // already gone
    }

    public void Dispose()
    {
        if (_sm.IsValueCreated) _sm.Value.Dispose();
    }
}

/// <summary>
/// The details as files in a folder (<c>Import:LocalDir</c>/links by default: local development and tests, where there is no Secrets Manager),
/// one JSON file per link, named by the organization's id. Only a link's own secret name opens a file.
/// </summary>
public sealed class FolderLegacyLinkSecrets(string folder) : ILegacyLinkSecrets
{
    private readonly string _root = Path.GetFullPath(folder);

    private string PathOf(string secretName) =>
        LegacyLinkSecretNames.IsLinkName(secretName)
            ? Path.Combine(_root, secretName[LegacyLinkSecretNames.Prefix.Length..].ToLowerInvariant() + ".json")
            : throw new ArgumentException("Not a link's secret name.", nameof(secretName));

    public async Task<string> SaveAsync(Guid organizationId, LegacyLinkDetails d, CancellationToken ct)
    {
        var name = LegacyLinkSecretNames.Of(organizationId);
        var path = PathOf(name);
        Directory.CreateDirectory(_root);
        // Written whole to a file of its own, then moved into place: a reader never sees half of it.
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(temp, LegacyLinkSecretNames.ToJson(d), ct);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temp, path, overwrite: true);
        return name;
    }

    public async Task<LegacyLinkDetails?> ReadAsync(string secretName, CancellationToken ct)
    {
        var path = PathOf(secretName);
        try { return LegacyLinkSecretNames.FromJson(await File.ReadAllTextAsync(path, ct)); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public Task DeleteAsync(string secretName, CancellationToken ct)
    {
        try { File.Delete(PathOf(secretName)); }
        catch (DirectoryNotFoundException) { } // nothing was ever saved here: a secret that isn't there is no error
        return Task.CompletedTask;
    }
}

/// <summary>Chooses the store (Program.cs, and the import machine's own host, see <see cref="LegacyImportCommand"/>).</summary>
public static class LegacyLinkSecretsSetup
{
    /// <summary>
    /// Secrets Manager when the app runs its machine on AWS (<c>Import:Runner</c> is <c>Ecs</c>) or has the imports bucket (<c>Import:Bucket</c>,
    /// which the machine's own task has, and not the runner setting); else the folder <c>links</c> under the local imports folder
    /// (<c>Import:LocalDir</c>, as <see cref="BackupStoreSetup"/> takes it). Locally the compose import service shares that folder.
    /// </summary>
    public static IServiceCollection AddLegacyLinkSecrets(this IServiceCollection services, IConfiguration config)
    {
        if (string.Equals(config["Import:Runner"], "Ecs", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(config["Import:Bucket"]))
            services.AddSingleton<ILegacyLinkSecrets>(sp => new AwsLegacyLinkSecrets(sp.GetRequiredService<IConfiguration>()));
        else
            services.AddSingleton<ILegacyLinkSecrets>(sp =>
                new FolderLegacyLinkSecrets(Path.Combine(sp.GetRequiredService<IConfiguration>()["Import:LocalDir"] is { Length: > 0 } dir ? dir : "/data/imports", "links")));
        return services;
    }
}

/// <summary>What the link's secret and rows become when a client, or its link, goes (D4).</summary>
public static class LegacyLinkRemoval
{
    /// <summary>The organizations whose rows share the link of <paramref name="ownerId"/>, in any organization (read only), for the operator log.</summary>
    public static async Task<List<(Guid Id, string Name)>> SharersOfAsync(CmmsDbContext db, Guid ownerId, CancellationToken ct)
    {
        var sharers = await db.LegacyLinks.IgnoreQueryFilters().AsNoTracking()
            .Where(l => l.SharedFromTenantId == ownerId)
            .Join(db.Tenants.IgnoreQueryFilters(), l => l.TenantId, t => t.Id, (l, t) => new { t.Id, t.Name }).ToListAsync(ct);
        return sharers.Select(s => (s.Id, s.Name)).ToList();
    }

    /// <summary>
    /// The irreversible half of removing a link that owns its secret: the secret, then every row that shares it. A secret that is already gone is not
    /// an error, so a run that stopped after the secret can run again. Never touches the owner's own row: the caller removes it. A caller whose
    /// removal is part of a save (Go live) calls this only after that save has succeeded.
    /// </summary>
    public static async Task DeleteSecretAndSharersAsync(CmmsDbContext db, ILegacyLinkSecrets secrets, Guid ownerId, string secretName, CancellationToken ct)
    {
        if (LegacyLinkSecretNames.IsLinkName(secretName)) await secrets.DeleteAsync(secretName, ct); // a row naming anything else holds no secret of ours
        await db.LegacyLinks.IgnoreQueryFilters().Where(l => l.SharedFromTenantId == ownerId).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// Removes a link that owns its secret at once: <see cref="DeleteSecretAndSharersAsync"/>, and the names of the sharers' organizations, with
    /// their ids, for the operator log.
    /// </summary>
    public static async Task<List<(Guid Id, string Name)>> RemoveOwnedAsync(CmmsDbContext db, ILegacyLinkSecrets secrets, Guid ownerId, string secretName, CancellationToken ct)
    {
        var sharers = await SharersOfAsync(db, ownerId, ct);
        await DeleteSecretAndSharersAsync(db, secrets, ownerId, secretName, ct);
        return sharers;
    }

    /// <summary>
    /// A client's deletion (<see cref="ClientDeletionWorker"/>), before its rows go: its own secret is deleted with the rows that shared it; a
    /// client that only shares has no secret to delete (the owner's stays). Nothing when it has no link.
    /// </summary>
    public static async Task OfDeletedClientAsync(CmmsDbContext db, ILegacyLinkSecrets secrets, Guid clientId, CancellationToken ct)
    {
        var link = await db.LegacyLinks.IgnoreQueryFilters().AsNoTracking().Where(l => l.TenantId == clientId).Select(l => new { l.SecretName, l.SharedFromTenantId }).FirstOrDefaultAsync(ct);
        if (link is { SharedFromTenantId: null }) await RemoveOwnedAsync(db, secrets, clientId, link.SecretName, ct);
    }
}
