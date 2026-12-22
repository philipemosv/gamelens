using System.Globalization;

namespace GameLens.Core.Reviews;

/// <summary>
/// A half-open UTC time range: <see cref="Start"/> is included, <see cref="End"/> is not.
/// Adjacent ranges (one's End equals the next one's Start) never overlap, so a review
/// can only belong to one partition.
/// </summary>
public readonly record struct DateRange
{
    public DateTimeOffset Start { get; }
    public DateTimeOffset End { get; }

    public DateRange(DateTimeOffset start, DateTimeOffset end)
    {
        if (start.Offset != TimeSpan.Zero || end.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("Range bounds must be in UTC.");
        }

        if (end <= start)
        {
            throw new ArgumentException($"End ({end:O}) must be after start ({start:O}).");
        }

        Start = start;
        End = end;
    }

    /// <summary>Partition key such as "2019-04", taken from the start month.</summary>
    public string MonthKey => Start.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public override string ToString() => $"[{Start:O}, {End:O})";
}
