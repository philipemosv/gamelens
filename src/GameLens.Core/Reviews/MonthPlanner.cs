namespace GameLens.Core.Reviews;

/// <summary>
/// Splits a game's review history into calendar months (UTC). Pure logic, no I/O.
/// </summary>
public static class MonthPlanner
{
    /// <param name="reviewsSince">First day with reviews (release or early access date).</param>
    /// <param name="now">
    /// Fixed once at the start of a run, so the open month has a stable end while it is paged.
    /// </param>
    public static IReadOnlyList<MonthPartition> Plan(DateOnly reviewsSince, DateTimeOffset now)
    {
        if (now.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("'now' must be in UTC.", nameof(now));
        }

        var monthStart = new DateTimeOffset(reviewsSince.Year, reviewsSince.Month, 1, 0, 0, 0, TimeSpan.Zero);
        if (monthStart >= now)
        {
            return [];
        }

        var partitions = new List<MonthPartition>();
        while (monthStart < now)
        {
            var nextMonth = monthStart.AddMonths(1);
            var isOpen = nextMonth > now;
            var end = isOpen ? now : nextMonth;
            partitions.Add(new MonthPartition(new DateRange(monthStart, end), isOpen));
            monthStart = nextMonth;
        }

        return partitions;
    }
}
