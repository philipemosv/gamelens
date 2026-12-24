using Amazon.CDK;
using Amazon.CDK.AWS.Apigatewayv2;
using Amazon.CDK.AWS.CloudFront;
using Amazon.CDK.AWS.CloudWatch;

using Constructs;

namespace GameLens.Infrastructure;

/// <summary>
/// One CloudWatch dashboard (D-049): spend and usage, AI quality, infrastructure health, alarms.
/// In the site stack, which creates the HTTP API and the distribution; the pipeline's functions,
/// queues and alarms are named in <see cref="PipelineSettings"/>, so nothing is exported across
/// stacks. Free tier: 3 dashboards of up to 50 metrics each, 10 custom metrics.
/// </summary>
internal static class OperationsDashboard
{
    public const string Name = "GameLens";
    public const string Namespace = "GameLens";

    /// <summary>The custom metrics (GameLens.Pipeline.MetricNames): no dimensions, so one billed metric each.</summary>
    public static readonly string[] CustomMetrics =
    [
        "PipelineErrors", "AnalysisCostUsd", "AnswersRejected", "EmbeddingsReused", "AnalysisWaitSeconds",
        "JobsFailed", "AnalysesRequested", "RequestsRefused", "SteamThrottled",
    ];

    private const string BedrockRegion = "us-east-1";
    private const string EmbeddingModelId = "cohere.embed-v4:0";
    private const double DailySpendCapUsd = 2;
    private const double DailyRequestCap = 15;   // Requests:DailyLimit in appsettings.json (D-051)

