using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// Builds queued organization exports (0.29.4), one at a time on this server, through <see cref="OrganizationExports.BuildAsync"/>. Every
/// <c>Export:PollMilliseconds</c> (5 seconds by default) it fails exports left behind by a server that stopped (and removes the files they
/// left), then claims and builds the queued ones, oldest first. Off when <c>Export:AutoRun</c> is false. A singleton, like the import worker.
/// </summary>
public sealed class OrganizationExportWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<OrganizationExportWorker> log) : BackgroundService
{
    private readonly SemaphoreSlim _one = new(1, 1);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!config.GetValue("Export:AutoRun", true)) return;
        var poll = TimeSpan.FromMilliseconds(Math.Max(50, config.GetValue("Export:PollMilliseconds", 5000)));
        while (!stop.IsCancellationRequested)
        {
            try { while (await RunNextAsync(stop)) { } }
            // The type and the stack trace only: a database failure's message can carry the server's address.
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError("Organization export worker run failed ({Error}) {StackTrace}", ex.GetType().Name, ex.StackTrace);
            }
            try { await Task.Delay(poll, stop); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Claims the oldest queued export and builds it; false when there was none.</summary>
    public async Task<bool> RunNextAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            Guid? id;
            await using (var root = new CmmsDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<CmmsDbContext>>(), new FixedTenantContext(null)))
            {
                if (await OrganizationExports.FailStaleAsync(root, DateTimeOffset.UtcNow, ct) > 0)
                    await OrganizationExports.SweepAsync(root, scope.ServiceProvider.GetRequiredService<IFileStorage>(), log, ct);
                id = await OrganizationExports.ClaimNextAsync(root, DateTimeOffset.UtcNow, ct);
            }
            if (id is not { } exportId) return false;
            await OrganizationExports.BuildAsync(scope.ServiceProvider, exportId, ct);
            return true;
        }
        finally { _one.Release(); }
    }
}
