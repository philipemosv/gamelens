using GameLens.Core.Reviews;

namespace GameLens.Pipeline;

/// <summary>Steam's count of positive and negative reviews created in one month.</summary>
public sealed record MonthCount(MonthPartition Month, int Positive, int Negative);

/// <summary>One Steam request of the sample: the first page of one time slice, one polarity.</summary>
public sealed record SampleSlice(DateRange Range, ReviewKind Kind, int PageSize);

/// <summary>
/// Decides which reviews to download from the monthly counts alone, before any review text is
/// read. Pure: same counts, same plan. The result is a sample stratified by month in proportion to
/// each month's reviews, which in expectation equals a uniform sample of the window (D-024),
/// with a bounded number of requests even for games with 100,000+ reviews a year.
/// </summary>
public static class SamplePlanner
{
    /// <summary>
    /// The window starts with the last <paramref name="startMonths"/> months and grows backwards
    /// until each polarity is expected to have <paramref name="minPerPolarity"/> eligible reviews
    /// (count × eligible rate). When even the whole history falls short, the whole history is used:
    /// the real eligible count is only known after download.
    /// </summary>
    /// <returns>Index of the window's first month.</returns>
    public static int WindowStart(
        IReadOnlyList<MonthCount> months, double positiveRate, double negativeRate, int minPerPolarity, int startMonths)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(startMonths, 1);
        long positive = 0, negative = 0;
        for (var start = months.Count - 1; start >= 0; start--)
        {
            positive += months[start].Positive;
            negative += months[start].Negative;
            var length = months.Count - start;
            if (length >= startMonths && positive * positiveRate >= minPerPolarity && negative * negativeRate >= minPerPolarity)
            {
                return start;
            }
        }

        return 0;
    }

    /// <summary>
    /// Splits <paramref name="target"/> reviews across months in proportion to their counts
    /// (largest remainder, ties to the newer month), never more than a month has. When the months
    /// hold no more than the target, every review is taken.
    /// </summary>
    public static int[] Quotas(IReadOnlyList<int> counts, int target)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(target);
        var total = counts.Sum(c => (long)c);
        if (total <= target)
        {
            return [.. counts];
        }

        var quotas = new int[counts.Count];
        var remainders = new (double Remainder, int Index)[counts.Count];
        var assigned = 0;
        for (var i = 0; i < counts.Count; i++)
        {
            var exact = (double)target * counts[i] / total;
            quotas[i] = (int)Math.Floor(exact);
            assigned += quotas[i];
            remainders[i] = (exact - quotas[i], i);
        }

        foreach (var (_, index) in remainders.OrderByDescending(r => r.Remainder).ThenByDescending(r => r.Index).Take(target - assigned))
        {
            quotas[index]++;
        }

        return quotas;
    }

    /// <summary>
    /// Steam sorts by newest first, so the first k pages of a busy month would cover only its last
    /// days. Instead the month is cut into k equal time slices and the first page of each is read:
    /// same number of requests, even coverage. Slices of one month ask for the same page size, so
    /// together they return about <paramref name="quota"/> reviews.
    /// </summary>
    public static IReadOnlyList<SampleSlice> Slices(DateRange range, int quota, ReviewKind kind)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(quota);
        if (quota == 0)
        {
            return [];
        }

        var seconds = (long)(range.End - range.Start).TotalSeconds;
        var pages = (int)Math.Min(seconds, (quota + ISteamReviewClient.FullPageSize - 1) / ISteamReviewClient.FullPageSize);
        var pageSize = (quota + pages - 1) / pages;
        var slices = new List<SampleSlice>(pages);
        for (var i = 0; i < pages; i++)
        {
            var start = range.Start.AddSeconds(seconds * i / pages);
            var end = i == pages - 1 ? range.End : range.Start.AddSeconds(seconds * (i + 1) / pages);
            slices.Add(new SampleSlice(new DateRange(start, end), kind, pageSize));
        }

        return slices;
    }

    /// <summary>Requests for both polarities of the given months, oldest month first.</summary>
    public static IReadOnlyList<SampleSlice> Plan(IReadOnlyList<MonthCount> months, int targetPerPolarity)
    {
        var positive = Quotas([.. months.Select(m => m.Positive)], targetPerPolarity);
        var negative = Quotas([.. months.Select(m => m.Negative)], targetPerPolarity);
        var slices = new List<SampleSlice>();
        for (var i = 0; i < months.Count; i++)
        {
            slices.AddRange(Slices(months[i].Month.Range, positive[i], ReviewKind.Positive));
            slices.AddRange(Slices(months[i].Month.Range, negative[i], ReviewKind.Negative));
        }

        return slices;
    }
}
