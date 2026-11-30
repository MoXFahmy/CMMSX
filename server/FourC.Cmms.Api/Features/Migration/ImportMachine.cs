using Amazon;
using Amazon.ECS;
using Amazon.ECS.Model;
using Task = System.Threading.Tasks.Task; // not ECS's Task

namespace FourC.Cmms.Api.Features;

/// <summary>
/// The short-lived machine that runs one 4CSQL check or import (0.29.7, spec 6.5): it restores the backup into its own SQL Server, then
/// checks or imports it and reports through the job's row. <see cref="LegacyImportScheduler"/> starts one when a job's turn comes and stops
/// it when the job is stopped or overruns. On AWS a Fargate task per job (<see cref="EcsImportMachine"/>); locally the compose import service,
/// which polls for jobs (<see cref="PollImportMachine"/>).
/// </summary>
public interface IImportMachine
{
    /// <summary>Starts a machine for the job (it reads everything else from the job's row): the task's ARN, or null when no task is started here (the machine polls for <c>Starting</c> jobs itself).</summary>
    Task<string?> StartAsync(Guid jobId, CancellationToken ct);
    /// <summary>Stops the machine <paramref name="taskArn"/> (what <see cref="StartAsync"/> answered). The scheduler treats a failure as best effort: the machine also stops itself once its job's row isn't running any more.</summary>
    Task StopAsync(string taskArn, CancellationToken ct);
}

/// <summary>
/// A Fargate task per job, from the import task definition (<c>Import:TaskDefinition</c>) on the app's cluster (<c>Import:Cluster</c>), in the
/// subnets <c>Import:Subnets</c> (comma-separated) with the security group <c>Import:SecurityGroup</c> and a public IP (no NAT; the group takes no
/// inbound traffic). Its <c>importer</c> container runs <c>legacy-import --job &lt;id&gt;</c>. Signed with the app's task role, which may run only that
/// task definition and pass only its roles.
/// </summary>
public sealed class EcsImportMachine : IImportMachine, IDisposable
{
    /// <summary>The task definition's container that runs the app's image.</summary>
    public const string Container = "importer";

    private readonly Lazy<IAmazonECS> _ecs;
    private readonly string? _cluster;
    private readonly string? _taskDefinition;
    private readonly string? _securityGroup;
    private readonly List<string> _subnets;

    /// <param name="ecs">ECS itself in tests; else a client made on first use, in <c>Storage:Region</c> when set (the stack's region).</param>
    public EcsImportMachine(IConfiguration config, IAmazonECS? ecs = null)
    {
        _cluster = config["Import:Cluster"];
        _taskDefinition = config["Import:TaskDefinition"];
        _securityGroup = config["Import:SecurityGroup"];
        _subnets = (config["Import:Subnets"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var region = config["Storage:Region"];
        // Made on first use, so an app that never starts a machine needs no credentials to start.
        _ecs = ecs is not null ? new Lazy<IAmazonECS>(ecs) : new Lazy<IAmazonECS>(() =>
            region is { Length: > 0 } r ? new AmazonECSClient(RegionEndpoint.GetBySystemName(r)) : new AmazonECSClient());
    }

    /// <summary>Runs the task; its ARN. Throws when a setting is missing or ECS starts no task (ECS's reason, which names no record, goes in the message).</summary>
    public async Task<string?> StartAsync(Guid jobId, CancellationToken ct)
    {
        if (_cluster is not { Length: > 0 } || _taskDefinition is not { Length: > 0 } || _securityGroup is not { Length: > 0 } || _subnets.Count == 0)
            throw new InvalidOperationException("Import:Cluster, Import:TaskDefinition, Import:Subnets and Import:SecurityGroup are needed to start the import machine.");
        var answer = await _ecs.Value.RunTaskAsync(new RunTaskRequest
        {
            Cluster = _cluster,
            TaskDefinition = _taskDefinition,
            LaunchType = LaunchType.FARGATE,
            Count = 1,
            StartedBy = "cmx-legacy-import",
            NetworkConfiguration = new NetworkConfiguration
            {
                AwsvpcConfiguration = new AwsVpcConfiguration { Subnets = [.. _subnets], SecurityGroups = [_securityGroup], AssignPublicIp = AssignPublicIp.ENABLED },
            },
            Overrides = new TaskOverride { ContainerOverrides = [new ContainerOverride { Name = Container, Command = ["legacy-import", "--job", jobId.ToString()] }] },
        }, ct);
        if (answer.Tasks?.FirstOrDefault()?.TaskArn is { Length: > 0 } arn) return arn;
        var why = string.Join("; ", answer.Failures?.Select(f => f.Reason).Where(r => !string.IsNullOrEmpty(r)) ?? []);
        throw new InvalidOperationException($"ECS started no import machine{(why.Length > 0 ? $": {why}" : ".")}");
    }

    public Task StopAsync(string taskArn, CancellationToken ct) =>
        _ecs.Value.StopTaskAsync(new StopTaskRequest { Cluster = _cluster, Task = taskArn, Reason = "Stopped by CMX" }, ct);

    public void Dispose()
    {
        if (_ecs.IsValueCreated) _ecs.Value.Dispose();
    }
}

/// <summary>
/// Local development: the compose import service (<c>legacy-import --poll</c>) claims the jobs the scheduler marks <c>Starting</c>, so starting one
/// starts nothing here; and it watches its job's row between batches, so it stops itself.
/// </summary>
public sealed class PollImportMachine : IImportMachine
{
    public Task<string?> StartAsync(Guid jobId, CancellationToken ct) => Task.FromResult<string?>(null);
    public Task StopAsync(string taskArn, CancellationToken ct) => Task.CompletedTask;
}
