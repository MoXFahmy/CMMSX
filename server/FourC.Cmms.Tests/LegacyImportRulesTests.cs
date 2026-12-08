using Amazon.ECS;
using Amazon.ECS.Model;
using Amazon.Runtime;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Core.Tenancy;
using Microsoft.Extensions.Configuration;
using static FourC.Cmms.Api.Features.LegacyImportRules;
using static FourC.Cmms.Api.Features.LegacyImportTexts;
using Task = System.Threading.Tasks.Task; // not ECS's Task

namespace FourC.Cmms.Tests;

/// <summary>
/// The rules that decide whether a 4CSQL import may start, the night window large imports wait for, and the Fargate task the import
/// machine is (0.29.7, spec 6.5). Pure: no database.
/// </summary>
public class LegacyImportRulesTests
{
    private static readonly DateTimeOffset Morning = new(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(2));

    /// <summary>A client that meets every rule: its check passed, it is active, not live, holds no work data and has room.</summary>
    private static readonly LegacyImportFacts Fine = new(CheckPassed: true, IsActive: true, State: SubscriptionState.Active, SetupSince: null, WentLiveAt: null,
        HasWorkData: false, DatabaseMb: 1000, MeasuredMb: 512, LimitMb: 9216);

    [Fact]
    public void A_client_that_meets_every_rule_may_import()
    {
        Assert.Null(CanImport(Fine));
        Assert.Null(CanImport(Fine with { State = SubscriptionState.EndingSoon }));
        // Being set up, its own earlier import's work data doesn't count.
        Assert.Null(CanImport(Fine with { SetupSince = Morning, HasWorkData = true }));
    }

    [Fact]
    public void Refusals_come_in_order()
    {
        // Everything wrong at once: the first rule speaks; put it right and the next one does.
        var f = new LegacyImportFacts(CheckPassed: false, IsActive: false, State: SubscriptionState.Suspended, SetupSince: null, WentLiveAt: Morning,
            HasWorkData: true, DatabaseMb: 9000, MeasuredMb: 512, LimitMb: 9216);
        Assert.Equal(CheckFirst, CanImport(f));
        f = f with { CheckPassed = true };
        Assert.Equal(NotWritable, CanImport(f));
        f = f with { IsActive = true };
        Assert.Equal(NotWritable, CanImport(f)); // still suspended
        f = f with { State = SubscriptionState.ReadOnly };
        Assert.Equal(NotWritable, CanImport(f));
        f = f with { State = SubscriptionState.EndingSoon };
        Assert.Equal(AlreadyLive, CanImport(f));
        f = f with { WentLiveAt = null };
        Assert.Equal(HasWorkData, CanImport(f));
        f = f with { HasWorkData = false };
        Assert.StartsWith("This import needs about", CanImport(f));
        f = f with { DatabaseMb = 1000 };
        Assert.Null(CanImport(f));
    }

    [Fact]
    public void A_live_client_is_refused_even_while_marked_as_being_set_up() =>
        Assert.Equal(AlreadyLive, CanImport(Fine with { SetupSince = Morning, WentLiveAt = Morning }));

    [Fact]
    public void Due_for_deletion_is_not_writable() =>
        Assert.Equal(NotWritable, CanImport(Fine with { State = SubscriptionState.DueForDeletion }));

    [Fact]
    public void No_room_names_the_numbers()
    {
        Assert.Equal("This import needs about 0.5 GB; the database has 0.3 GB left under its limit.",
            CanImport(Fine with { DatabaseMb = 8909, MeasuredMb = 512, LimitMb = 9216 }));
        // Exactly up to the limit fits.
        Assert.Null(CanImport(Fine with { DatabaseMb = 8704, MeasuredMb = 512, LimitMb = 9216 }));
        // A database already past its limit has none left.
        Assert.Equal("This import needs about 0.1 GB; the database has 0.0 GB left under its limit.",
            CanImport(Fine with { DatabaseMb = 9300, MeasuredMb = 100, LimitMb = 9216 }));
    }

    // ---------------- The night window ----------------

