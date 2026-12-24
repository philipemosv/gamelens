using Amazon.CDK;
using Amazon.CDK.AWS.EC2;
using Amazon.CDK.AWS.RDS;
using Amazon.CDK.AWS.SecretsManager;

using Constructs;

namespace GameLens.Infrastructure;

/// <summary>What a function needs to reach the database through the Data API.</summary>
public sealed record DatabaseAccess(IDatabaseCluster Cluster, ISecret Secret, string DatabaseName);

/// <summary>
/// Aurora Serverless v2 PostgreSQL (D-043). Pauses after 5 idle minutes (0 ACU: storage only) and
/// scales up to 1 ACU, which caps the cost of a database that never pauses (about US$ 88/month,
/// watched by an alarm in the pipeline stack). The functions use the Data API (HTTPS + IAM), so
/// they stay outside the VPC; the VPC exists only because Aurora requires subnets. It has no NAT
/// gateway and no internet route: nothing in it can be reached, and nothing in it costs per hour.
/// </summary>
public sealed class DataStack : Stack
{
    public DatabaseAccess Access { get; }

    public DataStack(Construct scope, string id, IStackProps? props = null)
        : base(scope, id, props)
    {
        var vpc = new Vpc(this, "Vpc", new VpcProps
        {
            VpcName = "gamelens",
            MaxAzs = 2,
            NatGateways = 0,
            SubnetConfiguration = [new SubnetConfiguration { Name = "isolated", SubnetType = SubnetType.PRIVATE_ISOLATED, CidrMask = 24 }],
            // The default (true) adds a Lambda-backed custom resource to empty the default security
            // group (D-037: none of those). Nothing is ever placed in that group here.
            RestrictDefaultSecurityGroup = false,
        });

        var cluster = new DatabaseCluster(this, "Database", new DatabaseClusterProps
        {
            ClusterIdentifier = DataSettings.ClusterIdentifier,
            Engine = DatabaseClusterEngine.AuroraPostgres(new AuroraPostgresClusterEngineProps { Version = AuroraPostgresEngineVersion.VER_17_9 }),
            // One writer, no reader: a reader would wake with the writer and double the bill.
            Writer = ClusterInstance.ServerlessV2("Writer", new ServerlessV2ClusterInstanceProps
            {
                PubliclyAccessible = false,
                EnablePerformanceInsights = false,
            }),
            ServerlessV2MinCapacity = 0,
            ServerlessV2MaxCapacity = DataSettings.MaxCapacity,
            ServerlessV2AutoPauseDuration = Duration.Minutes(5),
            Vpc = vpc,
            VpcSubnets = new SubnetSelection { SubnetType = SubnetType.PRIVATE_ISOLATED },
            DefaultDatabaseName = DataSettings.DatabaseName,
            // Generated password in Secrets Manager (US$ 0.40/month): the Data API reads it from there.
            Credentials = Credentials.FromGeneratedSecret("gamelens_admin", new CredentialsBaseOptions { SecretName = DataSettings.SecretName }),
            EnableDataApi = true,
            StorageEncrypted = true,
            Backup = new BackupProps { Retention = Duration.Days(1) },
            // Jobs and paid embeddings would be lost: `cdk destroy` keeps a final snapshot, and the
            // owner must switch deletion protection off first (README, "Teardown").
            DeletionProtection = true,
            RemovalPolicy = RemovalPolicy.SNAPSHOT,
        });

        Access = new DatabaseAccess(cluster, cluster.Secret!, DataSettings.DatabaseName);

        new CfnOutput(this, "ClusterArn", new CfnOutputProps { Value = cluster.ClusterArn });
        new CfnOutput(this, "SecretArn", new CfnOutputProps { Value = cluster.Secret!.SecretArn });
        new CfnOutput(this, "DatabaseName", new CfnOutputProps { Value = DataSettings.DatabaseName });
    }
}
