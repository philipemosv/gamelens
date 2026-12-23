using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

using GameLens.Core.Analysis;
using GameLens.Core.Reviews;

namespace GameLens.Analysis;

[JsonSerializable(typeof(CachedEmbedding))]
[JsonSerializable(typeof(ThemeDraft))]
[JsonSerializable(typeof(ThemeGrouping))]
[JsonSerializable(typeof(AnalysisResult))]
[JsonSerializable(typeof(Review))]
internal sealed partial class AnalysisJsonContext : JsonSerializerContext;

public static class AnalysisJson
{
    internal static readonly AnalysisJsonContext Context = new(new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    private static readonly AnalysisJsonContext Indented = new(new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    public static byte[] Serialize(AnalysisResult result) => [.. JsonSerializer.SerializeToUtf8Bytes(result, Indented.AnalysisResult), (byte)'\n'];

    /// <summary>Reads data/{appId}/raw/*.jsonl as written by the collector.</summary>
    public static IEnumerable<Review> ReadReviews(string rawDirectory)
    {
        foreach (var file in Directory.EnumerateFiles(rawDirectory, "*.jsonl").Order(StringComparer.Ordinal))
        {
            foreach (var line in File.ReadLines(file))
            {
                if (line.Length > 0)
                {
                    yield return JsonSerializer.Deserialize(line, Context.Review)
                        ?? throw new InvalidDataException($"Empty review line in {file}.");
                }
            }
        }
    }
}
