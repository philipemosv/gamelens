using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

using GameLens.Core.Analysis;
using GameLens.Core.Reviews;

namespace GameLens.Publishing;

[JsonSerializable(typeof(ReportDocument))]
[JsonSerializable(typeof(GameIndexDocument))]
[JsonSerializable(typeof(MonthlySeries))]
[JsonSerializable(typeof(AnalysisResult))]
internal sealed partial class ContractJsonContext : JsonSerializerContext;

/// <summary>
/// Deterministic serialization: camelCase, 2-space indent, "\n" line endings, trailing newline,
/// properties in declaration order. Identical input gives identical bytes, so files only change
/// in git when the data changes.
/// </summary>
public static class ContractJson
{
    private static readonly ContractJsonContext Context = new(new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    public static byte[] Serialize(ReportDocument report) => WithTrailingNewLine(JsonSerializer.SerializeToUtf8Bytes(report, Context.ReportDocument));

    public static byte[] Serialize(GameIndexDocument index) => WithTrailingNewLine(JsonSerializer.SerializeToUtf8Bytes(index, Context.GameIndexDocument));

    /// <summary>Reads the collector's data/{appId}/monthly.json.</summary>
    public static MonthlySeries ReadSeries(Stream stream) =>
        JsonSerializer.Deserialize(stream, Context.MonthlySeries)
        ?? throw new InvalidDataException("monthly.json is empty.");

    /// <summary>Reads the analyzer's data/{appId}/analysis/themes.json.</summary>
    public static AnalysisResult ReadAnalysis(Stream stream)
    {
        var analysis = JsonSerializer.Deserialize(stream, Context.AnalysisResult)
            ?? throw new InvalidDataException("themes.json is empty.");
        if (analysis.ReviewsAnalyzed <= 0 || analysis.From == default || analysis.To < analysis.From
            || analysis.Complaints is null || analysis.Praise is null)
        {
            throw new InvalidDataException("themes.json is missing reviewsAnalyzed, from/to or the theme lists.");
        }

        return analysis;
    }

    public static GameIndexDocument ReadIndex(Stream stream)
    {
        var index = JsonSerializer.Deserialize(stream, Context.GameIndexDocument)
            ?? throw new InvalidDataException("games.json is empty.");
        if (index.SchemaVersion != ReportBuilder.SchemaVersion || index.Games is null)
        {
            throw new InvalidDataException($"games.json has schema {index.SchemaVersion}; expected {ReportBuilder.SchemaVersion}.");
        }

        return index;
    }

    public static ReportDocument ReadReport(Stream stream) =>
        JsonSerializer.Deserialize(stream, Context.ReportDocument)
        ?? throw new InvalidDataException("Report is empty.");

    private static byte[] WithTrailingNewLine(byte[] json) => [.. json, (byte)'\n'];
}
