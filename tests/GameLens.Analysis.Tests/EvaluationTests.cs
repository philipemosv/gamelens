using System.Globalization;

using GameLens.Core.Analysis;

namespace GameLens.Analysis.Tests;

public sealed class EvaluationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gamelens-eval-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static readonly IReadOnlyList<string> NoAlso = [];

    private static readonly IReadOnlyList<string> ThemeOrder = ["camera", "combat"];

    private static JudgeLabel L(int main) => new(main, []);

    [Fact]
    public void Shares_KeepNoneAndDroppedThemesInTheDenominator()
    {
        // 10 reviews: 5 about theme 1, 2 about theme 2 (under the minimum of 3), 3 about none.
        JudgeLabel[] labels = [L(1), L(1), L(1), L(1), L(1), L(2), L(2), L(0), L(0), L(0)];

        var selected = ClassifiedShares.Select(2, labels, minReviews: 3, take: 3);

        Assert.Equal(0, selected.Single().Index);
        Assert.Equal(0.5, selected.Single().Share);    // 5 of 10, not 5 of 7
    }

    [Fact]
    public void Shares_OrderByCount_TiesByDiscoveryOrder()
    {
        JudgeLabel[] labels = [L(2), L(2), L(3), L(3), L(1)];

        var selected = ClassifiedShares.Select(3, labels, minReviews: 1, take: 2);

        Assert.Equal([1, 2], selected.Select(s => s.Index));
    }


    [Fact]
    public void Kappa_MatchesTheTextbookExample()
    {
        // 50 items: both yes 20, A yes/B no 5, A no/B yes 10, both no 15 → po 0.7, pe 0.5, kappa 0.4.
        int[][] confusion = [[20, 5], [10, 15]];

        Assert.Equal(0.4, EvalMetrics.Kappa(confusion), 6);
    }

    [Fact]
    public void Compute_CountsAgreementPrecisionRecallAndLenientMatches()
    {
        var metrics = EvalMetrics.Compute(["a", "b"],
        [
            ("a", "a", NoAlso),
            ("a", "b", ["a"]),      // judge's main is b, but it also sees a: lenient match
            ("b", "b", NoAlso),
            ("none", "a", NoAlso),
        ]);

        Assert.Equal(["a", "b", "none"], metrics.Labels);
        Assert.Equal(0.5, metrics.Agreement);
        Assert.Equal(0.75, metrics.LenientAgreement);
        Assert.Equal(0.5, metrics.Precision[0]);        // pipeline put 2 in a, judge agrees with 1
        Assert.Equal(0.5, metrics.Recall[0]);           // judge put 2 in a, pipeline had 1 of them
        Assert.Null(metrics.Recall[2]);                 // judge never said none
    }

    private static List<SampledReview> Reviews(int count) =>
        [.. Enumerable.Range(1, count).Select(i => new SampledReview(i.ToString("D4", CultureInfo.InvariantCulture), false, TestData.Now, $"Review number {i} about topic {i % 3}."))];

    [Fact]
    public void Draw_IsSeededAndOnlyUsesReviewsWithAnAssignment()
    {
        var reviews = Reviews(100);
        var assignments = reviews.Take(80).ToDictionary(r => r.Id, r => (string?)"a");

        var first = EvalSampler.Draw(reviews, assignments, 30, 7);
        var again = EvalSampler.Draw(reviews, assignments, 30, 7);

        Assert.Equal(30, first.Count);
        Assert.Equal(first.Select(i => i.Id), again.Select(i => i.Id));
        Assert.All(first, i => Assert.True(assignments.ContainsKey(i.Id)));
    }

    private static readonly JudgeRequest Request = new("Sekiro", Polarity.Negative,
        [new(1, "Camera", "The camera fails in small rooms.")],
        ["the camera gets stuck behind walls every single time i fight a boss in a small room", "great game"]);

    [Fact]
    public void ValidateLabels_WrongCountOrUnknownTheme_IsRejected()
    {
        Assert.NotEmpty(JudgeValidator.Validate(new JudgeAnswer([new(1, [])], "m"), Request));
        Assert.NotEmpty(JudgeValidator.Validate(new JudgeAnswer([new(1, []), new(5, [])], "m"), Request));
        Assert.Empty(JudgeValidator.Validate(new JudgeAnswer([new(1, []), new(0, [])], "m"), Request));
    }

    [Fact]
    public void ValidateMissed_CopiedTextOrBadReviewNumbers_IsRejected()
    {
        var copied = new MissedTopicsAnswer([new("Camera", "The camera gets stuck behind walls every single time i fight a boss.", [1])], "m");
        var badNumbers = new MissedTopicsAnswer([new("Music", "Players love the soundtrack.", [3])], "m");

        Assert.NotEmpty(JudgeValidator.Validate(copied, Request));
        Assert.NotEmpty(JudgeValidator.Validate(badNumbers, Request));
    }

    [Fact]
    public void ValidateMissed_Errors_NeverQuoteTheTopicTitle()
    {
        // The title may copy a review; errors reach public CI logs (D-052).
        var copiedTitle = new MissedTopicsAnswer([new("The camera gets stuck behind walls every single time", "Players love the soundtrack.", [3])], "m");

        Assert.All(JudgeValidator.Validate(copiedTitle, Request), e => Assert.DoesNotContain("stuck behind walls", e, StringComparison.OrdinalIgnoreCase));
    }

    private static AnalysisResult Analysis() => new(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 1), 200, 100, 100, "e", "t",
        [new("camera", "Camera", "The camera fails in small rooms.", 0.5, 50)],
        [new("combat", "Combat", "Combat feels great.", 0.6, 60)]);

    private static (ReviewSample Sample, Dictionary<string, string?> Assignments) Data()
    {
        var negative = Reviews(100);
        var positive = Enumerable.Range(101, 100).Select(i => new SampledReview(i.ToString("D4", CultureInfo.InvariantCulture), true, TestData.Now, $"Positive review {i}.")).ToList();
        var assignments = negative.ToDictionary(r => r.Id, r => r.Text.EndsWith("topic 0.", StringComparison.Ordinal) ? null : (string?)"camera");
        foreach (var r in positive)
        {
            assignments[r.Id] = "combat";
        }

        return (new ReviewSample(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 1), 12, 100, 100, positive, negative), assignments);
    }

    [Fact]
    public async Task Run_ComputesMetricsPerPolarity_AndReusesCachedAnswers()
    {
        var judge = new FakeJudge();
        var evaluator = new ThemeEvaluator(judge, new EvalOptions { ReviewsPerPolarity = 30, ReviewsPerCall = 10 });
        var (sample, assignments) = Data();
        using var cache = new AnalysisCache(_dir);

        var result = await evaluator.RunAsync("Sekiro", Analysis(), sample, assignments, ThemeOrder, cache, new DateOnly(2026, 12, 23), TestContext.Current.CancellationToken);
        var calls = judge.Calls;
        await evaluator.RunAsync("Sekiro", Analysis(), sample, assignments, ThemeOrder, cache, new DateOnly(2026, 12, 23), TestContext.Current.CancellationToken);

        Assert.Equal(8, calls);                         // 3 label batches + 1 missed, per polarity
        Assert.Equal(evaluator.PlannedCalls, calls);
        Assert.Equal(calls, judge.Calls);               // second run fully cached
        Assert.Equal(1.0, result.Polarities[0].Metrics.Agreement);   // the fake judge agrees with the pipeline
    }

    [Fact]
    public async Task Run_OverTheCallCap_StopsBeforeTheNextCall()
    {
        var judge = new FakeJudge();
        var evaluator = new ThemeEvaluator(judge, new EvalOptions { ReviewsPerPolarity = 30, ReviewsPerCall = 10, MaxCallsPerRun = 2 });
        var (sample, assignments) = Data();
        using var cache = new AnalysisCache(_dir);

        await Assert.ThrowsAsync<CostLimitExceededException>(() =>
            evaluator.RunAsync("Sekiro", Analysis(), sample, assignments, ThemeOrder, cache, new DateOnly(2026, 12, 23), TestContext.Current.CancellationToken));
        Assert.Equal(2, judge.Calls);
    }

    [Fact]
    public async Task Run_MissedTopicUnderThreeReviews_IsNotReported()
    {
        var evaluator = new ThemeEvaluator(new FakeJudge { MissedReviews = [1, 2] }, new EvalOptions { ReviewsPerPolarity = 30, ReviewsPerCall = 10 });
        var (sample, assignments) = Data();
        using var cache = new AnalysisCache(_dir);

        var result = await evaluator.RunAsync("Sekiro", Analysis(), sample, assignments, ThemeOrder, cache, new DateOnly(2026, 12, 23), TestContext.Current.CancellationToken);

        Assert.All(result.Polarities, p => Assert.Empty(p.Missed));
    }

    [Fact]
    public async Task Run_ReviewsNoLongerMatchAssignments_FailsBeforeAnyCall()
    {
        var judge = new FakeJudge();
        var evaluator = new ThemeEvaluator(judge, new EvalOptions { ReviewsPerPolarity = 30, ReviewsPerCall = 10 });
        var (sample, _) = Data();
        using var cache = new AnalysisCache(_dir);

        await Assert.ThrowsAsync<ThemeAnalysisException>(() =>
            evaluator.RunAsync("Sekiro", Analysis(), sample, new Dictionary<string, string?>(), ThemeOrder, cache, new DateOnly(2026, 12, 23), TestContext.Current.CancellationToken));
        Assert.Equal(0, judge.Calls);
    }

    [Fact]
    public void Inputs_AssignmentsFromAnotherThemesFile_DoNotMatch()
    {
        byte[] themes = [1, 2, 3];
        var file = new AssignmentsFile(AnalysisJson.Sha256(themes), new Dictionary<string, string?>(), []);

        Assert.True(EvalInputs.Matches(themes, file));
        Assert.False(EvalInputs.Matches([1, 2, 4], file));
    }

    [Fact]
    public void Estimate_CountsEveryRoundAndTheLargerMissedCall()
    {
        var options = new EvalOptions { ReviewsPerPolarity = 60, ReviewsPerCall = 20, EstimatedInputTokensPerCall = 1_000_000, EstimatedOutputTokensPerCall = 0, EstimatedMissedInputTokensPerCall = 2_000_000 };

        // 6 label calls × 3 rounds × $1 + 2 missed calls × $2, all × 2 attempts.
        Assert.Equal(44m, options.EstimateUsd(attempts: 2, inputPrice: 1m, outputPrice: 1m));
    }

    [Fact]
    public async Task Report_HasMetricsAndThemeTitles_ButNoReviewText()
    {
        var evaluator = new ThemeEvaluator(new FakeJudge(), new EvalOptions { ReviewsPerPolarity = 30, ReviewsPerCall = 10 });
        var (sample, assignments) = Data();
        using var cache = new AnalysisCache(_dir);
        var result = await evaluator.RunAsync("Sekiro", Analysis(), sample, assignments, ThemeOrder, cache, new DateOnly(2026, 12, 23), TestContext.Current.CancellationToken);

        var markdown = EvalReport.ToMarkdown(result);

        Assert.Contains("Cohen's kappa", markdown, StringComparison.Ordinal);
        Assert.Contains("| Camera |", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Review number", markdown, StringComparison.Ordinal);
    }

    /// <summary>Agrees with the pipeline: a negative review is about the camera unless it ends with "topic 0.".</summary>
    internal sealed class FakeJudge : IThemeJudge
    {
        public int Calls { get; private set; }

        public string ModelKey => "fake-judge";

        public IReadOnlyList<int> MissedReviews { get; init; } = [1, 2, 3];

        public Task<JudgeAnswer> LabelAsync(JudgeRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new JudgeAnswer(
                [.. request.Reviews.Select(r => new JudgeLabel(r.EndsWith("topic 0.", StringComparison.Ordinal) ? 0 : 1, []))], "judge-1"));
        }

        public Task<MissedTopicsAnswer> FindMissedAsync(JudgeRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new MissedTopicsAnswer([new("Soundtrack", "Players mention the music often.", MissedReviews)], "judge-1"));
        }
    }
}
