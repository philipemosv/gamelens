using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

using GameLens.Core.Reviews;

namespace GameLens.Publishing;

[JsonSerializable(typeof(ReportDocument))]
[JsonSerializable(typeof(GameIndexDocument))]
[JsonSerializable(typeof(MonthlySeries))]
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

    public static ReportDocument ReadReport(Stream stream) =>
        JsonSerializer.Deserialize(stream, Context.ReportDocument)
        ?? throw new InvalidDataException("Report is empty.");

    private static byte[] WithTrailingNewLine(byte[] json) => [.. json, (byte)'\n'];
}
