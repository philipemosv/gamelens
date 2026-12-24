using System.Text.Json;

using Amazon.CDK;
using Amazon.CDK.Assertions;

using Match = Amazon.CDK.Assertions.Match;

namespace GameLens.Infrastructure.Tests;

public sealed class PipelineStackTests
{
    private static Template Synth(string? alertEmail = null) => TestStacks.Build(alertEmail).Pipeline;

    private static readonly string[] Arm64 = ["arm64"];

    private static readonly Lazy<Template> Pipeline = new(() => TestStacks.Pipeline);

    private static Dictionary<string, object> Props(params (string Key, object Value)[] items) => items.ToDictionary(i => i.Key, i => i.Value);

    private static IEnumerable<JsonElement> Resources(string type) =>
        JsonSerializer.SerializeToElement(Pipeline.Value.ToJSON()).GetProperty("Resources").EnumerateObject()
            .Select(r => r.Value).Where(r => r.GetProperty("Type").GetString() == type);

    [Theory]
    [InlineData("gamelens-collect", 3600, 5)]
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
    [InlineData("gamelens-collect", 600, 512)]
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

    private const string Site = "Site:ExportsOutputFnGetAttSiteBucket397A1860ArnB404F589";
    private const string Cluster = "arn:AWS::Partition:rds:us-east-2:111122223333:cluster:Data:ExportsOutputRefDatabaseB269D8BB88F4B1C4";
    private const string Secret = "Data:ExportsOutputRefDatabaseSecretAttachmentE5D1B020633AEB73";

    [Fact]
    public void Collector_CanOnlyWriteSnapshotsAndStatus_QueueTheAnalysis_AndMoveJobs()
    {
        Assert.Equal(
        [
            $"rds-data:ExecuteStatement on {Cluster}",
            "s3:GetObject on DataBucketE3889A50/snapshots/*",
            "s3:ListBucket on DataBucketE3889A50",
            "s3:PutObject on DataBucketE3889A50/snapshots/*",
            "s3:PutObject on DataBucketE3889A50/status/*",
            $"s3:PutObject on {Site}/data/status/*",
            $"secretsmanager:GetSecretValue on {Secret}",
            "sqs:ChangeMessageVisibility on GamelensCollect4AAAFA0A",
            "sqs:DeleteMessage on GamelensCollect4AAAFA0A",
            "sqs:GetQueueAttributes on GamelensAnalyze2309865D",
            "sqs:GetQueueAttributes on GamelensCollect4AAAFA0A",
            "sqs:GetQueueUrl on GamelensAnalyze2309865D",
            "sqs:GetQueueUrl on GamelensCollect4AAAFA0A",
            "sqs:ReceiveMessage on GamelensCollect4AAAFA0A",
            "sqs:SendMessage on GamelensAnalyze2309865D",
        ], Grants("Collector"));
    }

    [Fact]
    public void Analyzer_CanCallOnlyCohere_ReadOnlyItsKey_AndWriteOnlyReportsOnTheSite()
    {
        Assert.Equal(
        [
            "bedrock:InvokeModel on arn:aws:bedrock:us-east-1::foundation-model/cohere.embed-v4:0",
            $"rds-data:ExecuteStatement on {Cluster}",
            "s3:GetObject on DataBucketE3889A50/analysis/*",
            "s3:GetObject on DataBucketE3889A50/cache/*",
            "s3:GetObject on DataBucketE3889A50/snapshots/*",
            $"s3:GetObject on {Site}/data/games.json",
            $"s3:GetObject on {Site}/data/reports/*",
            "s3:ListBucket on DataBucketE3889A50",
            $"s3:ListBucket on {Site}",
            "s3:PutObject on DataBucketE3889A50/analysis/*",
            "s3:PutObject on DataBucketE3889A50/cache/*",
            "s3:PutObject on DataBucketE3889A50/status/*",
            $"s3:PutObject on {Site}/data/games.json",
            $"s3:PutObject on {Site}/data/reports/*",
            $"s3:PutObject on {Site}/data/status/*",
            $"secretsmanager:GetSecretValue on {Secret}",
            "sqs:ChangeMessageVisibility on GamelensAnalyze2309865D",
            "sqs:DeleteMessage on GamelensAnalyze2309865D",
            "sqs:GetQueueAttributes on GamelensAnalyze2309865D",
            "sqs:GetQueueUrl on GamelensAnalyze2309865D",
            "sqs:ReceiveMessage on GamelensAnalyze2309865D",
            "ssm:GetParameter on arn:AWS::Partition:ssm:us-east-2:111122223333:parameter/gamelens/deepseek-api-key",
        ], Grants("Analyzer"));
    }

