using System.Text.Json;
using System.Text.Json.Serialization;

using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;

using GameLens.Analysis;

namespace GameLens.Bedrock;

/// <summary>
/// Cohere Embed v4 through Bedrock InvokeModel: up to 96 texts per call, so a game's sample takes
/// about 27 calls instead of 2,500. input_type "clustering" is the mode made for grouping texts.
/// Billed through AWS Marketplace. The response has no token count; cost is estimated from length.
/// </summary>
/// <param name="runtime">Created on first use, so a dry run needs no AWS credentials.</param>
public sealed class CohereEmbeddingClient(
    Lazy<IAmazonBedrockRuntime> runtime,
    int dimensions = 512,
    IReadOnlyList<TimeSpan>? throttlePauses = null) : IEmbeddingClient
{
    public const string ModelId = "cohere.embed-v4:0";

    /// <summary>Documented maximum of texts per call.</summary>
    public const int MaxTexts = 96;

    /// <summary>Texts are capped at 2,000 characters by the filter, far below the limit; RIGHT keeps the start if ever needed.</summary>
    private const string Truncate = "RIGHT";

    private const string InputType = "clustering";

    private readonly IReadOnlyList<TimeSpan> _pauses = throttlePauses ?? BedrockCalls.DefaultThrottlePauses;

    public string ModelKey => $"{ModelId}/{dimensions}/float/{InputType}/truncate-{Truncate}/normalized";

    public int MaxBatchSize => MaxTexts;

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        if (texts.Count is 0 or > MaxTexts)
        {
            throw new ArgumentOutOfRangeException(nameof(texts), texts.Count, $"Cohere Embed takes 1 to {MaxTexts} texts per call.");
        }

        return BedrockCalls.WithThrottlePausesAsync(() => InvokeAsync(texts, cancellationToken), _pauses, cancellationToken);
    }

    private async Task<IReadOnlyList<float[]>> InvokeAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        using var body = new MemoryStream(BuildRequestBody(texts, dimensions));
        var response = await runtime.Value.InvokeModelAsync(new InvokeModelRequest
        {
            ModelId = ModelId,
            ContentType = "application/json",
            Accept = "application/json",
            Body = body,
        }, cancellationToken).ConfigureAwait(false);

        await using var stream = response.Body;
        return ParseResponse(stream, texts.Count, dimensions);
    }

    internal static byte[] BuildRequestBody(IReadOnlyList<string> texts, int dimensions) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new CohereRequest(texts, InputType, ["float"], dimensions, Truncate),
            CohereJson.Default.CohereRequest);

    /// <summary>
    /// Accepts both documented shapes: "embeddings_floats" (embeddings is an array of vectors) and
    /// "embeddings_by_type" (embeddings is an object with a "float" array).
    /// </summary>
    internal static IReadOnlyList<float[]> ParseResponse(Stream stream, int expectedCount, int dimensions)
    {
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (!root.TryGetProperty("embeddings", out var embeddings))
        {
            throw new InvalidDataException("Cohere response has no embeddings.");
        }

        var type = root.TryGetProperty("response_type", out var t) ? t.GetString() : null;
        var vectors = type switch
        {
            "embeddings_floats" when embeddings.ValueKind == JsonValueKind.Array => embeddings,
            "embeddings_by_type" when embeddings.ValueKind == JsonValueKind.Object && embeddings.TryGetProperty("float", out var floats) => floats,
            "embeddings_floats" or "embeddings_by_type" => throw new InvalidDataException($"Cohere response_type '{type}' with an unexpected embeddings shape."),
            _ => throw new InvalidDataException($"Unknown Cohere response_type '{type}'."),
        };

        var result = vectors.EnumerateArray().Select(v => v.EnumerateArray().Select(x => x.GetSingle()).ToArray()).ToList();
        if (result.Count != expectedCount)
        {
            throw new InvalidDataException($"Cohere returned {result.Count} vectors for {expectedCount} texts.");
        }

        if (result.FirstOrDefault(v => v.Length != dimensions) is { } wrong)
        {
            throw new InvalidDataException($"Cohere returned {wrong.Length} dimensions, expected {dimensions}.");
        }

        return [.. result.Select(BedrockCalls.Normalize)];
    }
}

internal sealed record CohereRequest(
    [property: JsonPropertyName("texts")] IReadOnlyList<string> Texts,
    [property: JsonPropertyName("input_type")] string InputType,
    [property: JsonPropertyName("embedding_types")] IReadOnlyList<string> EmbeddingTypes,
    [property: JsonPropertyName("output_dimension")] int OutputDimension,
    [property: JsonPropertyName("truncate")] string Truncate);

[JsonSerializable(typeof(CohereRequest))]
internal sealed partial class CohereJson : JsonSerializerContext;
