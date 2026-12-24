using System.Collections.Concurrent;

using GameLens.Analysis;
using GameLens.Core.Games;
using GameLens.Core.Reviews;

using Microsoft.Extensions.Logging;

namespace GameLens.Pipeline;

public sealed record CollectedSample(
    MonthlySeries Series,
    IReadOnlyList<Review> Reviews,
    string WindowFrom,
    int WindowMonths,
    int SteamCalls,
    int DownloadedPositive,
    int DownloadedNegative,
    int EligiblePositive,
    int EligibleNegative);

/// <summary>
/// Collects what one analysis needs and nothing more: the monthly counts (one request per month,
/// which is also the chart) and a sample of review text sized from those counts.
/// </summary>
public sealed partial class SampleCollector(
    ISteamReviewClient steam,
    PipelineOptions options,
    SampleOptions sampleOptions,
    ILogger<SampleCollector> logger)
{
    public async Task<CollectedSample> CollectAsync(Game game, DateTimeOffset now, int callsSoFar, CancellationToken cancellationToken)
    {
        var calls = callsSoFar;
        var partitions = MonthPlanner.Plan(game.ReviewsSince, now);
        if (partitions.Count == 0)
        {
            throw new TerminalPipelineException($"{game.Name} has no review months before {now:yyyy-MM-dd}.");
        }

        CheckCap(game, calls + partitions.Count);
        var counts = new MonthCount[partitions.Count];
        await ForEachAsync(Enumerable.Range(0, partitions.Count), async (i, ct) =>
        {
            var page = await steam.GetPageAsync(game.AppId, partitions[i].Range, ISteamReviewClient.FirstPageCursor, ct, pageSize: 1)
                .ConfigureAwait(false);
            var summary = page.Summary ?? throw new InvalidDataException("First page has no summary.");
            counts[i] = new MonthCount(partitions[i], summary.TotalPositive, summary.TotalNegative);
        }, cancellationToken).ConfigureAwait(false);
        calls += partitions.Count;

        var series = new MonthlySeries(now, [.. counts.Select(c => new MonthlyScore(c.Month.Key, c.Positive, c.Negative, c.Month.IsOpen))]);
        var target = (int)Math.Ceiling(sampleOptions.MaxPerPolarity * options.OverCollect / options.PriorEligibleRate);
        var prior = options.PriorEligibleRate;
        var start = SamplePlanner.WindowStart(counts, prior, prior, sampleOptions.MinPerPolarity, sampleOptions.StartMonths);

        if (counts.Sum(c => (long)c.Positive) < sampleOptions.MinPerPolarity || counts.Sum(c => (long)c.Negative) < sampleOptions.MinPerPolarity)
        {
            // Even every review would not be enough: the report will have the chart only.
            LogTooFewReviews(game.Name);
            return new CollectedSample(series, [], counts[start].Month.Key, counts.Length - start, calls, 0, 0, 0, 0);
        }

        var reviews = new ConcurrentDictionary<string, Review>(StringComparer.Ordinal);
        calls = await DownloadAsync(game, SamplePlanner.Plan(counts[start..], target), reviews, calls, cancellationToken).ConfigureAwait(false);
        var (eligiblePositive, eligibleNegative) = CountEligible(reviews.Values);

        // One top-up pass: the prior rate was too optimistic for this game. The window grows to
        // what the measured rate needs; only the added (older) months are downloaded, with the
        // quotas they would have had in a single pass over the larger window.
        if ((eligiblePositive < sampleOptions.MinPerPolarity || eligibleNegative < sampleOptions.MinPerPolarity) && start > 0)
        {
            var positiveRate = Rate(eligiblePositive, reviews.Values.Count(r => r.VotedUp), prior);
            var negativeRate = Rate(eligibleNegative, reviews.Values.Count(r => !r.VotedUp), prior);
            var wider = SamplePlanner.WindowStart(counts, positiveRate, negativeRate, sampleOptions.MinPerPolarity, sampleOptions.StartMonths);
            if (wider < start)
            {
                var all = SamplePlanner.Plan(counts[wider..], target);
                var added = all.Where(s => s.Range.Start < counts[start].Month.Range.Start).ToList();
                LogTopUp(game.Name, start - wider, added.Count);
                calls = await DownloadAsync(game, added, reviews, calls, cancellationToken).ConfigureAwait(false);
                (eligiblePositive, eligibleNegative) = CountEligible(reviews.Values);
                start = wider;
            }
        }

        var sorted = reviews.Values.OrderBy(r => r.Id, StringComparer.Ordinal).ToList();
        var downloadedPositive = sorted.Count(r => r.VotedUp);
        LogCollected(game.Name, counts.Length - start, calls, downloadedPositive, sorted.Count - downloadedPositive, eligiblePositive, eligibleNegative);
        return new CollectedSample(series, sorted, counts[start].Month.Key, counts.Length - start, calls,
            downloadedPositive, sorted.Count - downloadedPositive, eligiblePositive, eligibleNegative);
    }

    private async Task<int> DownloadAsync(
        Game game, IReadOnlyList<SampleSlice> slices, ConcurrentDictionary<string, Review> reviews, int calls, CancellationToken cancellationToken)
    {
        CheckCap(game, calls + slices.Count);

        await ForEachAsync(slices, async (slice, ct) =>
        {
            var page = await steam.GetPageAsync(game.AppId, slice.Range, ISteamReviewClient.FirstPageCursor, ct, slice.PageSize, slice.Kind)
                .ConfigureAwait(false);
            foreach (var review in page.Reviews)
            {
                // Steam already filters by review_type; this guards against a mismatch silently mixing polarities.
                if (review.VotedUp == (slice.Kind == ReviewKind.Positive))
                {
                    reviews.TryAdd(review.Id, review);
                }
            }
        }, cancellationToken).ConfigureAwait(false);
        return calls + slices.Count;
    }

    /// <summary>Checked before each phase: a bug in the plan must not turn into thousands of calls, or a run longer than the function timeout.</summary>
    private void CheckCap(Game game, int planned)
    {
        if (planned > options.MaxSteamCallsPerRequest)
        {
            throw new TerminalPipelineException($"{game.Name}: {planned} Steam requests planned, over the cap of {options.MaxSteamCallsPerRequest}.");
        }
    }

    /// <summary>Same rules as the analyzer's sampler (clean, filter, drop copies), so the counts agree.</summary>
    internal static (int Positive, int Negative) CountEligible(IEnumerable<Review> reviews)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int positive = 0, negative = 0;
        foreach (var review in reviews.OrderBy(r => r.Id, StringComparer.Ordinal))
        {
            var text = ReviewText.Clean(review.Text);
            if (ReviewText.IsEligible(text) && seen.Add(ReviewText.DuplicateKey(text)))
            {
                _ = review.VotedUp ? positive++ : negative++;
            }
        }

        return (positive, negative);
    }

    private static double Rate(int eligible, int downloaded, double prior) =>
        downloaded == 0 ? prior : Math.Max(0.01, Math.Min(prior, (double)eligible / downloaded));

    private Task ForEachAsync<T>(IEnumerable<T> items, Func<T, CancellationToken, ValueTask> body, CancellationToken cancellationToken) =>
        Parallel.ForEachAsync(items, new ParallelOptions { MaxDegreeOfParallelism = options.SteamParallelism, CancellationToken = cancellationToken }, body);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Game}: fewer reviews in the whole history than one polarity needs; chart only")]
    private partial void LogTooFewReviews(string game);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Game}: too few eligible reviews, window grows by {Months} months ({Requests} more requests)")]
    private partial void LogTopUp(string game, int months, int requests);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Game}: {Months} months sampled with {Calls} Steam requests; downloaded {Positive} positive and {Negative} negative, eligible {EligiblePositive} and {EligibleNegative}")]
    private partial void LogCollected(string game, int months, int calls, int positive, int negative, int eligiblePositive, int eligibleNegative);
}