    private static readonly ImportWindow Night = new(new TimeOnly(22, 0), new TimeOnly(6, 0), "Africa/Cairo", 200);

    /// <summary>A moment in Cairo in December (UTC+2).</summary>
    private static DateTimeOffset Cairo(int day, int hour, int minute) => new(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(2));

    [Fact]
    public void Large_imports_wait_for_the_night()
    {
        Assert.Equal(Cairo(1, 22, 0), NextStart(Cairo(1, 9, 0), 500, Night));    // large at 09:00: 22:00 the same day
        Assert.Equal(Cairo(1, 23, 30), NextStart(Cairo(1, 23, 30), 500, Night)); // large at 23:30: now
        Assert.Equal(Cairo(2, 5, 59), NextStart(Cairo(2, 5, 59), 500, Night));   // large at 05:59: now
        Assert.Equal(Cairo(2, 22, 0), NextStart(Cairo(2, 6, 0), 500, Night));    // large at 06:00: 22:00 the same day
        Assert.Equal(Cairo(1, 22, 0), NextStart(Cairo(1, 21, 59), 201, Night));
    }

    [Fact]
    public void Small_imports_start_at_once()
    {
        Assert.Equal(Cairo(1, 9, 0), NextStart(Cairo(1, 9, 0), 50, Night));   // small at 09:00: now
        Assert.Equal(Cairo(1, 9, 0), NextStart(Cairo(1, 9, 0), 200, Night));  // 200 MB is not more than 200
        Assert.Equal(Cairo(1, 9, 0), NextStart(Cairo(1, 9, 0), null, Night)); // nothing measured: now
    }

