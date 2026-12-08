using System.Text.RegularExpressions;

namespace FourC.Cmms.Tests;

/// <summary>
/// The 4CSQL import's AWS pieces (0.29.7, spec 6.4/6.5/6.12), read from infra/aws/cmms.yml as text like <see cref="AbuseLimitTests"/> does:
/// the private imports bucket and the short-lived import machine (SQL Server Express beside the app's image) with its narrow roles.
/// </summary>
public class ImportMachineTemplateTests
{
    private static readonly string Cmms = Template();

    private static string Template()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "infra", "aws", "cmms.yml"))) dir = dir.Parent;
        Assert.True(dir is not null, "infra/aws/cmms.yml not found above the test's folder");
        return File.ReadAllText(Path.Combine(dir!.FullName, "infra", "aws", "cmms.yml")).Replace("\r\n", "\n");
    }

    /// <summary>One resource's text: from its two-space-indented name to the next resource, comment line at the margin or section.</summary>
    private static string Block(string name)
    {
        var m = Regex.Match(Cmms, $@"(?ms)^  {name}:\n.*?(?=^  (?:#|[A-Za-z]+:)|^[A-Za-z]+:|\z)");
        Assert.True(m.Success, $"resource {name} not found");
        return m.Value;
    }

    [Fact]
    public void Imports_bucket_is_not_replicated_and_empties_itself()
    {
        var b = Block("ImportsBucket");
        Assert.Contains("BucketName: !Sub \"cmms-imports-${AWS::AccountId}-${AWS::Region}\"", b);
        Assert.Contains("SSEAlgorithm: AES256", b);
        Assert.Contains("BlockPublicAcls: true", b);
        Assert.Contains("RestrictPublicBuckets: true", b);
        Assert.Contains("ObjectOwnership: BucketOwnerEnforced", b);
        Assert.DoesNotContain("ReplicationConfiguration", b);
        Assert.DoesNotContain("VersioningConfiguration", b);
        Assert.Contains("ExpirationInDays: 7", b);
        Assert.Contains("AbortIncompleteMultipartUpload: { DaysAfterInitiation: 1 }", b);
        // The browser sends each part straight to S3 from the app's own address(es) and reads the part's ETag.
        Assert.Contains("AllowedMethods: [PUT]", b);
        Assert.Contains("AllowedHeaders: [\"*\"]", b);
        Assert.Contains("ExposedHeaders: [ETag]", b);
        Assert.Contains("${Distribution.DomainName}", b);
        Assert.Contains("HasDomain", b);
        // TLS only, and no copy of the bucket's name to Ireland.
        Assert.Contains("aws:SecureTransport", Block("ImportsBucketPolicy"));
        Assert.DoesNotContain("ImportsBucket", Block("ReplicationPolicy"));
        Assert.Matches(@"(?m)^  ImportsBucketName:\n    Description: .*\n    Value: !Ref ImportsBucket$", Cmms);
    }

    [Fact]
    public void Import_machine_runs_express_at_a_pinned_version()
    {
        var t = Block("ImportTaskDefinition");
        Assert.Contains("Family: !Sub \"${AWS::StackName}-import\"", t);
        Assert.Contains("RequiresCompatibilities: [FARGATE]", t);
        Assert.Contains("Cpu: \"2048\"", t);
        Assert.Contains("Memory: \"8192\"", t);
        Assert.Contains("SizeInGiB: 60", t);
        Assert.Contains("- Name: backup", t);
        Assert.Matches(@"Image: mcr\.microsoft\.com/mssql/server:2022-CU\d+(-GDR\d+)?-ubuntu-22\.04", t);
        Assert.DoesNotContain("latest", t);
        Assert.Contains("{ Name: ACCEPT_EULA, Value: \"Y\" }", t);
        Assert.Contains("{ Name: MSSQL_PID, Value: Express }", t);
        Assert.Contains("{ Name: MSSQL_MEMORY_LIMIT_MB, Value: \"3072\" }", t);
        Assert.Contains("{ Name: MSSQL_SA_PASSWORD, ValueFrom: !Sub \"${ImportMachineSqlSecret}:password::\" }", t);
        Assert.Contains("/opt/mssql-tools18/bin/sqlcmd -C", t);
        // ECS's limits: retries 1-10, interval 5-300, timeout 2-60, start period 0-300 (cfn-lint doesn't check them).
        int Num(string k) => int.Parse(Regex.Match(t, $@"{k}: (\d+)").Groups[1].Value);
        Assert.InRange(Num("Retries"), 1, 10);
        Assert.InRange(Num("Interval"), 5, 300);
        Assert.InRange(Num("Timeout"), 2, 60);
        Assert.InRange(Num("StartPeriod"), 0, 300);
        Assert.Contains("ContainerPath: /backup", t);
        Assert.Contains("Image: !Ref ImageUri", t);
        Assert.Contains("ContainerName: sql", t);
        Assert.Contains("Condition: HEALTHY", t);
        // The importer writes the downloaded backup into the shared volume; mssql (uid 10001) reads it (ruling R26).
        Assert.Contains("User: \"0\"", t);
        foreach (var setting in new[]
                 {
                     "Import__MachineSql, Value: \"Server=localhost,1433;User Id=sa;TrustServerCertificate=True;Encrypt=False\"",
                     "Import__MachineSqlPassword, ValueFrom: !Sub \"${ImportMachineSqlSecret}:password::\"",
                     "Import__Bucket, Value: !Ref ImportsBucket", "Import__WorkDir, Value: /backup", "Import__SqlWorkDir, Value: /backup",
                     "Storage__Region, Value: !Ref AWS::Region", "Logging__Console__FormatterName, Value: json",
                     "Database__User, ValueFrom: !Sub \"${DatabaseSecret}:username::\"", "Database__Password, ValueFrom: !Sub \"${DatabaseSecret}:password::\"",
                     "ConnectionStrings__Cmms",
                     "awslogs-stream-prefix: import",
                 })
            Assert.Contains(setting, t);
        // The machine's secret is read by the task execution role (it injects the container secrets).
        Assert.Contains("!Ref ImportMachineSqlSecret", Block("TaskExecutionRole"));
        var secret = Block("ImportMachineSqlSecret");
        Assert.Contains("PasswordLength: 32", secret);
        Assert.Contains("ExcludePunctuation: true", secret); // no quotes or backslashes
    }

    [Fact]
    public void Import_task_role_only_reads_backups()
    {
        var r = Block("ImportTaskRole");
        Assert.Contains("Path: /cmms/", r);
        Assert.Contains("PermissionsBoundary: !Ref BoundaryPolicyArn", r);
        Assert.Contains("Action: s3:GetObject", r);
        Assert.Contains("Resource: !Sub \"${ImportsBucket.Arn}/*\"", r);
        // ListBucket on the bucket itself, so a backup that expired reads as 404 rather than 403 (ruling R27).
        Assert.Matches(@"Action: s3:ListBucket.*\n\s+Resource: !GetAtt ImportsBucket\.Arn\n", r);
        // The machine never deletes (ruling R25): nothing but those reads, and (0.45.0) the saved 4CSQL links' secrets.
        Assert.DoesNotContain("DeleteObject", r);
        Assert.DoesNotContain("PutObject", r);
        Assert.Equal(3, Regex.Matches(r, @"Action: (?!sts:)").Count);
        Assert.Contains("TaskRoleArn: !GetAtt ImportTaskRole.Arn", Block("ImportTaskDefinition"));
    }

    [Fact]
    public void Import_machine_takes_no_connections()
    {
        var g = Block("ImportMachineSecurityGroup");
        Assert.DoesNotContain("SecurityGroupIngress", g);
        Assert.Contains("VpcId: !Ref Vpc", g);
        var db = Block("DatabaseSecurityGroup");
        Assert.Contains("SourceSecurityGroupId: !Ref AppSecurityGroup", db);
        Assert.Matches(@"FromPort: 1433\n\s+ToPort: 1433\n\s+SourceSecurityGroupId: !Ref ImportMachineSecurityGroup", db);
    }

    [Fact]
    public void App_can_start_only_the_import_task()
    {
        var r = Block("TaskRole");
        // The signed upload parts and their cleanup, in the imports bucket only.
        foreach (var a in new[] { "s3:PutObject", "s3:GetObject", "s3:DeleteObject", "s3:AbortMultipartUpload", "s3:ListMultipartUploadParts" })
            Assert.Contains(a, r[r.IndexOf("PolicyName: legacy-import", StringComparison.Ordinal)..]);
        // RunTask: that task definition family on this cluster; StopTask/DescribeTasks: this cluster's tasks.
        Assert.Matches(@"Action: s3:ListBucket.*\n\s+Resource: !GetAtt ImportsBucket\.Arn\n", r);
        Assert.Contains("ecs:RunTask", r);
        Assert.Contains("task-definition/${AWS::StackName}-import:*", r);
        Assert.Contains("ecs:cluster: !GetAtt Cluster.Arn", r);
        Assert.Contains("ecs:StopTask", r);
        Assert.Contains("ecs:DescribeTasks", r);
        Assert.Contains(":task/${Cluster}/*", r);
        // It may pass only the two roles of that task, and only to ECS tasks.
        Assert.Contains("Action: iam:PassRole", r);
        Assert.Contains("!GetAtt TaskExecutionRole.Arn", r);
        Assert.Contains("!GetAtt ImportTaskRole.Arn", r);
        Assert.Contains("iam:PassedToService: ecs-tasks.amazonaws.com", r);
        Assert.DoesNotContain("ecs:*", r);

        var app = Block("TaskDefinition");
        foreach (var setting in new[]
                 {
                     "Import__Runner, Value: Ecs", "Import__Bucket, Value: !Ref ImportsBucket", "Import__Cluster, Value: !Ref Cluster",
                     // The revision, not the family: during a later deploy an older app must not start a newer machine against its older schema.
                     "Import__TaskDefinition, Value: !Ref ImportTaskDefinition",
                     "Import__Subnets, Value: !Sub \"${PublicSubnet1},${PublicSubnet2}\"",
                     "Import__SecurityGroup, Value: !Ref ImportMachineSecurityGroup",
                 })
            Assert.Contains(setting, app);
        Assert.DoesNotContain("Import__TaskDefinition, Value: !Sub", app);
    }

    private const string LinkSecretArn = "arn:${AWS::Partition}:secretsmanager:${AWS::Region}:${AWS::AccountId}:secret:cmms/legacy-link/*";

    [Fact]
    public void Legacy_network_is_off_unless_all_four_values_are_given()
    {
        foreach (var (name, pattern) in new[]
                 {
                     ("LegacyVpcId", "^(vpc-[0-9a-f]+)?$"), ("LegacyRouteTableId", "^(rtb-[0-9a-f]+)?$"),
                     ("LegacySqlSecurityGroupId", "^(sg-[0-9a-f]+)?$"),
                 })
        {
            var p = Regex.Match(Cmms, $@"(?ms)^  {name}:\n(.*?)(?=^  [A-Za-z]+:|^[A-Za-z]+:)").Value;
            Assert.True(p.Length > 0, $"parameter {name} not found");
            Assert.Contains("Default: \"\"", p);
            Assert.Contains($"AllowedPattern: '{pattern}'", p);
        }
        var cidr = Regex.Match(Cmms, @"(?ms)^  LegacyVpcCidr:\n(.*?)(?=^  [A-Za-z]+:|^[A-Za-z]+:)").Value;
        Assert.Contains("Default: \"\"", cidr);
        var cidrPattern = Regex.Match(cidr, @"AllowedPattern: '(.*)'").Groups[1].Value;
        Assert.Matches(cidrPattern, "172.31.0.0/16");
        Assert.Matches(cidrPattern, ""); // empty is allowed
        Assert.DoesNotMatch(cidrPattern, "172.31.0.0/33");
        Assert.DoesNotMatch(cidrPattern, "172.31.0/16");

        var cond = Regex.Match(Cmms, @"(?ms)^  HasLegacyNetwork: !And\n(.*?)(?=^  [A-Za-z]+:|^[A-Za-z]+:)").Value;
        foreach (var name in new[] { "LegacyVpcId", "LegacyVpcCidr", "LegacyRouteTableId", "LegacySqlSecurityGroupId" })
            Assert.Contains($"- !Not [!Equals [!Ref {name}, \"\"]]", cond);

        foreach (var name in new[] { "LegacyPeering", "LegacyRoute", "LegacyReturnRoute", "LegacySqlIngress" })
            Assert.Contains("Condition: HasLegacyNetwork", Block(name));
    }

    [Fact]
    public void Legacy_peering_joins_the_two_networks_and_opens_only_sql_from_the_import_machine()
    {
        var peering = Block("LegacyPeering");
        Assert.Contains("Type: AWS::EC2::VPCPeeringConnection", peering);
        Assert.Contains("VpcId: !Ref Vpc", peering);
        Assert.Contains("PeerVpcId: !Ref LegacyVpcId", peering);
        Assert.Contains("Value: cmms-legacy", peering);
        // Same account and Region: accepted without a role.
        Assert.DoesNotContain("PeerRoleArn", peering);
        Assert.DoesNotContain("PeerOwnerId", peering);
        Assert.DoesNotContain("PeerRegion", peering);

        // Out: the table both import machine subnets use. Back: the server's own table.
        var route = Block("LegacyRoute");
        Assert.Contains("RouteTableId: !Ref PublicRouteTable", route);
        Assert.Contains("DestinationCidrBlock: !Ref LegacyVpcCidr", route);
        Assert.Contains("VpcPeeringConnectionId: !Ref LegacyPeering", route);
        foreach (var subnet in new[] { "PublicSubnet1Routes", "PublicSubnet2Routes" })
            Assert.Contains("RouteTableId: !Ref PublicRouteTable", Block(subnet));
        var back = Block("LegacyReturnRoute");
        Assert.Contains("RouteTableId: !Ref LegacyRouteTableId", back);
        Assert.Contains("DestinationCidrBlock: !Ref VpcCidr", back);
        Assert.Contains("VpcPeeringConnectionId: !Ref LegacyPeering", back);

        var ingress = Block("LegacySqlIngress");
        Assert.Contains("Type: AWS::EC2::SecurityGroupIngress", ingress);
        Assert.Contains("DependsOn: LegacyPeering", ingress);
        Assert.Contains("GroupId: !Ref LegacySqlSecurityGroupId", ingress);
        Assert.Matches(@"IpProtocol: tcp\n\s+FromPort: 1433\n\s+ToPort: 1433\n\s+SourceSecurityGroupId: !Ref ImportMachineSecurityGroup", ingress);
        Assert.Contains("Description: CMX import machine (shadow sync)", ingress);
        Assert.DoesNotContain("CidrIp", ingress);
        // The machine's own group still takes no connections.
        Assert.DoesNotContain("SecurityGroupIngress", Block("ImportMachineSecurityGroup"));
    }

    [Fact]
    public void Only_the_import_machine_reads_a_link_secret_and_the_app_only_writes_it()
    {
        var machine = Block("ImportTaskRole");
        Assert.Contains("Action: secretsmanager:GetSecretValue", machine);
        Assert.Contains($"Resource: !Sub \"{LinkSecretArn}\"", machine);

        var app = Block("TaskRole");
        var policy = app[app.IndexOf("PolicyName: legacy-link-secrets", StringComparison.Ordinal)..];
        foreach (var action in new[] { "secretsmanager:CreateSecret", "secretsmanager:PutSecretValue", "secretsmanager:DeleteSecret", "secretsmanager:DescribeSecret" })
            Assert.Contains(action, policy);
        Assert.Contains($"Resource: !Sub \"{LinkSecretArn}\"", policy);
        // The app never reads a secret's value, and gets no wider secret grant.
        Assert.DoesNotContain("GetSecretValue", app);
        Assert.DoesNotContain("secretsmanager:*", app);
        Assert.Equal(1, Regex.Matches(app, "secret:cmms/legacy-link/").Count);
    }
}
