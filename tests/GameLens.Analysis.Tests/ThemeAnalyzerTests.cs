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
    private readonly FakeClassifier _classifier = new();
    private readonly AnalyzerOptions _options = new() { Clusters = 4, ThemesPerPolarity = 3, Seed = 5, EmbeddingRequestsPerSecond = 10_000, EmbeddingConcurrency = 4 };

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    /// <summary>Negative topics 0..3 and positive topics 4..7, sized 40/30/20/10. Topics 0 and 4 are generic.</summary>
    internal static ReviewSample Sample()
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

    private ThemeAnalyzer Analyzer() => new(_embeddings, _writer, _classifier, _options, NullLogger<ThemeAnalyzer>.Instance);

    private async Task<Core.Analysis.AnalysisResult> RunAsync()
    {
        var cache = new AnalysisCache(_dir);
        var analyzer = Analyzer();
        return (await analyzer.RunAsync("Sekiro", analyzer.Plan(Sample(), cache), cache, TestContext.Current.CancellationToken)).Result;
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
        var (embedCalls, themeCalls, classifierCalls) = (_embeddings.Calls, _writer.Calls, _classifier.Calls);

        await RunAsync();

        Assert.Equal(200, embedCalls);
        Assert.Equal(embedCalls, _embeddings.Calls);
        Assert.Equal(themeCalls, _writer.Calls);
        Assert.True(classifierCalls > 0);
        Assert.Equal(classifierCalls, _classifier.Calls);
    }

    [Fact]
    public async Task Run_OverTheTokenCap_FailsBeforeAnyCall()
    {
        _options.MaxEmbeddingTokensPerRun = 100;

        await Assert.ThrowsAsync<CostLimitExceededException>(RunAsync);

        Assert.Equal(0, _embeddings.Calls);
        Assert.Equal(0, _writer.Calls);
        Assert.Equal(0, _classifier.Calls);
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
    public async Task Run_CallsAfterPhase_AfterTheEmbeddingsAndEachPolarity()
    {
        var cache = new AnalysisCache(_dir);
        var analyzer = Analyzer();
        var phases = 0;

        await analyzer.RunAsync("Sekiro", analyzer.Plan(Sample(), cache), cache, _ => { phases++; return Task.CompletedTask; },
            TestContext.Current.CancellationToken);

        Assert.Equal(3, phases);
    }

    [Fact]
    public async Task Run_GroupedThemes_AreMergedWithTheirReviewsAdded()
    {
        _options.ThemesPerPolarity = 2;   // 3 specific themes in all: with 3 wanted, the floor (D-053) would undo the merge
        _writer.Merge = [1, 2];   // topics 1 and 2 are the same complaint

        var result = await RunAsync();

        Assert.Equal(["Topics 1 and 2", "Topic 3"], result.Complaints.Select(t => t.Title));
        Assert.Equal([0.5, 0.1], result.Complaints.Select(t => t.Share));   // 30 + 20 of 100
        Assert.Equal("topics-1-and-2", result.Complaints[0].Id);
    }

    [Fact]
    public async Task Run_MergedTextBreakingTheRules_UsesTheLargestThemesText_AndStillMerges()
    {
        _options.ThemesPerPolarity = 2;   // 3 specific themes in all: with 3 wanted, the floor (D-053) would undo the merge
        _writer.Merge = [1, 2];
        _writer.MergedTitle = "";

        var result = await RunAsync();

        Assert.Equal(["Topic 1", "Topic 3"], result.Complaints.Select(t => t.Title));   // topic 1 is the larger (30)
        // Shares come from classifying reviews against the published text (D-036), so the share
        // matches what the title says: topic 1 only, not the 30 + 20 of the merged group.
        Assert.Equal([0.3, 0.1], result.Complaints.Select(t => t.Share));
    }

    [Fact]
    public async Task Run_CachedGroupingWithBadMergedText_IsSettledAgain_WithoutANewCall()
    {
        _options.ThemesPerPolarity = 2;   // 3 specific themes in all: with 3 wanted, the floor (D-053) would undo the merge
        _writer.Merge = [1, 2];
        _writer.MergedTitle = "";
        await RunAsync();
        var groupingsBefore = _writer.GroupingCalls;

        var result = await RunAsync();

        Assert.Equal(groupingsBefore, _writer.GroupingCalls);
        Assert.Equal(["Topic 1", "Topic 3"], result.Complaints.Select(t => t.Title));
    }

    [Fact]
    public async Task Run_ThemeDroppedWhenGrouped_IsNotPublishedButStaysInTheDenominator()
    {
        _writer.Drop = 1;

        var result = await RunAsync();

        Assert.Equal(["Topic 2", "Topic 3"], result.Complaints.Select(t => t.Title));
        Assert.Equal([0.2, 0.1], result.Complaints.Select(t => t.Share));
    }

    [Fact]
    public async Task Run_GroupingThatListsAThemeTwice_IsRepaired_WithoutARetry()
    {
        _options.ThemesPerPolarity = 2;   // 3 specific themes in all: with 3 wanted, the floor (D-053) would undo the merge
        _writer.Merge = [1, 2];
        _writer.Repeat = 2;

        var result = await RunAsync();

        Assert.Equal(["Topics 1 and 2", "Topic 3"], result.Complaints.Select(t => t.Title));
    }

    [Fact]
    public async Task Run_GroupingThatLeavesAThemeOut_IsRepaired_AndTheThemeIsKept()
    {
        _writer.Omit = 3;

        var outcome = await RunAsync();
        var groupings = _writer.GroupingCalls;
        await RunAsync();

        Assert.Contains(outcome.Complaints, t => t.Title == "Topic 3");
        Assert.Equal(groupings, _writer.GroupingCalls);   // the answer was cached as given and repaired again
    }

    [Fact]
    public async Task Run_GroupingThatMergesEverySpecificTheme_IsSplitBackToThreeCandidates()
    {
        // The Sekiro praise case (D-053): every specific theme merged into one group.
        _writer.Merge = [1, 2, 3];

        var result = await RunAsync();
        var groupings = _writer.GroupingCalls;
        var again = await RunAsync();

        Assert.Equal(["Topic 1", "Topic 2", "Topic 3"], result.Complaints.Select(t => t.Title));
        Assert.Equal(result.Complaints, again.Complaints);   // the cached answer is split again on read
        Assert.Equal(groupings, _writer.GroupingCalls);
    }

    [Fact]
    public async Task Run_SendsOnlySpecificThemesToGrouping_LargestFirst()
    {
        await RunAsync();

        Assert.Equal(["Topic 1", "Topic 2", "Topic 3"], _writer.LastNegativeGrouping!.Themes.Select(t => t.Title));
        Assert.Equal([30, 20, 10], _writer.LastNegativeGrouping.Themes.Select(t => t.Reviews));
    }

    [Fact]
    public async Task Run_MoreNewThemeCallsThanTheCap_StopsBeforeTheNextCall()
    {
        _options.MaxThemeCallsPerRun = 3;

        await Assert.ThrowsAsync<CostLimitExceededException>(RunAsync);

        Assert.Equal(3, _writer.Calls);
    }

    [Fact]
    public async Task Run_FullyCached_IsNotStoppedByALowCap()
    {
        await RunAsync();
        _options.MaxThemeCallsPerRun = 1;

        var result = await RunAsync();

        Assert.NotEmpty(result.Complaints);
    }

    [Fact]
    public void Plan_EstimateIncludesTheWritersRetries()
    {
        var cache = new AnalysisCache(_dir);
        var once = Analyzer().Plan(Sample(), cache, attemptsPerCall: 1);
        var thrice = Analyzer().Plan(Sample(), cache, attemptsPerCall: 3);

        Assert.True(thrice.EstimatedUsd > once.EstimatedUsd);
    }

    [Fact]
    public void Truncate_NeverSplitsAnEmoji()
    {
        Assert.Equal("ab", ThemeAnalyzer.Truncate("ab😀cd", 3));
        Assert.Equal("ab😀", ThemeAnalyzer.Truncate("ab😀cd", 4));
    }

    [Fact]
    public async Task Run_AssignsEachReviewToItsPublishedThemeOrNull()
    {
        var cache = new AnalysisCache(_dir);
        var analyzer = Analyzer();
        var sample = Sample();

        var outcome = await analyzer.RunAsync("Sekiro", analyzer.Plan(sample, cache), cache, TestContext.Current.CancellationToken);

        Assert.Equal(200, outcome.Assignments.Count);
        Assert.All(sample.Negative, r => Assert.Equal(TopicOf(r.Text) == 0 ? null : $"topic-{TopicOf(r.Text)}", outcome.Assignments[r.Id]));
    }

    [Fact]
    public async Task Run_SharesComeFromClassification_NotClusterSizes()
    {
        _classifier.NoneForEvery = 2;   // the classifier says half of topic 1's reviews are about none

        var result = await RunAsync();

        Assert.Equal(0.15, result.Complaints.Single(t => t.Title == "Topic 1").Share);   // 15 of 100, cluster had 30
        Assert.Equal("Topic 2", result.Complaints[0].Title);                              // re-ordered by classified share
    }

    [Fact]
    public async Task Run_CandidateUnderTheMinimum_IsDroppedButStaysInTheDenominator()
    {
        _options.MinClassifiedReviews = 15;   // topic 3 has 10 classified reviews

        var cache = new AnalysisCache(_dir);
        var analyzer = Analyzer();
        var sample = Sample();
        var outcome = await analyzer.RunAsync("Sekiro", analyzer.Plan(sample, cache), cache, TestContext.Current.CancellationToken);

        Assert.Equal([0.3, 0.2], outcome.Result.Complaints.Select(t => t.Share));
        Assert.All(sample.Negative.Where(r => TopicOf(r.Text) == 3), r => Assert.Null(outcome.Assignments[r.Id]));
    }

    [Fact]
    public async Task Run_ClassifiesAUniformSampleIncludingGenericReviews()
    {
        _options.ClassifiedPerPolarity = 50;

        var cache = new AnalysisCache(_dir);
        var analyzer = Analyzer();
        var sample = Sample();
        var outcome = await analyzer.RunAsync("Sekiro", analyzer.Plan(sample, cache), cache, TestContext.Current.CancellationToken);

        var classifiedNegative = sample.Negative.Where(r => outcome.Assignments.ContainsKey(r.Id)).ToList();
        Assert.Equal(50, classifiedNegative.Count);
        Assert.Contains(classifiedNegative, r => TopicOf(r.Text) == 0);   // generic reviews are in the sample
    }

    [Fact]
    public async Task Run_MoreClassifierCallsThanTheCap_StopsBeforeTheNextCall()
    {
        _options.MaxClassifierCallsPerRun = 2;

        await Assert.ThrowsAsync<CostLimitExceededException>(RunAsync);

        Assert.Equal(2, _classifier.Calls);
    }

    [Fact]
    public async Task Run_EmbedderReturnsWrongVectorCount_Fails()
    {
        _embeddings.DropOne = true;

        await Assert.ThrowsAsync<InvalidDataException>(RunAsync);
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

    [GeneratedRegex(@"topic[- ](\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex TopicPattern();

    /// <summary>One direction per topic plus a little per-text noise. Batches of 7, to exercise chunking.</summary>
    internal sealed class FakeEmbeddings : IEmbeddingClient
    {
        private int _calls;

        public int Calls => _calls;

        public string ModelKey => "fake/8";

        public int MaxBatchSize => 7;

        public bool DropOne { get; set; }

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
        {
            Assert.InRange(texts.Count, 1, MaxBatchSize);
            Interlocked.Add(ref _calls, texts.Count);
            IReadOnlyList<float[]> vectors = [.. texts.Select(text =>
            {
                var vector = new float[8];
                vector[TopicOf(text)] = 1f;
                vector[(text.Length + TopicOf(text)) % 8] += 0.01f * (text.Length % 5);
                return vector;
            })];
            return Task.FromResult(DropOne ? [.. vectors.Skip(1)] : vectors);
        }
    }

    /// <summary>Labels a review with the candidate whose title names its topic ("Topic 2", "Topics 1 and 2"), else none.</summary>
    internal sealed class FakeClassifier : IThemeClassifier
    {
        private int _seen;

        public int Calls { get; private set; }

        /// <summary>When set, every n-th review of topic 1 is labelled none.</summary>
        public int? NoneForEvery { get; set; }

        public string ModelKey => "fake-classifier";

        public Task<JudgeAnswer> LabelAsync(JudgeRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            var labels = request.Reviews.Select(review =>
            {
                var topic = TopicOf(review);
                if (topic == 1 && NoneForEvery is { } every && ++_seen % every == 0)
                {
                    return new JudgeLabel(0, []);
                }

                var theme = request.Themes.FirstOrDefault(t => Regex.Matches(t.Title, @"\d+").Any(m => m.Value == topic.ToString(CultureInfo.InvariantCulture)));
                return new JudgeLabel(theme?.Number ?? 0, []);
            }).ToList();
            return Task.FromResult(new JudgeAnswer(labels, "fake-model-1"));
        }
    }

    internal sealed class FakeWriter : IThemeWriter
    {
        public int Calls { get; private set; }

        public string? Summary { get; set; }

        public bool AllGeneric { get; set; }

        /// <summary>Topics put in one group with a new title.</summary>
        public int[]? Merge { get; set; }

        /// <summary>Title of the merged group; empty breaks the theme text rules.</summary>
        public string? MergedTitle { get; set; }

        /// <summary>Topic whose group is marked generic.</summary>
        public int? Drop { get; set; }

        /// <summary>Topic left out of the answer (an invalid grouping).</summary>
        public int? Omit { get; set; }

        /// <summary>A topic listed once more, on its own, after its group (the Path of Exile 2 answer, D-050).</summary>
        public int? Repeat { get; set; }

        public int GroupingCalls { get; private set; }

        public ThemeGroupingRequest? LastNegativeGrouping { get; private set; }

        public string ModelKey => "fake-writer";

        public string GroupingModelKey => "fake-grouper";

        public Task<ThemeGrouping> GroupAsync(ThemeGroupingRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            GroupingCalls++;
            if (request.Polarity == Polarity.Negative)
            {
                LastNegativeGrouping = request;
            }

            var topics = request.Themes.Select(t => TopicOf(t.Title)).ToList();
            var groups = new List<ThemeGroup>();
            var merged = topics.Select((topic, i) => (topic, i)).Where(x => Merge?.Contains(x.topic) == true).Select(x => x.i).ToList();
            if (merged.Count > 1)
            {
                groups.Add(new ThemeGroup(merged, true, MergedTitle ?? $"Topics {string.Join(" and ", Merge!)}", "Players discuss these topics together."));
            }

            for (var i = 0; i < topics.Count; i++)
            {
                if ((merged.Count > 1 && merged.Contains(i)) || topics[i] == Omit)
                {
                    continue;
                }

                groups.Add(new ThemeGroup([i], topics[i] != Drop, null, null));
            }

            if (Repeat is { } repeated)
            {
                groups.Add(new ThemeGroup([topics.IndexOf(repeated)], true, null, null));
            }

            return Task.FromResult(new ThemeGrouping(groups, "fake-model-1"));
        }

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
