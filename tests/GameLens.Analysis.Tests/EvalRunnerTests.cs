using System.Globalization;

using Microsoft.Extensions.Logging.Abstractions;

namespace GameLens.Analysis.Tests;

public sealed class EvalRunnerTests : IDisposable
{
    private const uint App = 814380;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gamelens-evalrunner-" + Guid.NewGuid().ToString("N"));
    private readonly SpendMeter _spend = new(new SpendPrices());
    private readonly AnalyzerOptions _options = new() { Clusters = 4, ThemesPerPolarity = 3, Seed = 5, EmbeddingRequestsPerSecond = 10_000, EmbeddingConcurrency = 4 };

    private string Fixture => Path.Combine(_dir, "fixture");

    private string Out => Path.Combine(_dir, "out");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    /// <summary>A fixture of the analyzer tests' sample with the fake model's vectors, pinned in a thresholds file.</summary>
    private async Task<string> ArrangeAsync(uint fixtureApp = App, string modelKey = "fake/8", string thresholdsGame = "814380")
    {
        var sample = ThemeAnalyzerTests.Sample();
        var texts = sample.Positive.Concat(sample.Negative).Select(r => r.Text).ToList();
        var vectors = await new ThemeAnalyzerTests.FakeEmbeddings().EmbedAllAsync(texts);
        var embeddings = texts.Select((t, i) => KeyValuePair.Create(AnalysisCache.Key(modelKey, t), vectors[i])).ToList();
        await EvalFixture.WriteAsync(Fixture, new EvalFixtureInfo(EvalFixture.Version, fixtureApp, "Sekiro", modelKey, "test", new DateOnly(2026, 12, 24), sample),
            embeddings, TestContext.Current.CancellationToken);
        var sampleSha = EvalFixture.Sha256(Path.Combine(Fixture, EvalFixture.SampleFile));
        var embeddingsSha = EvalFixture.Sha256(Path.Combine(Fixture, EvalFixture.EmbeddingsFile));
        var path = Path.Combine(_dir, "thresholds.json");
        await File.WriteAllTextAsync(path, string.Create(CultureInfo.InvariantCulture, $$"""
            { "maxUsdPerGame": 0.50, "maxEstimateUsdPerGame": 1.60, "minThemesPerPolarity": 2, "games": [ {
              "appId": {{thresholdsGame}}, "name": "Sekiro",
              "fixture": { "sample.json": "{{sampleSha}}", "embeddings.jsonl": "{{embeddingsSha}}" },
              "minKappa": { "Negative": null, "Positive": null }, "calibration": [] } ] }
            """), TestContext.Current.CancellationToken);
        return path;
    }

    private Task<int> RunAsync(string thresholds, IThemeWriter? writer = null, uint expectedApp = App) =>
        new EvalRunner(writer ?? new ThemeAnalyzerTests.FakeWriter(), new ThemeAnalyzerTests.FakeClassifier(),
                new ThemeEvaluator(new EvaluationTests.FakeJudge(), new EvalOptions()), new EvalOptions(), _spend, _options, NullLoggerFactory.Instance)
            .RunAsync(new EvalRunRequest(expectedApp, Fixture, thresholds, Out, "fake/8", 3), TestContext.Current.CancellationToken);

    private string Summary() => File.ReadAllText(Path.Combine(Out, $"{App}.md"));

    [Fact]
    public async Task Run_GoodFixtureWithoutMinimums_ReportsAndPasses_WithoutCachedAnswersOrEmbeddingCalls()
    {
        // FixtureEmbeddingClient throws on any call, so reaching the end proves no embedding was requested.
        var exit = await RunAsync(await ArrangeAsync());

        Assert.Equal(EvalGate.ExitPass, exit);
        Assert.Contains("report only", Summary(), StringComparison.Ordinal);
        Assert.False(_options.LogReviewExcerpts);
    }

