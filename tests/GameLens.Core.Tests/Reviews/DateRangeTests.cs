using GameLens.Core.Reviews;

namespace GameLens.Core.Tests.Reviews;

public class DateRangeTests
{
    private static readonly DateTimeOffset April = new(2019, 4, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Constructor_RejectsEndBeforeOrEqualToStart()
    {
        Assert.Throws<ArgumentException>(() => new DateRange(April, April));
        Assert.Throws<ArgumentException>(() => new DateRange(April, April.AddSeconds(-1)));
    }

    [Fact]
    public void Constructor_RejectsNonUtcBounds()
    {
        var brasilia = new DateTimeOffset(2019, 4, 1, 0, 0, 0, TimeSpan.FromHours(-3));
        Assert.Throws<ArgumentException>(() => new DateRange(brasilia, brasilia.AddDays(1)));
    }

    [Fact]
    public void MonthKey_UsesStartMonth()
    {
        Assert.Equal("2019-04", new DateRange(April, April.AddMonths(1)).MonthKey);
    }
}