    [Fact]
    public void Importer_ReadsOnlyTheSteamKey_AndWritesOnlyCatalogFiles()
    {
        Assert.Equal(
        [
            $"rds-data:ExecuteStatement on {Cluster}",
            $"s3:DeleteObject on {Site}/data/catalog/*",
            $"s3:GetObject on {Site}/data/catalog/*",
            $"s3:ListBucket on {Site}",
            $"s3:PutObject on {Site}/data/catalog/*",
            $"secretsmanager:GetSecretValue on {Secret}",
            "ssm:GetParameter on arn:AWS::Partition:ssm:us-east-2:111122223333:parameter/gamelens/steam-api-key",
        ], Grants("Importer"));
    }

    [Fact]
    public void Importer_RunsWeekly_AndAlarmsWhenItFails()
    {
        Pipeline.Value.HasResourceProperties("AWS::Scheduler::Schedule", Props(
            ("ScheduleExpression", "cron(0 6 ? * MON *)"),
            ("State", "ENABLED")));
        Pipeline.Value.HasResourceProperties("AWS::CloudWatch::Alarm", Props(("AlarmName", "gamelens-catalog-import-failed"), ("MetricName", "Errors")));
    }

    [Fact]
    public void Database_AwakeForThreeHours_RaisesAnAlarm()
    {
        Pipeline.Value.HasResourceProperties("AWS::CloudWatch::Alarm", Props(
            ("AlarmName", "gamelens-database-awake"),
            ("MetricName", "ServerlessDatabaseCapacity"),
            ("Statistic", "Minimum"),
            ("Period", 3600),
            ("EvaluationPeriods", 3),
            ("Threshold", 0),
            ("ComparisonOperator", "GreaterThanThreshold")));
    }

    [Theory]
    [InlineData("gamelens-collect", "5")]
    [InlineData("gamelens-analyze", "3")]
    public void Worker_KnowsItsQueueMaxReceiveCount(string name, string maxReceiveCount)
    {
        Pipeline.Value.HasResourceProperties("AWS::Lambda::Function", Props(
            ("FunctionName", name),
            ("Environment", Props(("Variables", Match.ObjectLike(Props(("GAMELENS_MAX_RECEIVE_COUNT", maxReceiveCount))))))));
    }

    [Fact]
    public void ErrorLogs_FromEveryFunction_RaiseAnAlarm()
    {
        var filters = Resources("AWS::Logs::MetricFilter").Select(f => f.GetProperty("Properties")).ToList();

        Assert.Equal(3, filters.Count);
        Assert.All(filters, f => Assert.Equal("{ $.LogLevel = \"Error\" }", f.GetProperty("FilterPattern").GetString()));
        Pipeline.Value.HasResourceProperties("AWS::CloudWatch::Alarm", Props(("AlarmName", "gamelens-pipeline-errors"), ("MetricName", "PipelineErrors")));
    }

    [Fact]
    public void Alerts_EmailOnlyWhenGivenAtDeploy()
    {
        Pipeline.Value.ResourceCountIs("AWS::SNS::Subscription", 0);
        Synth("owner@example.com").HasResourceProperties("AWS::SNS::Subscription", Props(("Protocol", "email"), ("Endpoint", "owner@example.com")));
    }

    [Fact]
    public void EvalRole_TrustsOnlyTheEvalEnvironmentOfThisRepo()
    {
        Pipeline.Value.HasResourceProperties("AWS::IAM::Role", Props(
            ("RoleName", "gamelens-eval-ci"),
            ("MaxSessionDuration", 3600),
            ("AssumeRolePolicyDocument", Props(("Statement", new object[]
            {
                Match.ObjectLike(Props(
                    ("Action", "sts:AssumeRoleWithWebIdentity"),
                    ("Condition", Props(("StringEquals", Props(
                        ("token.actions.githubusercontent.com:aud", "sts.amazonaws.com"),
                        ("token.actions.githubusercontent.com:sub", "repo:philipemosv@19894872/gamelens@1507639964:environment:eval"))))))),
            }), ("Version", "2012-10-17")))));
    }

    [Fact]
    public void EvalRole_CanOnlyReadTheFixtures()
    {
        var resources = JsonSerializer.SerializeToElement(Pipeline.Value.ToJSON()).GetProperty("Resources");
        var policy = Assert.Single(resources.EnumerateObject(), r => r.Value.GetProperty("Type").GetString() == "AWS::IAM::Policy"
            && r.Value.GetProperty("Properties").GetProperty("Roles").GetRawText().Contains("GitHubEval", StringComparison.Ordinal)).Value;
        var statement = Assert.Single(policy.GetProperty("Properties").GetProperty("PolicyDocument").GetProperty("Statement").EnumerateArray());

        Assert.Equal("s3:GetObject", statement.GetProperty("Action").GetString());
        Assert.Equal("Allow", statement.GetProperty("Effect").GetString());
        Assert.Contains("/eval/*", statement.GetProperty("Resource").GetRawText(), StringComparison.Ordinal);
    }
}
