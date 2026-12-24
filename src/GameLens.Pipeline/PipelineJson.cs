using System.Text.Json;
using System.Text.Json.Serialization;

using GameLens.Core.Reviews;

namespace GameLens.Pipeline;

/// <summary>What the collector found and decided; written last, so its presence marks a complete snapshot.</summary>
/// <param name="AsOf">The run's fixed "now": data cutoff of the series and the sample.</param>
/// <param name="WindowFrom">First month (yyyy-MM) of the sampled window.</param>
/// <param name="EligiblePositive">Eligible reviews in the downloaded sample, not in the whole population.</param>
public sealed record SnapshotManifest(
    int Schema,
    string RequestId,
    uint AppId,
    string Name,
    DateOnly ReviewsSince,
    DateOnly ReleaseDate,
    DateTimeOffset AsOf,
    string WindowFrom,
    int WindowMonths,
    int SteamCalls,
    int DownloadedPositive,
    int DownloadedNegative,
    int EligiblePositive,
    int EligibleNegative);

/// <summary>Outcome of one stage of one request, for the owner to read (status/{requestId}/{stage}.json).</summary>
public sealed record StageStatus(string RequestId, uint AppId, string Stage, string Outcome, string Detail, DateTimeOffset At);

[JsonSerializable(typeof(CollectRequest))]
[JsonSerializable(typeof(AnalyzeRequest))]
[JsonSerializable(typeof(SnapshotManifest))]
[JsonSerializable(typeof(StageStatus))]
[JsonSerializable(typeof(PublicStatus))]
[JsonSerializable(typeof(Review))]
[JsonSerializable(typeof(MonthlySeries))]
internal sealed partial class PipelineJsonContext : JsonSerializerContext;

internal static class PipelineJson
{
    public static readonly PipelineJsonContext Context = new(new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    });

    public static byte[] Serialize<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) =>
        JsonSerializer.SerializeToUtf8Bytes(value, type);

    public static T Deserialize<T>(byte[] content, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, string what) =>
        JsonSerializer.Deserialize(content, type) ?? throw new InvalidDataException($"{what} is empty.");

    public static byte[] WriteReviews(IEnumerable<Review> reviews)
    {
        using var stream = new MemoryStream();
        foreach (var review in reviews)
        {
            JsonSerializer.Serialize(stream, review, Context.Review);
            stream.WriteByte((byte)'\n');
        }

        return stream.ToArray();
    }

    public static List<Review> ReadReviews(byte[] content)
    {
        var reviews = new List<Review>();
        var reader = new StreamReader(new MemoryStream(content));
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0)
            {
                reviews.Add(JsonSerializer.Deserialize(line, Context.Review) ?? throw new InvalidDataException("Empty review line."));
            }
        }

        return reviews;
    }
}
