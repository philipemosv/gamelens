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

        while (true)
        {
            var page = await steam.GetPageAsync(appId, partition.Range, cursor, cancellationToken).ConfigureAwait(false);
            pages++;
            summary ??= page.Summary;

            foreach (var review in page.Reviews)
            {
                if (seenIds.TryAdd(review.Id, 0))
                {
                    await writer.WriteAsync(review, cancellationToken).ConfigureAwait(false);
                    collected++;
                }
            }

            // End of the month: an empty page, no cursor, or a cursor we already followed
            // (Steam can hand back the same cursor at the end; following it would loop forever).
            if (page.Reviews.Count == 0
                || string.IsNullOrEmpty(page.NextCursor)
                || !visitedCursors.Add(page.NextCursor))
            {
                break;
            }

            cursor = page.NextCursor;
        }

        await writer.CompleteAsync().ConfigureAwait(false);

        return new PartitionRecord(
            Status: partition.IsOpen ? PartitionStatus.Open : PartitionStatus.Complete,
            Expected: summary?.TotalReviews,
            Collected: collected,
            Pages: pages,
            Positive: summary?.TotalPositive,
            Negative: summary?.TotalNegative,
            CollectedAt: time.GetUtcNow());
    }
}
