using System.Globalization;
using System.Text.Json;

using GameLens.Pipeline;

using Microsoft.Extensions.Time.Testing;

namespace GameLens.Functions.Tests;

public sealed class EmfMetricsTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 24, 18, 0, 0, TimeSpan.Zero);

    private static (EmfMetrics Metrics, StringWriter Output) Create()
    {
        var output = new StringWriter();
        return (new EmfMetrics(output, new FakeTimeProvider(At)), output);
    }

    [Fact]
    public void Emit_WritesOneEmbeddedMetricLine_WithoutDimensions()
    {
        var (metrics, output) = Create();

        metrics.Emit([new(MetricNames.AnalysisCostUsd, 0.0797, MetricUnit.None), new(MetricNames.AnswersRejected, 2, MetricUnit.Count)], "req-1", 1145350);

        var line = Assert.Single(output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        using var json = JsonDocument.Parse(line);
        var root = json.RootElement;
        var aws = root.GetProperty("_aws");
        Assert.Equal(At.ToUnixTimeMilliseconds(), aws.GetProperty("Timestamp").GetInt64());
        var directive = Assert.Single(aws.GetProperty("CloudWatchMetrics").EnumerateArray());
        Assert.Equal("GameLens", directive.GetProperty("Namespace").GetString());
        Assert.Empty(Assert.Single(directive.GetProperty("Dimensions").EnumerateArray()).EnumerateArray());
        Assert.Equal(["AnalysisCostUsd:None", "AnswersRejected:Count"],
            directive.GetProperty("Metrics").EnumerateArray().Select(m => $"{m.GetProperty("Name").GetString()}:{m.GetProperty("Unit").GetString()}"));
        Assert.False(directive.GetProperty("Metrics")[0].TryGetProperty("StorageResolution", out _));
        Assert.Equal(0.0797, root.GetProperty("AnalysisCostUsd").GetDouble());
        Assert.Equal("req-1", root.GetProperty("RequestId").GetString());
        Assert.Equal(1145350u, root.GetProperty("AppId").GetUInt32());
    }

    [Fact]
    public void Emit_ThroughAWriterThatPrefixesWriteLine_StillStartsWithTheJson()
    {
        var output = new LambdaLikeWriter();

        new EmfMetrics(output, new FakeTimeProvider(At)).Emit([new(MetricNames.JobsFailed, 1, MetricUnit.Count)]);

        Assert.StartsWith("{\"_aws\":", output.ToString(), StringComparison.Ordinal);
        Assert.EndsWith("}\n", output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Like Lambda's Console.Out in the text log format: WriteLine gets a "timestamp requestId level" prefix, Write does not.</summary>
    private sealed class LambdaLikeWriter : StringWriter
    {
        public override void WriteLine(string? value) => base.Write("2026-12-24T18:00:00Z\treq\tinfo\t" + value + "\n");
    }

    [Fact]
    public void Emit_UnderACommaDecimalCulture_StillWritesAPoint()
    {
        var (metrics, output) = Create();
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
        try
        {
            metrics.Emit([new(MetricNames.AnalysisCostUsd, 0.05, MetricUnit.None)]);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        Assert.Contains("\"AnalysisCostUsd\":0.05", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Emit_NotANumber_IsDropped_AndNothingLeftWritesNothing()
    {
        var (metrics, output) = Create();

        metrics.Emit([new(MetricNames.EmbeddingsReused, double.NaN, MetricUnit.Percent)]);

        Assert.Empty(output.ToString());
    }

    [Fact]
    public void Emit_UnknownName_Throws_BecauseItWouldBeANewBilledMetric()
    {
        var (metrics, _) = Create();

        Assert.Throws<ArgumentException>(() => metrics.Emit([new("AnalysisCostUSD", 1, MetricUnit.None)]));
    }

    [Fact]
    public void MetricNames_AreTheNineOfTheFreeTier()
    {
        Assert.Equal(9, MetricNames.All.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task CountSteamThrottling_EmitsOnlyThisRunsThrottles_EvenWhenTheRunFails()
    {
        var (metrics, output) = Create();
        long throttled = 7;   // earlier runs of this container

        await Assert.ThrowsAsync<InvalidOperationException>(() => FunctionHost.CountSteamThrottlingAsync(() => throttled, metrics, "req-1", 42, () =>
        {
            throttled += 3;
            throw new InvalidOperationException("steam down");
        }));

        Assert.Contains("\"SteamThrottled\":3", output.ToString(), StringComparison.Ordinal);
    }
}
