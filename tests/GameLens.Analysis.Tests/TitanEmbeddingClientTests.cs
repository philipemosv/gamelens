using System.Text;

using GameLens.Bedrock;

namespace GameLens.Analysis.Tests;

public class TitanEmbeddingClientTests
{
    [Fact]
    public void BuildRequestBody_MatchesTheDocumentedTitanV2Format()
    {
        var json = Encoding.UTF8.GetString(TitanEmbeddingClient.BuildRequestBody("Parry \"everything\"", 512));

        Assert.Equal("""{"inputText":"Parry \u0022everything\u0022","dimensions":512,"normalize":true}""", json);
    }

    [Fact]
    public void ParseResponse_ReadsTheVectorAndTokenCount()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("""{"embedding":[0.1,0.2],"inputTextTokenCount":7,"embeddingsByType":{"float":[0.1,0.2]}}"""));

        var embedding = TitanEmbeddingClient.ParseResponse(stream, 2);

        Assert.Equal([0.1f, 0.2f], embedding.Vector);
        Assert.Equal(7, embedding.InputTokens);
    }

    [Fact]
    public void ParseResponse_WrongDimensions_Fails()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("""{"embedding":[0.1],"inputTextTokenCount":1}"""));

        Assert.Throws<InvalidDataException>(() => TitanEmbeddingClient.ParseResponse(stream, 512));
    }

    [Fact]
    public void ModelKey_ChangesWithDimensions()
    {
        var lazy = new Lazy<Amazon.BedrockRuntime.IAmazonBedrockRuntime>(() => throw new InvalidOperationException("not used"));

        Assert.NotEqual(new TitanEmbeddingClient(lazy, 256).ModelKey, new TitanEmbeddingClient(lazy, 512).ModelKey);
    }
}