    public static Dashboard Add(Construct scope, IHttpApi api, IDistribution distribution)
    {
        var day = Duration.Days(1);
        var hour = Duration.Hours(1);
        Metric Custom(string name, string statistic, string label, Duration? period = null) =>
            new(new MetricProps { Namespace = Namespace, MetricName = name, Statistic = statistic, Label = label, Period = period ?? day });
        Metric Lambda(string function, string name, string statistic, string? label = null) => new(new MetricProps
        {
            Namespace = "AWS/Lambda",
            MetricName = name,
            DimensionsMap = new Dictionary<string, string> { ["FunctionName"] = function },
            Statistic = statistic,
            Label = label ?? function,
            Period = hour,
        });
        Metric Queue(string queue, string name, string statistic) => new(new MetricProps
        {
            Namespace = "AWS/SQS",
            MetricName = name,
            DimensionsMap = new Dictionary<string, string> { ["QueueName"] = queue },
            Statistic = statistic,
            Label = queue,
            Period = hour,
        });
        Metric Bedrock(string name, string label) => new(new MetricProps
        {
            Namespace = "AWS/Bedrock",
            MetricName = name,
            DimensionsMap = new Dictionary<string, string> { ["ModelId"] = EmbeddingModelId },
            Statistic = "Sum",
            Label = label,
            Period = day,
            Region = BedrockRegion,
        });
        Metric CloudFront(string name, string statistic, string label) => new(new MetricProps
        {
            Namespace = "AWS/CloudFront",
            MetricName = name,
            DimensionsMap = new Dictionary<string, string> { ["DistributionId"] = distribution.DistributionId, ["Region"] = "Global" },
            Statistic = statistic,
            Label = label,
            Period = hour,
            Region = "us-east-1",   // CloudFront publishes its metrics there only.
        });
        GraphWidget Graph(string title, IMetric[] left, double? line = null, string? lineLabel = null, int width = 8, IMetric[]? right = null) => new(new GraphWidgetProps
        {
            Title = title,
            Left = left,
            Right = right,
            RightYAxis = right is null ? null : new YAxisProps { Min = 0, Label = "%" },
            Width = width,
            Height = 6,
            LeftAnnotations = line is null ? null : [new HorizontalAnnotation { Value = line.Value, Label = lineLabel, Color = Color.RED }],
            LeftYAxis = new YAxisProps { Min = 0 },
        });

        var queues = new[]
        {
            PipelineSettings.CollectQueueName, PipelineSettings.AnalyzeQueueName,
            PipelineSettings.DeadLetterQueue(PipelineSettings.CollectQueueName), PipelineSettings.DeadLetterQueue(PipelineSettings.AnalyzeQueueName),
        };

        var dashboard = new Dashboard(scope, "OperationsDashboard", new DashboardProps
        {
            DashboardName = Name,
            DefaultInterval = Duration.Days(14),
        });
        dashboard.AddWidgets(new TextWidget(new TextWidgetProps
        {
            Width = 24,
            Height = 3,
            Markdown = "## GameLens\n"
                + "Daily points are 24 h buckets and only approximate UTC days; the caps reset at 00:00 UTC, and the `spend` table is the authority (D-048). "
                + "**Cost**: measured spend of each analysis attempt, retries included (DeepSeek at peak prices, embeddings estimated). "
                + "**Completed**: analyses that reached ready (sample count of the wait); completed and failed include the owner's CLI jobs, requested and refused count only the site. **Wait**: request to ready. "
                + "**Rejected answers**: DeepSeek answers refused by validation and asked again. **Embeddings reused**: share of the sample already cached. "
                + "Custom metrics are emitted as Embedded Metric Format log lines (D-049).",
        }));
        dashboard.AddWidgets(
            Graph("Spend per day (US$)", [Custom("AnalysisCostUsd", "Sum", "measured spend")], DailySpendCapUsd, "daily spend cap"),
            Graph("Analyses per day", [
                Custom("AnalysesRequested", "Sum", "requested"),
                Custom("AnalysisWaitSeconds", "SampleCount", "completed"),
                Custom("JobsFailed", "Sum", "failed"),
                Custom("RequestsRefused", "Sum", "refused by a cap"),
            ], DailyRequestCap, "daily request cap"),
            Graph("Embedding tokens per day (Bedrock, real)", [Bedrock("InputTokenCount", "Cohere Embed v4 input tokens")]));
        dashboard.AddWidgets(
            Graph("Wait from request to report (s)", [
                Custom("AnalysisWaitSeconds", "Average", "average"),
                Custom("AnalysisWaitSeconds", "Maximum", "longest"),
            ], width: 6),
            Graph("AI answers rejected per day", [Custom("AnswersRejected", "Sum", "rejected and asked again")], width: 6),
            Graph("Embeddings reused (%)", [Custom("EmbeddingsReused", "Average", "share already cached")], width: 6),
            Graph("Throttling per day", [
                Custom("SteamThrottled", "Sum", "Steam 429 retries"),
                Bedrock("InvocationThrottles", "Bedrock throttles"),
                Custom("PipelineErrors", "Sum", "error log lines"),
            ], width: 6));
        dashboard.AddWidgets(
            Graph("Lambda errors and throttles", [
                .. PipelineSettings.FunctionNames.Select(f => Lambda(f, "Errors", "Sum")),
                Lambda(PipelineSettings.ApiFunctionName, "Throttles", "Sum", "gamelens-api throttled"),
            ], width: 6),
            Graph("Lambda duration, longest (ms)", [.. PipelineSettings.FunctionNames.Select(f => Lambda(f, "Duration", "Maximum"))], width: 6),
            Graph("Messages waiting", [.. queues.Select(q => Queue(q, "ApproximateNumberOfMessagesVisible", "Maximum"))], width: 6),
            Graph("Oldest message (s)", [.. queues.Take(2).Select(q => Queue(q, "ApproximateAgeOfOldestMessage", "Maximum"))], width: 6));
        dashboard.AddWidgets(
            Graph("API errors", [
                api.MetricClientError(new MetricOptions { Label = "4xx", Period = hour }),
                api.MetricServerError(new MetricOptions { Label = "5xx", Period = hour }),
            ]),
            Graph("API latency p90 (ms)", [api.MetricLatency(new MetricOptions { Statistic = "p90", Label = "p90", Period = hour })]),
            Graph("Database capacity (ACU, 0 = paused)", [new Metric(new MetricProps
            {
                Namespace = "AWS/RDS",
                MetricName = "ServerlessDatabaseCapacity",
                DimensionsMap = new Dictionary<string, string> { ["DBClusterIdentifier"] = DataSettings.ClusterIdentifier },
                Statistic = "Maximum",
                Label = "capacity",
                Period = hour,
            })]));
        dashboard.AddWidgets(
            Graph("Site requests (CloudFront)", [CloudFront("Requests", "Sum", "requests")], width: 12,
                right: [CloudFront("5xxErrorRate", "Average", "5xx rate (%)")]),
            new AlarmStatusWidget(new AlarmStatusWidgetProps
            {
                Title = "Alarms",
                Width = 12,
                Height = 6,
                Alarms = [.. PipelineSettings.AlarmNames.Select(name => Alarm.FromAlarmName(scope, "Dashboard" + name, name))],
            }));
        return dashboard;
    }
}