    [Fact]
    public async Task Run_FixtureOfAnotherGame_IsAConfigurationError()
    {
        var thresholds = await ArrangeAsync();

        Assert.Equal(EvalGate.ExitConfiguration, await RunAsync(thresholds, expectedApp: 570));
        Assert.Contains("the job is for app 570", File.ReadAllText(Path.Combine(Out, "570.md")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_AnotherEmbeddingModel_IsAConfigurationError()
    {
        Assert.Equal(EvalGate.ExitConfiguration, await RunAsync(await ArrangeAsync(modelKey: "cohere/old")));
        Assert.Contains("rebuild the fixture", Summary(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_ReplacedFixtureFile_IsAConfigurationError()
    {
        var thresholds = await ArrangeAsync();
        await File.AppendAllTextAsync(Path.Combine(Fixture, EvalFixture.EmbeddingsFile), "\n", TestContext.Current.CancellationToken);

        Assert.Equal(EvalGate.ExitConfiguration, await RunAsync(thresholds));
    }

    [Fact]
    public async Task Run_LeftoverWorkDirectory_IsRefused()
    {
        var thresholds = await ArrangeAsync();
        Directory.CreateDirectory(Path.Combine(Out, $"work-{App}", "cache", "themes"));

        Assert.Equal(EvalGate.ExitConfiguration, await RunAsync(thresholds));
    }

    [Fact]
    public async Task Run_MissingFixture_IsAConfigurationError()
    {
        var thresholds = await ArrangeAsync();
        File.Delete(Path.Combine(Fixture, EvalFixture.SampleFile));

        Assert.Equal(EvalGate.ExitConfiguration, await RunAsync(thresholds));
    }

    [Fact]
    public async Task Run_AiFailure_IsInconclusive()
    {
        var exit = await RunAsync(await ArrangeAsync(), new FailingWriter());

        Assert.Equal(EvalGate.ExitInconclusive, exit);
        Assert.Contains("INCONCLUSIVE", Summary(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_SpendOverTheCap_StopsInconclusive()
    {
        var exit = await RunAsync(await ArrangeAsync(), new ExpensiveWriter(_spend));

        Assert.Equal(EvalGate.ExitInconclusive, exit);
        Assert.Contains("over the cap", Summary(), StringComparison.Ordinal);
    }

    private sealed class FailingWriter : IThemeWriter
    {
        public string ModelKey => "failing";

        public string GroupingModelKey => "failing";

        public Task<ThemeDraft> DescribeAsync(ThemeRequest request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("DeepSeek unavailable");

        public Task<ThemeGrouping> GroupAsync(ThemeGroupingRequest request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("DeepSeek unavailable");
    }

    /// <summary>Each naming call costs US$ 1.20 (a million output tokens).</summary>
    private sealed class ExpensiveWriter(SpendMeter spend) : IThemeWriter
    {
        private readonly ThemeAnalyzerTests.FakeWriter _inner = new();

        public string ModelKey => _inner.ModelKey;

        public string GroupingModelKey => _inner.GroupingModelKey;

        public Task<ThemeDraft> DescribeAsync(ThemeRequest request, CancellationToken cancellationToken)
        {
            spend.AddChat(0, 0, 1_000_000);
            return _inner.DescribeAsync(request, cancellationToken);
        }

        public Task<ThemeGrouping> GroupAsync(ThemeGroupingRequest request, CancellationToken cancellationToken) => _inner.GroupAsync(request, cancellationToken);
    }
}

internal static class FakeEmbeddingsExtensions
{
    public static async Task<IReadOnlyList<float[]>> EmbedAllAsync(this ThemeAnalyzerTests.FakeEmbeddings embeddings, IReadOnlyList<string> texts)
    {
        var vectors = new List<float[]>();
        foreach (var batch in texts.Chunk(embeddings.MaxBatchSize))
        {
            vectors.AddRange(await embeddings.EmbedAsync(batch, CancellationToken.None));
        }

        return vectors;
    }
}
