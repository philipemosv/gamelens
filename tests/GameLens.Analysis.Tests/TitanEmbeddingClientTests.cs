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

    [Fact]
    public async Task Embed_ThrottledAfterSdkRetries_PausesAndContinues()
    {
        var script = new ThrottleScript(Throttles: 2);
        var client = new TitanEmbeddingClient(new(() => BedrockFake.Create(script)), 2, [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero]);

        var embedding = await client.EmbedAsync("text", TestContext.Current.CancellationToken);

        Assert.Equal(3, script.Calls);
        Assert.Equal(2, embedding.Vector.Length);
    }

    [Fact]
    public async Task Embed_StillThrottledAfterEveryPause_Fails()
    {
        var script = new ThrottleScript(Throttles: 10);
        var client = new TitanEmbeddingClient(new(() => BedrockFake.Create(script)), 2, [TimeSpan.Zero]);

        await Assert.ThrowsAsync<Amazon.BedrockRuntime.Model.ThrottlingException>(() => client.EmbedAsync("text", TestContext.Current.CancellationToken));
        Assert.Equal(2, script.Calls);
    }
}

/// <summary>How many calls are throttled before one succeeds.</summary>
internal sealed record ThrottleScript(int Throttles)
{
    public int Calls { get; set; }
}

/// <summary>Stands in for the AWS client: only InvokeModelAsync is implemented, every other member throws.</summary>
public class BedrockFake : System.Reflection.DispatchProxy
{
    private ThrottleScript? _script;

    internal static Amazon.BedrockRuntime.IAmazonBedrockRuntime Create(ThrottleScript script)
    {
        var proxy = Create<Amazon.BedrockRuntime.IAmazonBedrockRuntime, BedrockFake>();
        ((BedrockFake)(object)proxy)._script = script;
        return proxy;
    }

    protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name != nameof(Amazon.BedrockRuntime.IAmazonBedrockRuntime.InvokeModelAsync))
        {
            throw new NotSupportedException(targetMethod?.Name);
        }

        var script = _script!;
        script.Calls++;
        if (script.Calls <= script.Throttles)
        {
            return Task.FromException<Amazon.BedrockRuntime.Model.InvokeModelResponse>(
                new Amazon.BedrockRuntime.Model.ThrottlingException("Too many requests"));
        }

        return Task.FromResult(new Amazon.BedrockRuntime.Model.InvokeModelResponse
        {
            Body = new MemoryStream(Encoding.UTF8.GetBytes("""{"embedding":[0.6,0.8],"inputTextTokenCount":1}""")),
        });
    }
}
