using Amazon.CDK;
using Amazon.CDK.AWS.CloudWatch;
using Amazon.CDK.AWS.CloudWatch.Actions;
using Amazon.CDK.AWS.IAM;
using Amazon.CDK.AWS.Lambda;
using Amazon.CDK.AWS.Lambda.EventSources;
using Amazon.CDK.AWS.Logs;
using Amazon.CDK.AWS.S3;
using Amazon.CDK.AWS.SNS;
using Amazon.CDK.AWS.SNS.Subscriptions;
using Amazon.CDK.AWS.SQS;

using Constructs;

namespace GameLens.Infrastructure;

public sealed class PipelineStackProps : StackProps
{
    public required IBucket SiteBucket { get; init; }

    /// <summary>Folder with the published functions (becomes the zip).</summary>
    public required string FunctionsAsset { get; init; }

    /// <summary>Receives dead-letter alarms. Passed at deploy time (-c alertEmail=...), never committed.</summary>
    public string? AlertEmail { get; init; }
}

/// <summary>
/// On-demand analysis (D-040): request → queue "collect" → Lambda Collector (Steam, free) →
/// queue "analyze" → Lambda Analyzer (Bedrock + DeepSeek, paid) → report on the site.
/// Each queue has a dead-letter queue and an alarm on it.
/// </summary>
public sealed class PipelineStack : Stack
{
    public PipelineStack(Construct scope, string id, PipelineStackProps props)
        : base(scope, id, props)
    {
        var data = new Bucket(this, "DataBucket", new BucketProps
        {
            BlockPublicAccess = BlockPublicAccess.BLOCK_ALL,
            Encryption = BucketEncryption.S3_MANAGED,
            EnforceSSL = true,
            ObjectOwnership = ObjectOwnership.BUCKET_OWNER_ENFORCED,
            // Review text is only kept as long as an analysis may need it again.
            LifecycleRules =
            [
                new LifecycleRule { Id = "expire-snapshots", Prefix = "snapshots/", Expiration = Duration.Days(90) },
                new LifecycleRule { Id = "expire-status", Prefix = "status/", Expiration = Duration.Days(90) },
            ],
            // Snapshots and caches can be rebuilt (the cache costs money again). Empty it before `cdk destroy`.
            RemovalPolicy = RemovalPolicy.DESTROY,
        });

        var alerts = new Topic(this, "Alerts", new TopicProps { TopicName = "gamelens-alerts", EnforceSSL = true });
        if (!string.IsNullOrWhiteSpace(props.AlertEmail))
        {
            alerts.AddSubscription(new EmailSubscription(props.AlertEmail));
        }

        // Visibility timeout = 6 × function timeout (AWS guidance): room for retries if the function is throttled.
        var collect = QueueWithDeadLetter(PipelineSettings.CollectQueueName, Duration.Minutes(10), maxReceiveCount: 5, alerts);
        // 3, not the recommended 5: every analysis attempt may pay for uncached calls.
        var analyze = QueueWithDeadLetter(PipelineSettings.AnalyzeQueueName, Duration.Minutes(15), maxReceiveCount: 3, alerts);

        var code = Code.FromAsset(props.FunctionsAsset);
        var collector = NewFunction("Collector", PipelineSettings.CollectQueueName, "CollectFunction", code, memoryMb: 512, Duration.Minutes(10),
            new Dictionary<string, string>
            {
                ["GAMELENS_DATA_BUCKET"] = data.BucketName,
                ["GAMELENS_ANALYZE_QUEUE_URL"] = analyze.QueueUrl,
            });
        var analyzer = NewFunction("Analyzer", PipelineSettings.AnalyzeQueueName, "AnalyzeFunction", code, memoryMb: 1024, Duration.Minutes(15),
            new Dictionary<string, string>
            {
                ["GAMELENS_DATA_BUCKET"] = data.BucketName,
                ["GAMELENS_SITE_BUCKET"] = props.SiteBucket.BucketName,
                ["GAMELENS_DEEPSEEK_KEY_PARAMETER"] = PipelineSettings.DeepSeekKeyParameter,
            });

        // Maximum concurrency on the event source (not reserved concurrency, which makes Lambda
        // throttle and can drop messages): at most 2 instances of each function read their queue.
        foreach (var (function, queue) in new[] { (collector, collect), (analyzer, analyze) })
        {
            function.AddEventSource(new SqsEventSource(queue, new SqsEventSourceProps
            {
                BatchSize = 1,
                MaxConcurrency = PipelineSettings.MaxConcurrency,
                ReportBatchItemFailures = true,
            }));
        }

        // Least privilege. ListBucket makes a missing key a 404 instead of a 403.
        Allow(collector, ["s3:ListBucket"], data.BucketArn);
        Allow(collector, ["s3:GetObject", "s3:PutObject"], data.ArnForObjects("snapshots/*"));
        Allow(collector, ["s3:PutObject"], data.ArnForObjects("status/*"));
        analyze.GrantSendMessages(collector);

        Allow(analyzer, ["s3:ListBucket"], data.BucketArn);
        Allow(analyzer, ["s3:GetObject"], data.ArnForObjects("snapshots/*"));
        Allow(analyzer, ["s3:GetObject", "s3:PutObject"], data.ArnForObjects("analysis/*"), data.ArnForObjects("cache/*"));
        Allow(analyzer, ["s3:PutObject"], data.ArnForObjects("status/*"));
        Allow(analyzer, ["s3:ListBucket"], props.SiteBucket.BucketArn);
        Allow(analyzer, ["s3:GetObject", "s3:PutObject"], props.SiteBucket.ArnForObjects("data/reports/*"), props.SiteBucket.ArnForObjects("data/games.json"));
        Allow(analyzer, ["bedrock:InvokeModel"], PipelineSettings.EmbeddingModelArn);
        // The AWS-managed key aws/ssm decrypts for any principal of the account through SSM: no kms grant needed.
        Allow(analyzer, ["ssm:GetParameter"], Arn.Format(new ArnComponents
        {
            Service = "ssm",
            Resource = "parameter",
            ResourceName = PipelineSettings.DeepSeekKeyParameter.TrimStart('/'),
        }, this));

        // Terminal failures (cost cap, refused key, no reviews) are acknowledged, so they never reach
        // a dead-letter queue: every Error log line also counts here and raises the same alert.
        var errors = new Metric(new MetricProps
        {
            Namespace = "GameLens",
            MetricName = "PipelineErrors",
            Statistic = "Sum",
            Period = Duration.Minutes(5),
        });
        foreach (var function in new[] { collector, analyzer })
        {
            new MetricFilter(this, function.Node.Id + "Errors", new MetricFilterProps
            {
                LogGroup = function.LogGroup,
                FilterPattern = FilterPattern.StringValue("$.LogLevel", "=", "Error"),
                MetricNamespace = errors.Namespace,
                MetricName = errors.MetricName,
                MetricValue = "1",
            });
        }

        var errorAlarm = new Alarm(this, "PipelineErrorsAlarm", new AlarmProps
        {
            AlarmName = "gamelens-pipeline-errors",
            AlarmDescription = "A pipeline function logged an error (a request was rejected, or a message is invalid). See its log group.",
            Metric = errors,
            Threshold = 1,
            ComparisonOperator = ComparisonOperator.GREATER_THAN_OR_EQUAL_TO_THRESHOLD,
            EvaluationPeriods = 1,
            TreatMissingData = TreatMissingData.NOT_BREACHING,
        });
        errorAlarm.AddAlarmAction(new SnsAction(alerts));

        new CfnOutput(this, "CollectQueueUrl", new CfnOutputProps { Value = collect.QueueUrl });
        new CfnOutput(this, "DataBucketName", new CfnOutputProps { Value = data.BucketName });
    }