    [Fact]
    public void The_window_is_read_in_its_own_time_zone()
    {
        // 09:00 UTC is 11:00 in Cairo in December; 22:00 there is 20:00 UTC.
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 20, 0, 0, TimeSpan.Zero), NextStart(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), 500, Night));
        // 21:00 UTC is 23:00 in Cairo: inside the window.
        var late = new DateTimeOffset(2026, 12, 1, 21, 0, 0, TimeSpan.Zero);
        Assert.Equal(late, NextStart(late, 500, Night));
        // In summer Cairo keeps daylight time (UTC+3): 22:00 there is 19:00 UTC.
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 19, 0, 0, TimeSpan.Zero), NextStart(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero), 500, Night));
    }

    [Fact]
    public void The_open_window_opened_at_its_start()
    {
        Assert.Equal(Cairo(1, 22, 0), WindowOpenedAt(Cairo(1, 23, 0), Night));  // late evening: the window opened at 22:00 that day
        Assert.Equal(Cairo(1, 22, 0), WindowOpenedAt(Cairo(2, 5, 59), Night)); // after midnight: still the one that opened the evening before
        Assert.Equal(Cairo(1, 22, 0), WindowOpenedAt(Cairo(1, 22, 0), Night));
    }

    [Fact]
    public void A_window_inside_one_day()
    {
        var early = new ImportWindow(new TimeOnly(1, 0), new TimeOnly(5, 0), "Africa/Cairo", 200);
        Assert.Equal(Cairo(1, 1, 0), NextStart(Cairo(1, 0, 30), 500, early)); // before it opens: today
        Assert.Equal(Cairo(1, 3, 0), NextStart(Cairo(1, 3, 0), 500, early));  // inside: now
        Assert.Equal(Cairo(2, 1, 0), NextStart(Cairo(1, 5, 0), 500, early));  // after it closes: tomorrow
    }

    [Fact]
    public void The_window_comes_from_the_settings()
    {
        Assert.Equal(new ImportWindow(new TimeOnly(22, 0), new TimeOnly(6, 0), "Africa/Cairo", 200), ImportWindow.From(new ConfigurationBuilder().Build()));
        var set = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Import:NightStart"] = "23:30", ["Import:NightEnd"] = "05:00", ["Import:NightTimeZone"] = "UTC", ["Import:LargeImportMb"] = "300",
        }).Build();
        Assert.Equal(new ImportWindow(new TimeOnly(23, 30), new TimeOnly(5, 0), "UTC", 300), ImportWindow.From(set));
    }

    // ---------------- The machine on AWS ----------------

    /// <summary>ECS, recording the requests and answering as it would.</summary>
    private sealed class RecordingEcs(RunTaskResponse answer, Exception? refusal = null) : AmazonECSClient(new AnonymousAWSCredentials(), new AmazonECSConfig { RegionEndpoint = Amazon.RegionEndpoint.EUWest2 })
    {
        public RunTaskRequest? Run { get; private set; }
        public StopTaskRequest? Stop { get; private set; }

        public override Task<RunTaskResponse> RunTaskAsync(RunTaskRequest request, CancellationToken cancellationToken = default)
        {
            Run = request;
            return refusal is null ? Task.FromResult(answer) : Task.FromException<RunTaskResponse>(refusal);
        }

        public override Task<StopTaskResponse> StopTaskAsync(StopTaskRequest request, CancellationToken cancellationToken = default)
        {
            Stop = request;
            return Task.FromResult(new StopTaskResponse());
        }
    }

    private static IConfiguration EcsSettings => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Import:Cluster"] = "cmms-cluster", ["Import:TaskDefinition"] = "cmms-import", ["Import:Subnets"] = "subnet-a, subnet-b", ["Import:SecurityGroup"] = "sg-1",
    }).Build();

    [Fact]
    public async Task Ecs_machine_runs_the_import_task()
    {
        const string arn = "arn:aws:ecs:eu-west-2:111122223333:task/cmms-cluster/0123456789abcdef";
        var ecs = new RecordingEcs(new RunTaskResponse { Tasks = [new Amazon.ECS.Model.Task { TaskArn = arn }] });
        var machine = new EcsImportMachine(EcsSettings, ecs);
        var job = Guid.NewGuid();

        Assert.Equal(arn, await machine.StartAsync(job, default));

        var run = ecs.Run!;
        Assert.Equal("cmms-cluster", run.Cluster);
        Assert.Equal("cmms-import", run.TaskDefinition);
        Assert.Equal(LaunchType.FARGATE, run.LaunchType);
        Assert.Equal(1, run.Count);
        var network = run.NetworkConfiguration.AwsvpcConfiguration;
        Assert.Equal(["subnet-a", "subnet-b"], network.Subnets);
        Assert.Equal(["sg-1"], network.SecurityGroups);
        Assert.Equal(AssignPublicIp.ENABLED, network.AssignPublicIp);
        var importer = Assert.Single(run.Overrides.ContainerOverrides);
        Assert.Equal("importer", importer.Name);
        Assert.Equal(["legacy-import", "--job", job.ToString()], importer.Command);

        await machine.StopAsync(arn, default);
        Assert.Equal("cmms-cluster", ecs.Stop!.Cluster);
        Assert.Equal(arn, ecs.Stop.Task);
    }

    [Fact]
    public async Task Ecs_machine_that_starts_no_task_fails()
    {
        // ECS's reasons (they name no client data) travel with the failure, for the job's error.
        var ecs = new RecordingEcs(new RunTaskResponse { Failures = [new Failure { Reason = "RESOURCE:MEMORY" }, new Failure { Reason = "AGENT" }] });
        var e = await Assert.ThrowsAsync<ImportMachineStartException>(() => new EcsImportMachine(EcsSettings, ecs).StartAsync(Guid.NewGuid(), default));
        Assert.Equal("RESOURCE:MEMORY; AGENT", e.Reason);

        // ECS refusing the call says why too.
        var refused = new RecordingEcs(new RunTaskResponse(), new AmazonECSException("Access denied to ecs:RunTask"));
        Assert.Equal("Access denied to ecs:RunTask",
            (await Assert.ThrowsAsync<ImportMachineStartException>(() => new EcsImportMachine(EcsSettings, refused).StartAsync(Guid.NewGuid(), default))).Reason);

        // So does a missing setting.
        var unset = new ConfigurationBuilder().Build();
        Assert.Contains("Import:Cluster", (await Assert.ThrowsAsync<ImportMachineStartException>(() => new EcsImportMachine(unset, ecs).StartAsync(Guid.NewGuid(), default))).Reason);
    }
}
