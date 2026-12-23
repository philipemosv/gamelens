using System.Text.Json;

using Amazon.CDK;
using Amazon.CDK.Assertions;

using Match = Amazon.CDK.Assertions.Match;

namespace GameLens.Infrastructure.Tests;

public sealed class PipelineStackTests
{
    private static Template Synth(string? alertEmail = null)
    {
        var app = new App();
        var env = new Amazon.CDK.Environment { Account = "111122223333", Region = "us-east-2" };
        var site = new SiteStack(app, "Site", new StackProps { Env = env });
        var asset = Path.Combine(Path.GetTempPath(), "gamelens-functions-asset");
        Directory.CreateDirectory(asset);
        File.WriteAllText(Path.Combine(asset, "GameLens.Functions.dll"), "placeholder");
        return Template.FromStack(new PipelineStack(app, "Pipeline", new PipelineStackProps
        {
            Env = env,
            SiteBucket = site.Bucket,
            FunctionsAsset = asset,
            AlertEmail = alertEmail,
        }));
    }

    private static readonly string[] Arm64 = ["arm64"];

    private static readonly Lazy<Template> Pipeline = new(() => Synth());

    private static Dictionary<string, object> Props(params (string Key, object Value)[] items) => items.ToDictionary(i => i.Key, i => i.Value);

    private static IEnumerable<JsonElement> Resources(string type) =>
        JsonSerializer.SerializeToElement(Pipeline.Value.ToJSON()).GetProperty("Resources").EnumerateObject()
            .Select(r => r.Value).Where(r => r.GetProperty("Type").GetString() == type);

    [Theory]
    [InlineData("gamelens-collect", 1800, 5)]
    [InlineData("gamelens-analyze", 5400, 3)]
    public void Queue_HasSixTimesTheFunctionTimeout_AndADeadLetterQueue(string name, int visibility, int maxReceiveCount)
    {
        Pipeline.Value.HasResourceProperties("AWS::SQS::Queue", Props(
            ("QueueName", name),
            ("VisibilityTimeout", visibility),
            ("RedrivePolicy", Match.ObjectLike(Props(("maxReceiveCount", maxReceiveCount))))));
        Pipeline.Value.HasResourceProperties("AWS::SQS::Queue", Props(("QueueName", name + "-dlq"), ("MessageRetentionPeriod", 1_209_600)));
        Pipeline.Value.HasResourceProperties("AWS::CloudWatch::Alarm", Props(("AlarmName", name + "-dlq-not-empty"), ("Threshold", 1)));
    }

    [Fact]
    public void EventSources_ReadOneMessageAtATime_AtMostTwoInstances_ReportingPartialFailures()
    {
        var mappings = Resources("AWS::Lambda::EventSourceMapping").Select(m => m.GetProperty("Properties")).ToList();

        Assert.Equal(2, mappings.Count);
        Assert.All(mappings, m =>
        {
            Assert.Equal(1, m.GetProperty("BatchSize").GetInt32());
            Assert.Equal(2, m.GetProperty("ScalingConfig").GetProperty("MaximumConcurrency").GetInt32());
            Assert.Equal(["ReportBatchItemFailures"], m.GetProperty("FunctionResponseTypes").EnumerateArray().Select(t => t.GetString()));
        });
        Assert.DoesNotContain(Resources("AWS::Lambda::Function"), f => f.GetProperty("Properties").TryGetProperty("ReservedConcurrentExecutions", out _));
    }

    [Theory]
    [InlineData("gamelens-collect", 300, 512)]
    [InlineData("gamelens-analyze", 900, 1024)]
    public void Function_RunsDotnet10OnArm_WithLogsKeptTwoWeeks(string name, int timeout, int memory)
    {
        Pipeline.Value.HasResourceProperties("AWS::Lambda::Function", Props(
            ("FunctionName", name), ("Runtime", "dotnet10"), ("Architectures", Arm64), ("Timeout", timeout), ("MemorySize", memory)));
        Pipeline.Value.HasResourceProperties("AWS::Logs::LogGroup", Props(("LogGroupName", "/aws/lambda/" + name), ("RetentionInDays", 14)));
    }

    [Fact]
    public void DataBucket_IsPrivate_AndExpiresReviewText()
    {
        Pipeline.Value.HasResourceProperties("AWS::S3::Bucket", Props(
            ("PublicAccessBlockConfiguration", Props(("BlockPublicAcls", true), ("BlockPublicPolicy", true), ("IgnorePublicAcls", true), ("RestrictPublicBuckets", true))),
            ("LifecycleConfiguration", Match.ObjectLike(Props(("Rules", Match.ArrayWith([
                Match.ObjectLike(Props(("Prefix", "snapshots/"), ("ExpirationInDays", 90), ("Status", "Enabled"))),
            ])))))));
    }

