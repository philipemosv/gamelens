using GameLens.Core.Reviews;

namespace GameLens.Core.Tests.Reviews;

public class MonthPlannerTests
{
    private static DateTimeOffset Utc(int year, int month, int day, int hour = 0) =>
        new(year, month, day, hour, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Plan_StartsAtTheFirstDayOfTheReviewsSinceMonth()
    {
        var plan = MonthPlanner.Plan(new DateOnly(2019, 3, 21), Utc(2019, 6, 10));

        Assert.Equal(Utc(2019, 3, 1), plan[0].Range.Start);
        Assert.Equal(["2019-03", "2019-04", "2019-05", "2019-06"], plan.Select(p => p.Key));
    }

    [Fact]
    public void Plan_ProducesAdjacentRangesWithoutGapsOrOverlap()
    {
        var plan = MonthPlanner.Plan(new DateOnly(2018, 11, 5), Utc(2019, 3, 2));

        for (var i = 1; i < plan.Count; i++)
        {
            Assert.Equal(plan[i - 1].Range.End, plan[i].Range.Start);
        }
    }

    [Fact]
    public void Plan_CrossesYearBoundary()
    {
        var plan = MonthPlanner.Plan(new DateOnly(2019, 12, 10), Utc(2020, 2, 1, 12));

        Assert.Equal(["2019-12", "2020-01", "2020-02"], plan.Select(p => p.Key));
    }

    [Fact]
    public void Plan_OnlyTheCurrentMonthIsOpen_AndItEndsAtNow()
    {
        var now = Utc(2026, 12, 22, 15);
        var plan = MonthPlanner.Plan(new DateOnly(2026, 10, 1), now);

        Assert.Equal([false, false, true], plan.Select(p => p.IsOpen));
        Assert.Equal(now, plan[^1].Range.End);
        Assert.Equal(Utc(2026, 12, 1), plan[^2].Range.End);
    }

    [Fact]
    public void Plan_WhenNowIsExactlyAMonthStart_LastFullMonthIsClosed()
    {
        var plan = MonthPlanner.Plan(new DateOnly(2026, 10, 15), Utc(2026, 12, 1));

        Assert.Equal(["2026-10", "2026-11"], plan.Select(p => p.Key));
        Assert.All(plan, p => Assert.False(p.IsOpen));
    }

    [Fact]
    public void Plan_ReturnsEmpty_WhenReviewsStartAfterNow()
    {
        Assert.Empty(MonthPlanner.Plan(new DateOnly(2030, 1, 1), Utc(2026, 12, 22)));
    }
}
