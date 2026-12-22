using System.Collections.Concurrent;

using GameLens.Collector.Storage;
using GameLens.Core.Reviews;
using GameLens.Core.Steam;

namespace GameLens.Collector;

/// <summary>
/// Collects one month: follows the cursor page by page (necessarily sequential, each page carries
/// the next cursor) and streams the reviews to the partition file.
/// </summary>
internal sealed class PartitionCollector(ISteamReviewClient steam, TimeProvider time)
{
    /// <param name="seenIds">
    /// Shared by all partitions of the run. Adjacent months do not overlap, so this should never
    /// drop anything; it is a safety net against a boundary mistake double-counting reviews.
    /// </param>
    public async Task<PartitionRecord> CollectAsync(
        SteamAppId appId,
        MonthPartition partition,
        ReviewStore store,
        ConcurrentDictionary<string, byte> seenIds,
        CancellationToken cancellationToken)
    {
        await using var writer = store.OpenPartition(partition.Key);

        var cursor = ISteamReviewClient.FirstPageCursor;
        var visitedCursors = new HashSet<string>(StringComparer.Ordinal) { cursor };
        ReviewSummary? summary = null;
        var collected = 0;
        var pages = 0;

        var maxPages = UnknownSizePageCap;

        while (true)
        {
            if (pages >= maxPages)
            {
                throw new InvalidOperationException($"Stopped after {pages} pages (cap {maxPages}); Steam kept returning new cursors.");
            }

            var page = await steam.GetPageAsync(appId, partition.Range, cursor, cancellationToken).ConfigureAwait(false);
            pages++;
            if (summary is null && page.Summary is not null)
            {
                summary = page.Summary;
                maxPages = PageCap(summary.TotalReviews);
            }

            var added = 0;
            foreach (var review in page.Reviews)
            {
                if (seenIds.TryAdd(review.Id, 0))
                {
                    await writer.WriteAsync(review, cancellationToken).ConfigureAwait(false);
                    added++;
                }
            }

            collected += added;

            // End of the month: an empty page, no cursor, a cursor we already followed (Steam can
            // hand back the same cursor at the end), or a page with nothing new (fresh cursors but
            // the same reviews would otherwise page forever).
            if (page.Reviews.Count == 0
                || added == 0
                || string.IsNullOrEmpty(page.NextCursor)
                || !visitedCursors.Add(page.NextCursor))
            {
                break;
            }

            cursor = page.NextCursor;
        }

        var expected = summary?.TotalReviews;
        var incomplete = !partition.IsOpen && expected is { } total && collected < total - Tolerance(total);

        // Only a good result replaces the month's file. An incomplete one is discarded (disposing
        // the writer deletes the .tmp), so a previously complete file is never overwritten by a
        // truncated re-collection.
        if (!incomplete)
        {
            await writer.CompleteAsync().ConfigureAwait(false);
        }

        return new PartitionRecord(
            // A closed month far below Steam's count probably ended early: mark it Failed so the
            // next run collects it again. Small gaps are normal (Steam's count can be off by one).
            Status: incomplete ? PartitionStatus.Failed
                : partition.IsOpen ? PartitionStatus.Open
                : PartitionStatus.Complete,
            Expected: summary?.TotalReviews,
            Collected: collected,
            Pages: pages,
            Positive: summary?.TotalPositive,
            Negative: summary?.TotalNegative,
            CollectedAt: time.GetUtcNow(),
            Error: incomplete ? $"Incomplete: collected {collected} of {expected} expected." : null);
    }

    /// <summary>Safety cap when Steam's count is unknown.</summary>
    internal const int UnknownSizePageCap = 10_000;

    /// <summary>Enough pages for the expected count plus a margin; more means something is wrong.</summary>
    internal static int PageCap(int expectedReviews) =>
        (expectedReviews + SteamPageSize - 1) / SteamPageSize + 20;

    /// <summary>Accepted shortfall against Steam's count: 1% or 5 reviews, whichever is larger.</summary>
    internal static int Tolerance(int expectedReviews) => Math.Max(5, expectedReviews / 100);

    private const int SteamPageSize = 100;
}
