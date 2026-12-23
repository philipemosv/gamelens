using System.Text.Json;
using System.Text.Json.Serialization;

using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;

using GameLens.Analysis;

namespace GameLens.Bedrock;

/// <summary>
/// Amazon Titan Text Embeddings V2 through Bedrock InvokeModel (one text per call). The AWS SDK
/// retries throttling and transient errors itself; callers only bound concurrency.
/// </summary>
/// <param name="runtime">Created on first use, so a dry run needs no AWS credentials.</param>
public sealed class TitanEmbeddingClient(Lazy<IAmazonBedrockRuntime> runtime, int dimensions = 512) : IEmbeddingClient
{
    public const string ModelId = "amazon.titan-embed-text-v2:0";

    public string ModelKey => $"{ModelId}/{dimensions}/normalized";

    public async Task<Embedding> EmbedAsync(string text, CancellationToken cancellationToken)
    {
        using var body = new MemoryStream(BuildRequestBody(text, dimensions));
        var response = await runtime.Value.InvokeModelAsync(new InvokeModelRequest
        {
            ModelId = ModelId,
            ContentType = "application/json",
            Accept = "application/json",
            Body = body,
        }, cancellationToken).ConfigureAwait(false);

        await using var stream = response.Body;
        return ParseResponse(stream, dimensions);
    }

    internal static byte[] BuildRequestBody(string text, int dimensions) =>
        JsonSerializer.SerializeToUtf8Bytes(new TitanRequest(text, dimensions, Normalize: true), TitanJson.Default.TitanRequest);

    internal static Embedding ParseResponse(Stream stream, int dimensions)
    {
        var response = JsonSerializer.Deserialize(stream, TitanJson.Default.TitanResponse)
            ?? throw new InvalidDataException("Empty Titan response.");
        if (response.Embedding is not { } vector || vector.Length != dimensions)
        {
            throw new InvalidDataException($"Titan returned {response.Embedding?.Length ?? 0} dimensions, expected {dimensions}.");
        }

        return new Embedding(vector, response.InputTextTokenCount);
    }
}

internal sealed record TitanRequest(
    [property: JsonPropertyName("inputText")] string InputText,
    [property: JsonPropertyName("dimensions")] int Dimensions,
    [property: JsonPropertyName("normalize")] bool Normalize);

internal sealed record TitanResponse(
    [property: JsonPropertyName("embedding")] float[]? Embedding,
    [property: JsonPropertyName("inputTextTokenCount")] int InputTextTokenCount);

[JsonSerializable(typeof(TitanRequest))]
[JsonSerializable(typeof(TitanResponse))]
internal sealed partial class TitanJson : JsonSerializerContext;
