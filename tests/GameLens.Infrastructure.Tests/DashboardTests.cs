using System.Text;
using System.Text.Json;

using GameLens.Infrastructure;
using GameLens.Pipeline;

namespace GameLens.Infrastructure.Tests;

public sealed class DashboardTests
{
    private static readonly Lazy<JsonElement> Body = new(ReadBody);


    /// <summary>The dashboard body is a Fn::Join of text and references; references become placeholders.</summary>
    private static JsonElement ReadBody()
    {
        var resources = JsonSerializer.SerializeToElement(TestStacks.Site.ToJSON()).GetProperty("Resources");
        var dashboard = Assert.Single(resources.EnumerateObject(), r => r.Value.GetProperty("Type").GetString() == "AWS::CloudWatch::Dashboard").Value;
        var properties = dashboard.GetProperty("Properties");
        Assert.Equal(OperationsDashboard.Name, properties.GetProperty("DashboardName").GetString());
        var body = properties.GetProperty("DashboardBody");
        var text = new StringBuilder();
        if (body.ValueKind == JsonValueKind.String)
        {
            text.Append(body.GetString());
        }
        else
        {
            foreach (var part in body.GetProperty("Fn::Join")[1].EnumerateArray())
            {
                text.Append(part.ValueKind == JsonValueKind.String ? part.GetString() : "TOKEN");
            }
        }

        return JsonDocument.Parse(text.ToString()).RootElement.Clone();
    }

    private static IEnumerable<JsonElement> Widgets(string type) =>
        Body.Value.GetProperty("widgets").EnumerateArray().Where(w => w.GetProperty("type").GetString() == type);

    private static List<JsonElement> MetricRows() =>
        [.. Widgets("metric").Where(w => w.GetProperty("properties").TryGetProperty("metrics", out _))
            .SelectMany(w => w.GetProperty("properties").GetProperty("metrics").EnumerateArray())];

    /// <summary>A row is [namespace, name, dimension key, value, ..., {options}].</summary>
    private static (string Namespace, string Name, int Dimensions) Parse(JsonElement row)
    {
        var items = row.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!).ToList();
        return (items[0], items[1], (items.Count - 2) / 2);
    }

    [Fact]
    public void Dashboard_StaysUnderTheFreeTierLimitOf50Metrics()
    {
        var alarms = Widgets("alarm").Sum(w => w.GetProperty("properties").GetProperty("alarms").GetArrayLength());

        Assert.InRange(MetricRows().Count + alarms, 1, 50);
    }

    [Fact]
    public void CustomMetrics_AreOnlyTheNamedOnes_WithoutDimensions()
    {
        var custom = MetricRows().Select(Parse).Where(m => m.Namespace == MetricNames.Namespace).ToList();

        Assert.NotEmpty(custom);
        Assert.All(custom, m =>
        {
            Assert.Contains(m.Name, MetricNames.All);
            Assert.Equal(0, m.Dimensions);
        });
        Assert.Equal(MetricNames.All.Order(StringComparer.Ordinal), OperationsDashboard.CustomMetrics.Order(StringComparer.Ordinal));
    }

    /// <summary>A property of every resource of a type, across the stacks.</summary>
    private static HashSet<string> Named(string type, string property) =>
        [.. new[] { TestStacks.Data, TestStacks.Site, TestStacks.Pipeline }
            .SelectMany(t => JsonSerializer.SerializeToElement(t.ToJSON()).GetProperty("Resources").EnumerateObject())
            .Where(r => r.Value.GetProperty("Type").GetString() == type)
            .Select(r => r.Value.GetProperty("Properties").TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "")];

    /// <summary>The value after a dimension key in a metric row.</summary>
    private static IEnumerable<string> Dimension(string ns, string key) =>
        MetricRows().Select(r => r.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!).ToList())
            .Where(items => items[0] == ns)
            .Select(items => items[items.IndexOf(key) + 1]);

    [Fact]
    public void Dashboard_NamesOnlyResourcesTheStacksCreate()
    {
        var alarms = Widgets("alarm").Single().GetProperty("properties").GetProperty("alarms").EnumerateArray()
            .Select(a => a.GetString()!.Split(':')[^1]).ToList();

        Assert.Equal(Named("AWS::CloudWatch::Alarm", "AlarmName").Order(StringComparer.Ordinal), alarms.Order(StringComparer.Ordinal));
        Assert.Subset(Named("AWS::Lambda::Function", "FunctionName"), Dimension("AWS/Lambda", "FunctionName").ToHashSet());
        Assert.Equal(4, Dimension("AWS/Lambda", "FunctionName").Distinct().Count());
        Assert.Subset(Named("AWS::SQS::Queue", "QueueName"), Dimension("AWS/SQS", "QueueName").ToHashSet());
        Assert.Equal(4, Dimension("AWS/SQS", "QueueName").Distinct().Count());
    }

    [Fact]
    public void CloudFrontAndBedrock_AreReadInUsEast1()
    {
        var rows = MetricRows().Select(r => r.GetRawText()).Where(r => r.Contains("AWS/CloudFront", StringComparison.Ordinal) || r.Contains("AWS/Bedrock", StringComparison.Ordinal)).ToList();

        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Contains("\"region\":\"us-east-1\"", r, StringComparison.Ordinal));
    }
}
