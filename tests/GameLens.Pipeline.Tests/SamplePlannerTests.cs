using GameLens.Core.Reviews;

namespace GameLens.Pipeline.Tests;

public sealed class SamplePlannerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);

    private static List<MonthCount> Months(params (int Positive, int Negative)[] counts)
    {
        var plan = MonthPlanner.Plan(DateOnly.FromDateTime(Now.UtcDateTime.AddMonths(-(counts.Length - 1))), Now);
        Assert.Equal(counts.Length, plan.Count);
        return [.. plan.Select((m, i) => new MonthCount(m, counts[i].Positive, counts[i].Negative))];
    }

    [Fact]
    public void WindowStart_EnoughInStartMonths_KeepsStartMonths()
    {
        var months = Months([.. Enumerable.Repeat((1000, 1000), 30)]);

        Assert.Equal(18, SamplePlanner.WindowStart(months, 0.25, 0.25, minPerPolarity: 500, startMonths: 12));
    }

    [Fact]
    public void WindowStart_FewNegatives_GrowsUntilBothPolaritiesAreExpectedToHaveEnough()
    {
        // 100 negatives a month × 0.25 = 25 eligible a month: 20 months for 500.
        var months = Months([.. Enumerable.Repeat((1000, 100), 30)]);

        Assert.Equal(10, SamplePlanner.WindowStart(months, 0.25, 0.25, minPerPolarity: 500, startMonths: 12));
    }

    [Fact]
    public void WindowStart_HistoryTooSmall_UsesTheWholeHistory()
    {
        var months = Months([.. Enumerable.Repeat((10, 1), 30)]);

        Assert.Equal(0, SamplePlanner.WindowStart(months, 0.25, 0.25, minPerPolarity: 500, startMonths: 12));
    }

    [Fact]
    public void Quotas_MoreReviewsThanTarget_AreProportionalAndSumToTarget()
    {
        var quotas = SamplePlanner.Quotas([1000, 3000, 6000], 1000);

        Assert.Equal([100, 300, 600], quotas);
    }

    [Fact]
    public void Quotas_Remainders_GoToLargestRemainderThenNewerMonth()
    {
        var quotas = SamplePlanner.Quotas([1, 1, 1], 2);

        Assert.Equal([0, 1, 1], quotas);
    }

    [Fact]
    public void Quotas_FewerReviewsThanTarget_TakesEverything()
    {
        Assert.Equal([5, 0, 7], SamplePlanner.Quotas([5, 0, 7], 1000));
    }

    [Fact]
    public void Slices_BusyMonth_CoversTheWholeMonthWithEqualSlices()
    {
        var month = new DateRange(new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero));

        var slices = SamplePlanner.Slices(month, 250, ReviewKind.Negative);

        Assert.Equal(3, slices.Count);
        Assert.All(slices, s => Assert.Equal(84, s.PageSize));
        Assert.All(slices, s => Assert.Equal(ReviewKind.Negative, s.Kind));
        Assert.Equal(month.Start, slices[0].Range.Start);
        Assert.Equal(month.End, slices[^1].Range.End);
        for (var i = 1; i < slices.Count; i++)
        {
            Assert.Equal(slices[i - 1].Range.End, slices[i].Range.Start);
            Assert.Equal(TimeSpan.FromDays(10), slices[i].Range.End - slices[i].Range.Start);
        }
    }

    [Fact]
    public void Slices_ZeroQuota_NoRequest()
    {
        var month = new DateRange(new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Empty(SamplePlanner.Slices(month, 0, ReviewKind.Positive));
    }

    [Fact]
    public void Plan_PopularGame_RequestsAreBoundedByTheTarget()
    {
        var months = Months([.. Enumerable.Repeat((50_000, 5_000), 12)]);

        var slices = SamplePlanner.Plan(months, targetPerPolarity: 8800);

        // 88 pages per polarity, plus at most one rounding page per month.
        Assert.InRange(slices.Count(s => s.Kind == ReviewKind.Positive), 88, 88 + 12);
        Assert.InRange(slices.Count(s => s.Kind == ReviewKind.Negative), 88, 88 + 12);
        Assert.InRange(slices.Where(s => s.Kind == ReviewKind.Positive).Sum(s => s.PageSize), 8800, 8800 + 12 * 100);
    }
}
