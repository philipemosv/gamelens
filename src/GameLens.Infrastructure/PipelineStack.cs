using Amazon.CDK;
using Amazon.CDK.AWS.CloudWatch;
using Amazon.CDK.AWS.CloudWatch.Actions;
using Amazon.CDK.AWS.IAM;
using Amazon.CDK.AWS.Lambda;
using Amazon.CDK.AWS.Lambda.EventSources;
using Amazon.CDK.AWS.Logs;
using Amazon.CDK.AWS.S3;
using Amazon.CDK.AWS.Scheduler;
using Amazon.CDK.AWS.Scheduler.Targets;
using Amazon.CDK.AWS.SNS;
using Amazon.CDK.AWS.SNS.Subscriptions;
using Amazon.CDK.AWS.SQS;

using Constructs;

namespace GameLens.Infrastructure;

public sealed class PipelineStackProps : StackProps
{
    public required IBucket SiteBucket { get; init; }

    public required DatabaseAccess Database { get; init; }

    /// <summary>Folder with the published functions (becomes the zip).</summary>
    public required string FunctionsAsset { get; init; }

    /// <summary>Receives dead-letter alarms. Passed at deploy time (-c alertEmail=...), never committed.</summary>
    public string? AlertEmail { get; init; }
}

/// <summary>
/// On-demand analysis (D-040): request → queue "collect" → Lambda Collector (Steam, free) →
/// queue "analyze" → Lambda Analyzer (Bedrock + DeepSeek, paid) → report on the site.
/// Each queue has a dead-letter queue and an alarm on it. Both functions move the job in the
/// database and publish its status file (D-043). A weekly function imports the Steam catalog.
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
            // Review text is only kept as long as an analysis may need it again. Exception: eval/,
            // the frozen samples of the AI evaluation in CI, kept until replaced on purpose (D-052).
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
        var collect = QueueWithDeadLetter(PipelineSettings.CollectQueueName, Duration.Minutes(10), PipelineSettings.CollectMaxReceiveCount, alerts);
        var analyze = QueueWithDeadLetter(PipelineSettings.AnalyzeQueueName, Duration.Minutes(15), PipelineSettings.AnalyzeMaxReceiveCount, alerts);

        var code = Code.FromAsset(props.FunctionsAsset);
        var collector = LambdaFunctions.New(this, "Collector", PipelineSettings.CollectQueueName, "CollectFunction", code, 512, Duration.Minutes(10),
            new Dictionary<string, string>
            {
                ["GAMELENS_DATA_BUCKET"] = data.BucketName,
                ["GAMELENS_SITE_BUCKET"] = props.SiteBucket.BucketName,
                ["GAMELENS_ANALYZE_QUEUE_URL"] = analyze.QueueUrl,
                ["GAMELENS_MAX_RECEIVE_COUNT"] = PipelineSettings.CollectMaxReceiveCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }, $"GameLens collector (queue {PipelineSettings.CollectQueueName})");
        var analyzer = LambdaFunctions.New(this, "Analyzer", PipelineSettings.AnalyzeQueueName, "AnalyzeFunction", code, 1024, Duration.Minutes(15),
            new Dictionary<string, string>
            {
                ["GAMELENS_DATA_BUCKET"] = data.BucketName,
                ["GAMELENS_SITE_BUCKET"] = props.SiteBucket.BucketName,
                ["GAMELENS_DEEPSEEK_KEY_PARAMETER"] = PipelineSettings.DeepSeekKeyParameter,
                ["GAMELENS_MAX_RECEIVE_COUNT"] = PipelineSettings.AnalyzeMaxReceiveCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }, $"GameLens analyzer (queue {PipelineSettings.AnalyzeQueueName})");
        LambdaFunctions.AddDatabase(collector, props.Database);
        LambdaFunctions.AddDatabase(analyzer, props.Database);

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
        var status = props.SiteBucket.ArnForObjects("data/status/*");
        Allow(collector, ["s3:ListBucket"], data.BucketArn);
        Allow(collector, ["s3:PutObject"], status);
        Allow(collector, ["s3:GetObject", "s3:PutObject"], data.ArnForObjects("snapshots/*"));
        Allow(collector, ["s3:PutObject"], data.ArnForObjects("status/*"));
        analyze.GrantSendMessages(collector);

        Allow(analyzer, ["s3:ListBucket"], data.BucketArn);
        Allow(analyzer, ["s3:GetObject"], data.ArnForObjects("snapshots/*"));
        Allow(analyzer, ["s3:GetObject", "s3:PutObject"], data.ArnForObjects("analysis/*"), data.ArnForObjects("cache/*"));
        Allow(analyzer, ["s3:PutObject"], data.ArnForObjects("status/*"));
        Allow(analyzer, ["s3:ListBucket"], props.SiteBucket.BucketArn);
        Allow(analyzer, ["s3:GetObject", "s3:PutObject"], props.SiteBucket.ArnForObjects("data/reports/*"), props.SiteBucket.ArnForObjects("data/games.json"));
        Allow(analyzer, ["s3:PutObject"], status);
        Allow(analyzer, ["bedrock:InvokeModel"], PipelineSettings.EmbeddingModelArn);
        // The AWS-managed key aws/ssm decrypts for any principal of the account through SSM: no kms grant needed.
        Allow(analyzer, ["ssm:GetParameter"], Parameter(PipelineSettings.DeepSeekKeyParameter));

        var importer = CatalogImporter(code, props);

        // Terminal failures (cost cap, refused key, no reviews) are acknowledged, so they never reach
        // a dead-letter queue: every Error log line also counts here and raises the same alert.
        var errors = new Metric(new MetricProps
        {
            Namespace = "GameLens",
            MetricName = "PipelineErrors",
            Statistic = "Sum",
            Period = Duration.Minutes(5),
        });
        foreach (var function in new[] { collector, analyzer, importer })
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
            AlarmName = PipelineSettings.PipelineErrorsAlarm,
            AlarmDescription = "A pipeline function logged an error (a request was rejected, or a message is invalid). See its log group.",
            Metric = errors,
            Threshold = 1,
            ComparisonOperator = ComparisonOperator.GREATER_THAN_OR_EQUAL_TO_THRESHOLD,
            EvaluationPeriods = 1,
            TreatMissingData = TreatMissingData.NOT_BREACHING,
        });
        errorAlarm.AddAlarmAction(new SnsAction(alerts));

        // A crash of the importer (an unhandled exception) is not a JSON log line: count invocations that failed.
        var importFailed = new Alarm(this, "CatalogImportFailedAlarm", new AlarmProps
        {
            AlarmName = PipelineSettings.CatalogImportFailedAlarm,
            AlarmDescription = "The weekly Steam catalog import failed. Search keeps the previous catalog. See /aws/lambda/" + PipelineSettings.ImporterName,
            Metric = importer.MetricErrors(new MetricOptions { Period = Duration.Hours(1), Statistic = "Sum" }),
            Threshold = 1,
            ComparisonOperator = ComparisonOperator.GREATER_THAN_OR_EQUAL_TO_THRESHOLD,
            EvaluationPeriods = 1,
            TreatMissingData = TreatMissingData.NOT_BREACHING,
        });
        importFailed.AddAlarmAction(new SnsAction(alerts));

        // The cost risk of a scale-to-zero database is one that never pauses (D-043). The metric
        // reads 0 while paused: a minimum above 0 for hours means something keeps it awake.
        var awake = new Alarm(this, "DatabaseAwakeAlarm", new AlarmProps
        {
            AlarmName = PipelineSettings.DatabaseAwakeAlarm,
            AlarmDescription = $"The database has not paused for {DataSettings.AwakeAlarmHours} hours: something keeps calling it. It costs about US$ 0.12 per ACU-hour.",
            Metric = new Metric(new MetricProps
            {
                Namespace = "AWS/RDS",
                MetricName = "ServerlessDatabaseCapacity",
                DimensionsMap = new Dictionary<string, string> { ["DBClusterIdentifier"] = DataSettings.ClusterIdentifier },
                Statistic = "Minimum",
                Period = Duration.Hours(1),
            }),
            Threshold = 0,
            ComparisonOperator = ComparisonOperator.GREATER_THAN_THRESHOLD,
            EvaluationPeriods = DataSettings.AwakeAlarmHours,
            TreatMissingData = TreatMissingData.NOT_BREACHING,
        });
        awake.AddAlarmAction(new SnsAction(alerts));

        new CfnOutput(this, "CollectQueueUrl", new CfnOutputProps { Value = collect.QueueUrl });
        // The AI evaluation in CI reads its fixtures and nothing else (D-052). Only runs in the GitHub
        // environment "eval" of this repository: a workflow edited in a pull request that drops the
        // environment gets neither this role nor the DeepSeek key, which is an environment secret.
        var evalRole = new Role(this, "GitHubEval", new RoleProps
        {
            RoleName = PipelineSettings.EvalRoleName,
            Description = "GitHub Actions (eval environment of this repo) reads the AI evaluation fixtures",
            AssumedBy = new WebIdentityPrincipal(GitHubOidcStack.ProviderArn(this), new Dictionary<string, object>
            {
                ["StringEquals"] = new Dictionary<string, object>
                {
                    [$"{SiteSettings.GitHubOidcHost}:aud"] = SiteSettings.GitHubAudience,
                    [$"{SiteSettings.GitHubOidcHost}:sub"] = PipelineSettings.EvalSubject,
                },
            }),
            MaxSessionDuration = Duration.Hours(1),
        });
        evalRole.AddToPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Actions = ["s3:GetObject"],
            Resources = [data.ArnForObjects(PipelineSettings.EvalPrefix + "*")],
        }));

        new CfnOutput(this, "DataBucketName", new CfnOutputProps { Value = data.BucketName });
        new CfnOutput(this, "EvalRoleArn", new CfnOutputProps { Value = evalRole.RoleArn });
    }

    private Queue QueueWithDeadLetter(string name, Duration functionTimeout, int maxReceiveCount, ITopic alerts)
    {
        var deadLetter = new Queue(this, Id(name) + "DeadLetter", new QueueProps
        {
            QueueName = PipelineSettings.DeadLetterQueue(name),
            RetentionPeriod = Duration.Days(14),
            EnforceSSL = true,
        });
        var alarm = new Alarm(this, Id(name) + "DeadLetterAlarm", new AlarmProps
        {
            AlarmName = PipelineSettings.DeadLetterAlarm(name),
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

    /// <summary>
    /// Weekly: Steam catalog → database (validation and names for the API) and search shards on
    /// the site. Monday 06:00 UTC, through EventBridge Scheduler (14 million invocations a month
    /// free). Async invocation: one retry by Lambda, then the failure alarm.
    /// </summary>
    private Function CatalogImporter(Code code, PipelineStackProps props)
    {
        var importer = LambdaFunctions.New(this, "Importer", PipelineSettings.ImporterName, "ImportCatalogFunction", code, 1024, Duration.Minutes(10),
            new Dictionary<string, string>
            {
                ["GAMELENS_SITE_BUCKET"] = props.SiteBucket.BucketName,
                ["GAMELENS_STEAM_KEY_PARAMETER"] = PipelineSettings.SteamKeyParameter,
            }, "GameLens weekly Steam catalog import");
        importer.ConfigureAsyncInvoke(new EventInvokeConfigOptions { RetryAttempts = 1, MaxEventAge = Duration.Hours(1) });
        LambdaFunctions.AddDatabase(importer, props.Database);
        Allow(importer, ["ssm:GetParameter"], Parameter(PipelineSettings.SteamKeyParameter));
        Allow(importer, ["s3:ListBucket"], props.SiteBucket.BucketArn);
        Allow(importer, ["s3:GetObject", "s3:PutObject", "s3:DeleteObject"], props.SiteBucket.ArnForObjects("data/catalog/*"));

        new Schedule(this, "CatalogSchedule", new ScheduleProps
        {
            ScheduleName = "gamelens-catalog-weekly",
            Description = "Weekly import of the Steam catalog (search suggestions)",
            Schedule = Amazon.CDK.AWS.Scheduler.ScheduleExpression.Cron(new CronOptionsWithTimezone { WeekDay = "MON", Hour = "6", Minute = "0" }),
            Target = new LambdaInvoke(importer, new ScheduleTargetBaseProps { RetryAttempts = 0 }),
        });
        return importer;
    }

    private string Parameter(string name) => Arn.Format(new ArnComponents
    {
        Service = "ssm",
        Resource = "parameter",
        ResourceName = name.TrimStart('/'),
    }, this);

    private static void Allow(Function function, string[] actions, params string[] resources) => LambdaFunctions.Allow(function, actions, resources);

    private static string Id(string queueName) =>
        string.Concat(queueName.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
}
