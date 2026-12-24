using System.Text;
using System.Text.Json;

using GameLens.Pipeline;

namespace GameLens.Functions;

/// <summary>
/// CloudWatch Embedded Metric Format (D-049): one JSON object per line on stdout, which Lambda
/// sends to CloudWatch Logs, where the metrics are extracted. No API call and no IAM permission.
/// Written directly with Write (see <see cref="Emit"/>), never through ILogger: the JSON console logger would nest it under
/// "Message", where CloudWatch does not look. No dimensions (<c>[[]]</c>), standard resolution.
/// https://docs.aws.amazon.com/AmazonCloudWatch/latest/monitoring/CloudWatch_Embedded_Metric_Format_Specification.html
/// </summary>
public sealed class EmfMetrics(TextWriter output, TimeProvider time) : IMetrics
{
    private static readonly HashSet<string> Known = [.. MetricNames.All];

    public void Emit(IReadOnlyList<MetricValue> values, string? requestId = null, uint? appId = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        var valid = values.Where(v => double.IsFinite(v.Value)).ToList();
        if (valid.Count == 0)
        {
            return;
        }

        foreach (var value in valid)
        {
            // A typo would be a new billed metric: only the names of MetricNames.
            if (!Known.Contains(value.Name))
            {
                throw new ArgumentException($"Unknown metric {value.Name}.", nameof(values));
            }
        }

        // Write, not WriteLine: in Lambda, Console.Out's WriteLine adds a "timestamp requestId info"
        // prefix (text log format), and a line that does not start with "{" is not EMF. One call,
        // so the line never interleaves with the logger's output.
        output.Write(Format(valid, requestId, appId, time.GetUtcNow()) + "\n");
        output.Flush();
    }

    internal static string Format(IReadOnlyList<MetricValue> values, string? requestId, uint? appId, DateTimeOffset at)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteStartObject("_aws");
            json.WriteNumber("Timestamp", at.ToUnixTimeMilliseconds());
            json.WriteStartArray("CloudWatchMetrics");
            json.WriteStartObject();
            json.WriteString("Namespace", MetricNames.Namespace);
            json.WriteStartArray("Dimensions");
            json.WriteStartArray();
            json.WriteEndArray();
            json.WriteEndArray();
            json.WriteStartArray("Metrics");
            foreach (var value in values)
            {
                json.WriteStartObject();
                json.WriteString("Name", value.Name);
                json.WriteString("Unit", value.Unit.ToString());
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteEndArray();
            json.WriteEndObject();

            foreach (var value in values)
            {
                json.WriteNumber(value.Name, value.Value);
            }

            if (requestId is not null)
            {
                json.WriteString("RequestId", requestId);
            }

            if (appId is not null)
            {
                json.WriteNumber("AppId", appId.Value);
            }

            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
