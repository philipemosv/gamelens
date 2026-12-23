using System.Text;

using GameLens.Bedrock;

namespace GameLens.Analysis.Tests;

public class CohereEmbeddingClientTests
{
    private static MemoryStream Json(string json) => new(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void BuildRequestBody_MatchesTheDocumentedEmbedV4Format()
    {
        var json = Encoding.UTF8.GetString(CohereEmbeddingClient.BuildRequestBody(["a", "b"], 512));

        Assert.Equal("""{"texts":["a","b"],"input_type":"clustering","embedding_types":["float"],"output_dimension":512,"truncate":"RIGHT"}""", json);
    }

    [Fact]
    public void ParseResponse_EmbeddingsByType_ReadsTheFloatVectors()
    {
        using var stream = Json("""{"id":"x","response_type":"embeddings_by_type","embeddings":{"float":[[0.6,0.8],[1,0]]},"texts":["a","b"]}""");

        var vectors = CohereEmbeddingClient.ParseResponse(stream, 2, 2);

        Assert.Equal([[0.6f, 0.8f], [1f, 0f]], vectors);
    }

    [Fact]
    public void ParseResponse_EmbeddingsFloats_ReadsTheVectors()
    {
        using var stream = Json("""{"id":"x","response_type":"embeddings_floats","embeddings":[[0.6,0.8]]}""");

        Assert.Equal([0.6f, 0.8f], CohereEmbeddingClient.ParseResponse(stream, 1, 2)[0]);
    }

    [Fact]
    public void ParseResponse_NormalizesVectors()
    {
        using var stream = Json("""{"response_type":"embeddings_floats","embeddings":[[3,4]]}""");

        Assert.Equal([0.6f, 0.8f], CohereEmbeddingClient.ParseResponse(stream, 1, 2)[0]);
    }

    [Fact]
    public void ParseResponse_FewerVectorsThanTexts_Fails()
    {
        using var stream = Json("""{"response_type":"embeddings_floats","embeddings":[[0.6,0.8]]}""");

        Assert.Throws<InvalidDataException>(() => CohereEmbeddingClient.ParseResponse(stream, 2, 2));
    }

    [Fact]
    public void ParseResponse_WrongDimensions_Fails()
    {
        using var stream = Json("""{"response_type":"embeddings_floats","embeddings":[[0.6,0.8]]}""");

        Assert.Throws<InvalidDataException>(() => CohereEmbeddingClient.ParseResponse(stream, 1, 512));
    }

    [Fact]
    public void ParseResponse_UnknownResponseType_Fails()
    {
        using var stream = Json("""{"response_type":"embeddings_int8","embeddings":[[1,0]]}""");

        Assert.Throws<InvalidDataException>(() => CohereEmbeddingClient.ParseResponse(stream, 1, 2));
    }

    [Fact]
    public async Task Embed_MoreThan96Texts_IsRejectedBeforeAnyCall()
    {
        var script = new ThrottleScript(0);
        var client = new CohereEmbeddingClient(new(() => BedrockFake.Create(script)), 2);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.EmbedAsync([.. Enumerable.Repeat("t", 97)], TestContext.Current.CancellationToken));
        Assert.Equal(0, script.Calls);
    }

    [Fact]
    public async Task Embed_ThrottledAfterSdkRetries_PausesAndContinues()
    {
        var script = new ThrottleScript(1, """{"response_type":"embeddings_floats","embeddings":[[0.6,0.8],[0.8,0.6]]}""");
        var client = new CohereEmbeddingClient(new(() => BedrockFake.Create(script)), 2, [TimeSpan.Zero]);

        var vectors = await client.EmbedAsync(["a", "b"], TestContext.Current.CancellationToken);

        Assert.Equal(2, script.Calls);
        Assert.Equal(2, vectors.Count);
    }
}
