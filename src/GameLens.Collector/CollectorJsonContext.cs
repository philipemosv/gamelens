using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

using GameLens.Collector.Storage;
using GameLens.Core.Reviews;

namespace GameLens.Collector;

[JsonSerializable(typeof(Review))]
[JsonSerializable(typeof(CollectionManifest))]
[JsonSerializable(typeof(IReadOnlyList<MonthlyScore>))]
[JsonSerializable(typeof(List<GameEntry>))]
internal sealed partial class CollectorJsonContext : JsonSerializerContext;

internal static class CollectorJson
{
    /// <summary>
    /// camelCase names. UnsafeRelaxedJsonEscaping keeps review text readable (no \uXXXX for
    /// accents and emoji); these files are data and are never embedded in HTML.
    /// </summary>
    public static CollectorJsonContext Context { get; } = new(new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}
