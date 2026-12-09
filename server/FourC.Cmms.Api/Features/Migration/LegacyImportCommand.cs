using System.Runtime.InteropServices;
using FourC.Cmms.Core.Imports;
using Microsoft.EntityFrameworkCore;

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The import machine's start command (0.29.7, spec 6.13): the app's own image started with <c>legacy-import</c> instead of the web server
/// (<c>Program.cs</c> hands over before the web host is built).
/// <list type="bullet">
/// <item><c>legacy-import --job &lt;id&gt;</c> runs that one job and exits: the Fargate task the scheduler starts on AWS.</item>
/// <item><c>legacy-import --poll</c> looks for a starting job every 10 s and runs it, until it is stopped: the compose import service on a
/// developer's machine (<c>Import:Runner</c> is <c>Poll</c> there, so the scheduler marks jobs starting and starts nothing). Never run it where
/// the scheduler starts tasks.</item>
/// </list>
/// It reads the app's settings (appsettings.json and the environment: the database, <c>Import:*</c>, the backup store) and needs no web host.
/// SIGTERM (ECS stopping the task) or Ctrl+C ends the job as <see cref="ImportMachineWork"/> describes, then the program.
/// </summary>
public static class LegacyImportCommand
{
    /// <summary>How often <c>--poll</c> looks for a starting job.</summary>
    public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(10);

    private const string Usage = "Usage: legacy-import --job <job id>  |  legacy-import --poll";

    /// <summary>Runs the command in <paramref name="args"/> (its first word is <c>legacy-import</c>). 0 when it ran, 2 for arguments it doesn't take, 1 when it failed.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        Guid? job = args switch
        {
            [_, "--job", var id] when Guid.TryParse(id, out var g) => g,
            [_, "--poll"] => null,
            _ => Guid.Empty,
        };
        if (job == Guid.Empty)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = [], // the command's own words aren't settings
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"),
        });
        builder.Services.AddBackupStore(builder.Configuration);
        builder.Services.AddLegacyLinkSecrets(builder.Configuration);
        using var host = builder.Build();
        var log = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(LegacyImportCommand).FullName!);

        using var stop = new CancellationTokenSource();
        void Stop(PosixSignalContext context)
        {
            context.Cancel = true; // wind down: end the job's row and clean up, then exit
            stop.Cancel();
        }
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);

        try
        {
            if (job is { } one) await ImportMachineWork.RunJobAsync(host.Services, one, stop.Token);
            else await PollAsync(host.Services, log, stop.Token);
            return 0;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception e)
        {
            // The type and the stack trace only: a database error's message can carry a server's address.
            log.LogError("The 4CSQL import machine failed ({Error}) {StackTrace}", e.GetType().Name, e.StackTrace);
            return 1;
        }
    }

    /// <summary>Runs the oldest starting job, one at a time, looking again every <see cref="PollEvery"/>; a failure is logged and it carries on.</summary>
    private static async Task PollAsync(IServiceProvider sp, ILogger log, CancellationToken ct)
    {
        var live = ImportMachineWork.LiveOptions(sp.GetRequiredService<IConfiguration>());
        log.LogInformation("The 4CSQL import machine is waiting for jobs");
        while (!ct.IsCancellationRequested)
        {
            try
            {
                Guid? next;
                await using (var db = ImportMachineWork.Root(live))
                    next = await ImportMachineWork.Jobs(db).AsNoTracking().Where(j => j.Status == LegacyJobStatus.Starting)
                        .OrderBy(j => j.StartedAt).ThenBy(j => j.Id).Select(j => (Guid?)j.Id).FirstOrDefaultAsync(ct);
                if (next is { } id)
                {
                    await ImportMachineWork.RunJobAsync(sp, id, ct);
                    continue; // another may be waiting
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogError("The 4CSQL import machine's poll failed ({Error}) {StackTrace}", e.GetType().Name, e.StackTrace);
            }
            await Task.Delay(PollEvery, ct);
        }
    }
}
