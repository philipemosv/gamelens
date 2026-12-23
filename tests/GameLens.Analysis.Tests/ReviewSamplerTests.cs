using GameLens.Core.Reviews;

namespace GameLens.Analysis.Tests;

public class ReviewSamplerTests
{
    private static readonly SampleOptions Options = new(StartMonths: 12, MinPerPolarity: 50, MaxPerPolarity: 100, Seed: 7);

    [Fact]
    public void Draw_EnoughReviewsInTheLastYear_UsesTheStartWindow()
    {
        var sample = ReviewSampler.Draw(TestData.Monthly(months: 36, positivePerMonth: 10, negativePerMonth: 5), Options);

        Assert.Equal(12, sample.Months);
        Assert.Equal(new DateOnly(2026, 1, 1), sample.From);
        Assert.Equal(new DateOnly(2026, 12, 15), sample.To);
    }

    [Fact]
    public void Draw_FewNegativeReviews_GrowsTheWindowBackwards()
    {
        // 2 negatives a month: 50 needs 25 months.
        var sample = ReviewSampler.Draw(TestData.Monthly(months: 36, positivePerMonth: 10, negativePerMonth: 2), Options);

        Assert.Equal(25, sample.Months);
        Assert.Equal(50, sample.Negative.Count);
    }

    [Fact]
    public void Draw_NotEnoughInTheWholeHistory_Fails()
    {
        Assert.Throws<InsufficientReviewsException>(() =>
            ReviewSampler.Draw(TestData.Monthly(months: 6, positivePerMonth: 10, negativePerMonth: 2), Options));
    }

    [Fact]
    public void Draw_CapsEachPolarity_WithTheSameSampleForTheSameSeed()
    {
        var reviews = TestData.Monthly(months: 12, positivePerMonth: 30, negativePerMonth: 10).ToList();

        var first = ReviewSampler.Draw(reviews, Options);
        var second = ReviewSampler.Draw(Enumerable.Reverse(reviews), Options);

        Assert.Equal(100, first.Positive.Count);
        Assert.Equal(first.Positive.Select(r => r.Id), second.Positive.Select(r => r.Id));
        Assert.Equal(first.Positive.Select(r => r.Id).Order(StringComparer.Ordinal), first.Positive.Select(r => r.Id));
    }

    [Fact]
    public void Draw_CopypastaCountsOnce()
    {
        var reviews = TestData.Monthly(months: 12, positivePerMonth: 10, negativePerMonth: 10).ToList();
        var copy = reviews[0].Text;
        reviews.AddRange(Enumerable.Range(0, 30).Select(i => reviews[0] with { Id = $"copy{i}", Text = copy.ToUpperInvariant() + "!!" }));

        var sample = ReviewSampler.Draw(reviews, Options with { MaxPerPolarity = 1000 });

        Assert.Equal(120, sample.EligiblePositive);
    }

    [Fact]
    public void Draw_IgnoresIneligibleReviews()
    {
        var reviews = TestData.Monthly(months: 12, positivePerMonth: 10, negativePerMonth: 10)
            .Append(new Review("short", TestData.Now, TestData.Now, "english", false, 1, 0, false, "bad"));

        var sample = ReviewSampler.Draw(reviews, Options with { MaxPerPolarity = 1000 });

        Assert.DoesNotContain(sample.Negative, r => r.Id == "short");
    }
}
