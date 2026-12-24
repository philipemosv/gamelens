using System.Text.Json;

using Amazon.CDK.Assertions;

namespace GameLens.Infrastructure.Tests;

public sealed class DataStackTests
{
    private static Dictionary<string, object> Props(params (string Key, object Value)[] items) => items.ToDictionary(i => i.Key, i => i.Value);

    [Fact]
    public void Cluster_PausesWhenIdle_IsCappedAtOneAcu_AndOffersTheDataApi()
    {
        TestStacks.Data.HasResourceProperties("AWS::RDS::DBCluster", Props(
            ("Engine", "aurora-postgresql"),
            ("EngineVersion", "17.9"),
            ("ServerlessV2ScalingConfiguration", Props(("MinCapacity", 0), ("MaxCapacity", 1), ("SecondsUntilAutoPause", 300))),
            ("EnableHttpEndpoint", true),
            ("StorageEncrypted", true),
            ("DeletionProtection", true)));
    }

    [Fact]
    public void Cluster_HasOneServerlessWriter_NotPublic()
    {
        TestStacks.Data.ResourceCountIs("AWS::RDS::DBInstance", 1);
        TestStacks.Data.HasResourceProperties("AWS::RDS::DBInstance", Props(("DBInstanceClass", "db.serverless"), ("PubliclyAccessible", false)));
    }

    [Fact]
    public void Vpc_HasNoNatNoInternetAndNoCustomResource()
    {
        TestStacks.Data.ResourceCountIs("AWS::EC2::NatGateway", 0);
        TestStacks.Data.ResourceCountIs("AWS::EC2::InternetGateway", 0);
        TestStacks.Data.ResourceCountIs("AWS::Lambda::Function", 0);
        var types = JsonSerializer.SerializeToElement(TestStacks.Data.ToJSON()).GetProperty("Resources").EnumerateObject()
            .Select(r => r.Value.GetProperty("Type").GetString()!);
        Assert.DoesNotContain(types, t => t.StartsWith("Custom::", StringComparison.Ordinal));
    }

    [Fact]
    public void Cluster_IsSnapshottedOnDelete()
    {
        TestStacks.Data.HasResource("AWS::RDS::DBCluster", Props(("DeletionPolicy", "Snapshot"), ("UpdateReplacePolicy", "Snapshot")));
    }
}
