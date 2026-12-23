namespace GameLens.Analysis.Tests;

public sealed class AnalysisCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gamelens-cache-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void Key_DependsOnModelAndExactText()
    {
        Assert.NotEqual(AnalysisCache.Key("titan/512", "edited text"), AnalysisCache.Key("titan/512", "original text"));
        Assert.NotEqual(AnalysisCache.Key("titan/256", "text"), AnalysisCache.Key("titan/512", "text"));
    }

    [Fact]
    public async Task Embeddings_SurviveARestart_AndACorruptLineIsSkipped()
    {
        var cache = new AnalysisCache(_dir);
        cache.AddEmbedding("a", [1f, 2f]);
        await cache.FlushEmbeddingsAsync(TestContext.Current.CancellationToken);
        await File.AppendAllTextAsync(Path.Combine(_dir, "cache", "embeddings.jsonl"), "{\"key\":\"b\",\"vec", TestContext.Current.CancellationToken);

        var reloaded = new AnalysisCache(_dir);

        Assert.True(reloaded.TryGetEmbedding("a", out var vector));
        Assert.Equal([1f, 2f], vector);
        Assert.False(reloaded.TryGetEmbedding("b", out _));
    }

    [Fact]
    public async Task Flush_AfterACutLine_StartsANewLine_SoTheNewVectorSurvives()
    {
        var path = Path.Combine(_dir, "cache", "embeddings.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "{\"key\":\"b\",\"vec", TestContext.Current.CancellationToken);
        using (var cache = new AnalysisCache(_dir))
        {
            cache.AddEmbedding("c", [3f]);
            await cache.FlushEmbeddingsAsync(TestContext.Current.CancellationToken);
        }

        using var reloaded = new AnalysisCache(_dir);

        Assert.True(reloaded.TryGetEmbedding("c", out _));
    }

    [Fact]
    public void GetTheme_FromACorruptFile_IsACacheMiss()
    {
        var themes = Path.Combine(_dir, "cache", "themes");
        Directory.CreateDirectory(themes);
        File.WriteAllText(Path.Combine(themes, "k.json"), "{\"title\":\"Cam");
        using var cache = new AnalysisCache(_dir);

        Assert.Null(cache.GetTheme("k"));
    }
}
