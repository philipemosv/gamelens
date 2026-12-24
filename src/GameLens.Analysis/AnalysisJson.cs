using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

using GameLens.Core.Analysis;
using GameLens.Core.Reviews;

namespace GameLens.Analysis;

[JsonSerializable(typeof(CachedEmbedding))]
[JsonSerializable(typeof(ThemeDraft))]
[JsonSerializable(typeof(ThemeGrouping))]
[JsonSerializable(typeof(JudgeAnswer))]
[JsonSerializable(typeof(MissedTopicsAnswer))]
[JsonSerializable(typeof(AssignmentsFile))]
[JsonSerializable(typeof(AnalysisResult))]
[JsonSerializable(typeof(Review))]
[JsonSerializable(typeof(EvalFixtureInfo))]
[JsonSerializable(typeof(EvalThresholds))]
internal sealed partial class AnalysisJsonContext : JsonSerializerContext;

/// <summary>Type info for reading themes.json outside this assembly.</summary>
public static class AnalysisJsonPublic
{
    public static System.Text.Json.Serialization.Metadata.JsonTypeInfo<AnalysisResult> AnalysisResult => AnalysisJson.Context.AnalysisResult;

    /// <summary>eval/thresholds.json (D-052): enums as names, so the file reads "Negative", not 0.</summary>
    public static EvalThresholds ReadThresholds(string path) =>
        System.Text.Json.JsonSerializer.Deserialize(File.ReadAllBytes(path), ThresholdsContext.EvalThresholds)
            ?? throw new InvalidDataException($"{path} is empty.");

    private static readonly AnalysisJsonContext ThresholdsContext = new(new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
        ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    });
}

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

    public static byte[] Serialize(AssignmentsFile file) => [.. JsonSerializer.SerializeToUtf8Bytes(file, Indented.AssignmentsFile), (byte)'\n'];

    public static AssignmentsFile? ReadAssignments(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = File.OpenRead(path);
        var file = JsonSerializer.Deserialize(stream, Context.AssignmentsFile);
        if (file?.ThemesSha256 is null || file.Assignments is null || file.ThemeOrder is null)
        {
            throw new InvalidDataException($"{path} is incomplete or from an older version. Run the analysis again.");
        }

        return file;
    }

    public static string Sha256(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));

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
