namespace GameLens.Pipeline;

/// <summary>
/// The custom CloudWatch metrics (D-049): namespace <see cref="Namespace"/>, no dimensions, so each
/// name is exactly one billed metric (10 are free). A new name is a new metric: add it here only.
/// </summary>
public static class MetricNames
{
    public const string Namespace = "GameLens";

    /// <summary>Error log lines of the pipeline functions: a metric filter in the CDK, not emitted by code.</summary>
    public const string PipelineErrors = "PipelineErrors";

    /// <summary>Measured spend of one analysis attempt in US$ (the ledger, in micro-dollars, stays the authority).</summary>
    public const string AnalysisCostUsd = "AnalysisCostUsd";

    /// <summary>DeepSeek answers rejected by validation (or unreadable) and asked again, in one attempt.</summary>
    public const string AnswersRejected = "AnswersRejected";

    /// <summary>Percent of the sample's reviews whose embedding was already cached, in one attempt.</summary>
    public const string EmbeddingsReused = "EmbeddingsReused";

    /// <summary>Seconds from the request to a ready report: what a visitor waits. Its sample count is the number of analyses completed.</summary>
    public const string AnalysisWaitSeconds = "AnalysisWaitSeconds";

    /// <summary>Jobs that moved to failed (collect, analyze, or could not be queued); once per job.</summary>
    public const string JobsFailed = "JobsFailed";

    /// <summary>Site requests that created a job.</summary>
    public const string AnalysesRequested = "AnalysesRequested";

    /// <summary>Site requests refused by a daily or monthly cap, on count or on spend.</summary>
    public const string RequestsRefused = "RequestsRefused";

    /// <summary>Steam calls retried after an HTTP 429, in one collect attempt.</summary>
    public const string SteamThrottled = "SteamThrottled";

    public static readonly IReadOnlyList<string> All =
    [
        PipelineErrors, AnalysisCostUsd, AnswersRejected, EmbeddingsReused, AnalysisWaitSeconds,
        JobsFailed, AnalysesRequested, RequestsRefused, SteamThrottled,
    ];
}

/// <summary>CloudWatch units used here (the names CloudWatch expects).</summary>
public enum MetricUnit
{
    None,
    Count,
    Seconds,
    Percent,
}

public readonly record struct MetricValue(string Name, double Value, MetricUnit Unit);

/// <summary>Publishes metric values. In Lambda, one structured log line (Embedded Metric Format). Throws only for a name not in <see cref="MetricNames"/> (a bug, caught by tests).</summary>
public interface IMetrics
{
    /// <param name="requestId">Written next to the values for Logs Insights; never a dimension.</param>
    void Emit(IReadOnlyList<MetricValue> values, string? requestId = null, uint? appId = null);
}