    private Queue QueueWithDeadLetter(string name, Duration functionTimeout, int maxReceiveCount, ITopic alerts)
    {
        var deadLetter = new Queue(this, Id(name) + "DeadLetter", new QueueProps
        {
            QueueName = name + "-dlq",
            RetentionPeriod = Duration.Days(14),
            EnforceSSL = true,
        });
        var alarm = new Alarm(this, Id(name) + "DeadLetterAlarm", new AlarmProps
        {
            AlarmName = name + "-dlq-not-empty",
            AlarmDescription = $"A {name} message failed {maxReceiveCount} times and is waiting in {name}-dlq.",
            Metric = deadLetter.MetricApproximateNumberOfMessagesVisible(new MetricOptions { Period = Duration.Minutes(5), Statistic = "Maximum" }),
            Threshold = 1,
            ComparisonOperator = ComparisonOperator.GREATER_THAN_OR_EQUAL_TO_THRESHOLD,
            EvaluationPeriods = 1,
            TreatMissingData = TreatMissingData.NOT_BREACHING,
        });
        alarm.AddAlarmAction(new SnsAction(alerts));

        return new Queue(this, Id(name), new QueueProps
        {
            QueueName = name,
            VisibilityTimeout = Duration.Seconds(functionTimeout.ToSeconds() * 6),
            RetentionPeriod = Duration.Days(4),
            EnforceSSL = true,
            DeadLetterQueue = new DeadLetterQueue { Queue = deadLetter, MaxReceiveCount = maxReceiveCount },
        });
    }

    private Function NewFunction(string id, string name, string handlerClass, Code code, int memoryMb, Duration timeout, Dictionary<string, string> environment)
    {
        var logs = new LogGroup(this, id + "Logs", new LogGroupProps
        {
            LogGroupName = "/aws/lambda/" + name,
            // The default is "never expire": logs would be stored (and billed) forever.
            Retention = RetentionDays.TWO_WEEKS,
            RemovalPolicy = RemovalPolicy.DESTROY,
        });
        return new Function(this, id, new FunctionProps
        {
            FunctionName = name,
            Runtime = Runtime.DOTNET_10,
            Architecture = Architecture.ARM_64,
            Handler = $"GameLens.Functions::GameLens.Functions.{handlerClass}::HandleAsync",
            Code = code,
            MemorySize = memoryMb,
            Timeout = timeout,
            Environment = environment,
            LogGroup = logs,
            Description = $"GameLens {id.ToLowerInvariant()} (queue {name})",
        });
    }

    private static void Allow(Function function, string[] actions, params string[] resources) =>
        function.AddToRolePolicy(new PolicyStatement(new PolicyStatementProps { Actions = actions, Resources = resources }));

    private static string Id(string queueName) =>
        string.Concat(queueName.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
}