    /// <summary>"action on resource" for every statement of the policies attached to one function's role.</summary>
    private static List<string> Grants(string function)
    {
        return [.. Resources("AWS::IAM::Policy")
            .Select(p => p.GetProperty("Properties"))
            .Where(p => p.GetProperty("Roles").GetRawText().Contains(function + "ServiceRole", StringComparison.Ordinal))
            .SelectMany(p => p.GetProperty("PolicyDocument").GetProperty("Statement").EnumerateArray())
            .SelectMany(st => Values(st.GetProperty("Action")).SelectMany(a => Values(st.GetProperty("Resource")).Select(r => $"{a} on {Short(r)}")))
            .Distinct()
            .Order(StringComparer.Ordinal)];

        static IEnumerable<JsonElement> Values(JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [e];
    }

    /// <summary>A resource without CloudFormation syntax: references become logical ids ("DataBucketE3889A50/snapshots/*").</summary>
    private static string Short(JsonElement resource)
    {
        if (resource.ValueKind == JsonValueKind.String)
        {
            return resource.GetString()!;
        }

        var (function, argument) = resource.EnumerateObject().Select(p => (p.Name, p.Value)).Single();
        return function switch
        {
            "Fn::Join" => string.Concat(argument[1].EnumerateArray().Select(Short)),
            "Fn::GetAtt" => argument[0].GetString()!,
            _ => argument.GetString()!,   // Ref, Fn::ImportValue
        };
    }

    [Fact]
    public void Collector_CanOnlyWriteSnapshotsAndQueueTheAnalysis()
    {
        var grants = Grants("Collector");

        Assert.Equal(
        [
            "s3:GetObject on DataBucket" + Suffix(grants, "s3:GetObject"),
        ], grants.Where(g => g.StartsWith("s3:GetObject", StringComparison.Ordinal)));
        Assert.Contains(grants, g => g.StartsWith("sqs:SendMessage on GamelensAnalyze", StringComparison.Ordinal) && !g.Contains("DeadLetter", StringComparison.Ordinal));
        Assert.DoesNotContain(grants, g => g.StartsWith("bedrock:", StringComparison.Ordinal) || g.StartsWith("ssm:", StringComparison.Ordinal));
        Assert.DoesNotContain(grants, g => g.Contains("SiteBucket", StringComparison.Ordinal));
        Assert.Equal(
            ["s3:GetObject", "s3:ListBucket", "s3:PutObject", "sqs:ChangeMessageVisibility", "sqs:DeleteMessage", "sqs:GetQueueAttributes",
             "sqs:GetQueueUrl", "sqs:ReceiveMessage", "sqs:SendMessage"],
            grants.Select(g => g.Split(' ')[0]).Distinct().Order(StringComparer.Ordinal));
    }

    private static string Suffix(List<string> grants, string action) =>
        grants.Single(g => g.StartsWith(action + " on DataBucket", StringComparison.Ordinal))[(action + " on DataBucket").Length..];

    [Fact]
    public void Analyzer_CanCallOnlyCohere_ReadOnlyItsKey_AndWriteOnlyReportsOnTheSite()
    {
        var grants = Grants("Analyzer");

        Assert.Equal(["bedrock:InvokeModel on arn:aws:bedrock:us-east-1::foundation-model/cohere.embed-v4:0"],
            grants.Where(g => g.StartsWith("bedrock:", StringComparison.Ordinal)));
        Assert.True(grants.Count(g => g.StartsWith("ssm:GetParameter on ", StringComparison.Ordinal) && g.EndsWith("parameter/gamelens/deepseek-api-key", StringComparison.Ordinal)) == 1,
            string.Join("\n", grants));
        Assert.DoesNotContain(grants, g => g.StartsWith("kms:", StringComparison.Ordinal) || g.StartsWith("sqs:SendMessage", StringComparison.Ordinal));
        var site = grants.Where(g => g.Contains("SiteBucket", StringComparison.Ordinal) && g.StartsWith("s3:PutObject", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, site.Count);
        Assert.Contains(site, g => g.EndsWith("/data/reports/*", StringComparison.Ordinal));
        Assert.Contains(site, g => g.EndsWith("/data/games.json", StringComparison.Ordinal));
        Assert.DoesNotContain(grants, g => g.Contains("s3:DeleteObject", StringComparison.Ordinal));
    }

    [Fact]
    public void Alerts_EmailOnlyWhenGivenAtDeploy()
    {
        Pipeline.Value.ResourceCountIs("AWS::SNS::Subscription", 0);
        Synth("owner@example.com").HasResourceProperties("AWS::SNS::Subscription", Props(("Protocol", "email"), ("Endpoint", "owner@example.com")));
    }
}
