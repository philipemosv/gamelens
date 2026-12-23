using System.Globalization;
using System.Text.RegularExpressions;

using Microsoft.Extensions.Logging.Abstractions;

namespace GameLens.Analysis.Tests;

public sealed partial class ThemeAnalyzerTests : IDisposable
{
    private static readonly int[] TopicSizes = [40, 30, 20, 10];

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gamelens-analyzer-" + Guid.NewGuid().ToString("N"));
    private readonly FakeEmbeddings _embeddings = new();
    private readonly FakeWriter _writer = new();
    private readonly AnalyzerOptions _options = new() { Clusters = 4, ThemesPerPolarity = 3, Seed = 5, EmbeddingRequestsPerSecond = 10_000, EmbeddingConcurrency = 4 };

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    /// <summary>Negative topics 0..3 and positive topics 4..7, sized 40/30/20/10. Topics 0 and 4 are generic.</summary>
    private static ReviewSample Sample()
    {
        var id = 0;
        List<SampledReview> Make(bool up, int firstTopic) =>
            [.. TopicSizes.SelectMany((size, t) => Enumerable.Range(0, size).Select(_ =>
                new SampledReview((++id).ToString("D5", CultureInfo.InvariantCulture), up, TestData.Now,
                    $"Review {id} is mostly about topic-{firstTopic + t} and explains it in a few sentences of detail.")))];
        var negative = Make(false, 0);
        var positive = Make(true, 4);
        return new ReviewSample(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 15), 12, 100, 100, positive, negative);
    }

    private ThemeAnalyzer Analyzer() => new(_embeddings, _writer, _options, NullLogger<ThemeAnalyzer>.Instance);

    private async Task<Core.Analysis.AnalysisResult> RunAsync()
    {
        var cache = new AnalysisCache(_dir);
        var analyzer = Analyzer();
        return await analyzer.RunAsync("Sekiro", analyzer.Plan(Sample(), cache), cache, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_PublishesTheLargestSpecificClusters_AndSkipsGenericOnes()
    {
        var result = await RunAsync();

        Assert.Equal(["Topic 1", "Topic 2", "Topic 3"], result.Complaints.Select(t => t.Title));
        Assert.Equal(["Topic 5", "Topic 6", "Topic 7"], result.Praise.Select(t => t.Title));
        Assert.Equal("topic-1", result.Complaints[0].Id);
    }

    [Fact]
    public async Task Run_ShareKeepsGenericReviewsInTheDenominator()
    {
        var result = await RunAsync();

        // 30 of 100 negative reviews, not 30 of the 60 in specific clusters.
        Assert.Equal([0.3, 0.2, 0.1], result.Complaints.Select(t => t.Share));
        Assert.Equal(200, result.ReviewsAnalyzed);
    }

    [Fact]
    public async Task Run_Again_ReusesEveryPaidResult()
    {
        await RunAsync();
        var (embedCalls, themeCalls) = (_embeddings.Calls, _writer.Calls);

        await RunAsync();

        Assert.Equal(200, embedCalls);
        Assert.Equal(embedCalls, _embeddings.Calls);
        Assert.Equal(themeCalls, _writer.Calls);
    }

    [Fact]
    public async Task Run_OverTheTokenCap_FailsBeforeAnyCall()
    {
        _options.MaxEmbeddingTokensPerRun = 100;

        await Assert.ThrowsAsync<CostLimitExceededException>(RunAsync);

        Assert.Equal(0, _embeddings.Calls);
        Assert.Equal(0, _writer.Calls);
    }

    [Fact]
    public async Task Run_InvalidThemeText_FailsAndIsNotCached()
    {
        _writer.Summary = "Read more at www.example.com";

        await Assert.ThrowsAsync<ThemeAnalysisException>(RunAsync);
        _writer.Summary = null;
        var callsBefore = _writer.Calls;
        await RunAsync();

        Assert.True(_writer.Calls > callsBefore);
    }

    [Fact]
    public async Task Run_NoSpecificCluster_Fails()
    {
        _writer.AllGeneric = true;

        await Assert.ThrowsAsync<ThemeAnalysisException>(RunAsync);
    }

    [Fact]
    public void Plan_CountsOnlyReviewsNotYetEmbedded()
    {
        var plan = Analyzer().Plan(Sample(), new AnalysisCache(_dir));

        Assert.Equal(200, plan.ReviewsToEmbed);
        Assert.True(plan.EstimatedUsd > 0);
    }

    private static int TopicOf(string text) =>
        int.Parse(TopicPattern().Match(text).Groups[1].Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"topic-(\d+)")]
    private static partial Regex TopicPattern();

    /// <summary>One direction per topic plus a little per-text noise.</summary>
    private sealed class FakeEmbeddings : IEmbeddingClient
    {
        private int _calls;

        public int Calls => _calls;

        public string ModelKey => "fake/8";

        public Task<Embedding> EmbedAsync(string text, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            var vector = new float[8];
            vector[TopicOf(text)] = 1f;
            vector[(text.Length + TopicOf(text)) % 8] += 0.01f * (text.Length % 5);
            return Task.FromResult(new Embedding(vector, text.Length / 4));
        }
    }

    private sealed class FakeWriter : IThemeWriter
    {
        public int Calls { get; private set; }

        public string? Summary { get; set; }

        public bool AllGeneric { get; set; }

        public string ModelKey => "fake-writer";

        public Task<ThemeDraft> DescribeAsync(ThemeRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            var topic = TopicOf(request.Reviews[0]);
            Assert.All(request.Reviews, r => Assert.Equal(topic, TopicOf(r)));
            var specific = !AllGeneric && topic % 4 != 0;
            return Task.FromResult(new ThemeDraft($"Topic {topic}", Summary ?? $"Players discuss topic {topic} at length.", specific, "fake-model-1"));
        }
    }
}
