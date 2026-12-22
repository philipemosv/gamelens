using System.Text.Json.Serialization;

namespace GameLens.Collector.Storage;

/// <summary>
/// What was collected for one game, month by month. Rewritten after every partition, so a crash
/// loses at most the partitions still running.
/// </summary>
internal sealed class CollectionManifest
{
    public uint AppId { get; set; }
    public string Game { get; set; } = string.Empty;
    public SortedDictionary<string, PartitionRecord> Months { get; set; } = new(StringComparer.Ordinal);
}

[JsonConverter(typeof(JsonStringEnumConverter<PartitionStatus>))]
internal enum PartitionStatus
{
    /// <summary>Cursor reached the end of a closed month. Skipped on the next run.</summary>
    Complete,

    /// <summary>Current month: collected, but it keeps growing, so it is collected again next run.</summary>
    Open,

    /// <summary>Gave up after retries. Collected again next run.</summary>
    Failed,
}

/// <param name="Expected">Steam's count for the month (first page). Logged against Collected, not enforced.</param>
/// <param name="Error">Exception type and message only; never a response body.</param>
internal sealed record PartitionRecord(
    PartitionStatus Status,
    int? Expected,
    int Collected,
    int Pages,
    int? Positive,
    int? Negative,
    DateTimeOffset CollectedAt,
    string? Error = null);
