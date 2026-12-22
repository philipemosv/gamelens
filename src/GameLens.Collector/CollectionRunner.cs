using System.Collections.Concurrent;
using System.Text.Json;

using GameLens.Collector.Storage;
using GameLens.Core.Games;
using GameLens.Core.Reviews;
using GameLens.Steam;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GameLens.Collector;

internal sealed record CollectionReport(int Planned, int Skipped, int Collected, int Failed, long Reviews, TimeSpan Elapsed);

/// <summary>
/// Collects every month of one game, several months at a time.
/// </summary>
internal sealed partial class CollectionRunner(
    ISteamReviewClient steam,
    SteamMetrics metrics,
    IOptions<CollectorOptions> options,
    TimeProvider time,
    ILogger<CollectionRunner> logger)
{
    public async Task<CollectionReport> RunAsync(Game game, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var started = time.GetTimestamp();

        // "Now" is fixed once, so the open month has a stable end while it is being paged.
        var now = time.GetUtcNow();
        var plan = MonthPlanner.Plan(game.ReviewsSince, now);

        var store = new ReviewStore(settings.OutputDirectory, game.AppId);
        store.EnsureRawDirectory();
        var manifest = LoadManifestOrNew(store);
        manifest.AppId = game.AppId.Value;
        manifest.Game = game.Name;

        // Resume: a closed month with a final file is done. The open month and anything missing
        // or failed is collected (again).
        var pending = plan.Where(p => p.IsOpen || !IsDone(p, store, manifest)).ToList();
        LogPlan(game.Name, plan.Count, plan.Count - pending.Count, pending.Count, settings.MaxParallelism);

        var partitionCollector = new PartitionCollector(steam, time);
        var seenIds = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        using var manifestLock = new SemaphoreSlim(1, 1);
        var failed = 0;
        long reviews = 0;

        var parallel = new ParallelOptions
        {
            MaxDegreeOfParallelism = settings.MaxParallelism,
            CancellationToken = cancellationToken,
        };

        await Parallel.ForEachAsync(pending, parallel, async (partition, ct) =>
        {
            PartitionRecord record;
            try
            {
                record = await partitionCollector.CollectAsync(game.AppId, partition, store, seenIds, ct).ConfigureAwait(false);
                Interlocked.Add(ref reviews, record.Collected);
                if (record.Status == PartitionStatus.Failed)
                {
                    Interlocked.Increment(ref failed);
                    LogPartitionFailed(partition.Key, record.Error!);
                }
                else
                {
                    LogPartitionDone(partition.Key, record.Collected, record.Expected, record.Pages);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // One month failing must not stop the others. Only the exception type and message
                // are kept: never a response body (it contains author ids).
                Interlocked.Increment(ref failed);
                record = new PartitionRecord(PartitionStatus.Failed, null, 0, 0, null, null, time.GetUtcNow(),
                    $"{ex.GetType().Name}: {ex.Message}");
                LogPartitionFailed(partition.Key, record.Error!);
            }

            // Six workers finish at different moments; one at a time updates the manifest.
            await manifestLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                manifest.Months[partition.Key] = KeepPreviousCountsOnFailure(record, manifest.Months.GetValueOrDefault(partition.Key));
                await store.SaveManifestAsync(manifest, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A disk hiccup must not abort every other month. The in-memory manifest keeps the
                // record and the next save (next month, or the end of the run) writes it.
                LogManifestSaveFailed(ex.Message);
            }
            finally
            {
                manifestLock.Release();
            }
        }).ConfigureAwait(false);

        await store.SaveManifestAsync(manifest, cancellationToken).ConfigureAwait(false);   // final, authoritative save
        if (failed == 0)
        {
            await store.SaveMonthlyAsync(new MonthlySeries(now, BuildSeries(plan, manifest)), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // A series with a failed month is wrong either way: stale counts labelled with a newer
            // asOf, or a missing month the chart would silently join. Keep the previous file.
            LogSeriesKept(failed);
        }

        var report = new CollectionReport(plan.Count, plan.Count - pending.Count, pending.Count - failed, failed, reviews,
            time.GetElapsedTime(started));
        LogSummary(report.Collected, report.Skipped, report.Failed, report.Reviews, metrics.Pages, metrics.Retries,
            metrics.Throttled, report.Elapsed);
        return report;
    }

    /// <summary>
    /// A failed re-run (typically of the open month) must not erase what the previous run
    /// collected, or the chart would lose that month.
    /// </summary>
    private static PartitionRecord KeepPreviousCountsOnFailure(PartitionRecord record, PartitionRecord? previous) =>
        record is { Status: PartitionStatus.Failed, Positive: null } && previous is { Positive: not null }
            ? previous with { Status = PartitionStatus.Failed, CollectedAt = record.CollectedAt, Error = record.Error }
            : record;

    private CollectionManifest LoadManifestOrNew(ReviewStore store)
    {
        try
        {
            return store.LoadManifest() ?? new CollectionManifest();
        }
        catch (JsonException ex)
        {
            // Unlikely (writes are atomic), but a broken manifest should not block collection:
            // start over; months are recollected and the manifest is rebuilt.
            LogCorruptManifest(store.ManifestPath, ex.Message);
            return new CollectionManifest();
        }
    }

    private static bool IsDone(MonthPartition partition, ReviewStore store, CollectionManifest manifest) =>
        store.HasPartition(partition.Key)
        && manifest.Months.TryGetValue(partition.Key, out var record)
        && record.Status == PartitionStatus.Complete;

    private static List<MonthlyScore> BuildSeries(IReadOnlyList<MonthPartition> plan, CollectionManifest manifest) =>
        [.. plan
            .Where(p => manifest.Months.GetValueOrDefault(p.Key) is { Positive: not null, Negative: not null })
            .Select(p =>
            {
                var record = manifest.Months[p.Key];
                return new MonthlyScore(p.Key, record.Positive!.Value, record.Negative!.Value, Partial: p.IsOpen);
            })];

    [LoggerMessage(Level = LogLevel.Information,
        Message = "{Game}: {Months} months, {Skipped} already complete, {Pending} to collect, {Parallelism} at a time")]
    private partial void LogPlan(string game, int months, int skipped, int pending, int parallelism);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Month}: {Collected} reviews (Steam expected {Expected}) in {Pages} pages")]
    private partial void LogPartitionDone(string month, int collected, int? expected, int pages);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Failed} months failed: previous monthly.json kept; run again to retry")]
    private partial void LogSeriesKept(int failed);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Month}: failed after retries: {Error}")]
    private partial void LogPartitionFailed(string month, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not save the manifest, will retry with the next month: {Error}")]
    private partial void LogManifestSaveFailed(string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ignoring unreadable manifest {Path}: {Error}")]
    private partial void LogCorruptManifest(string path, string error);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Done: {Collected} months collected, {Skipped} skipped, {Failed} failed; {Reviews} reviews, " +
                  "{Pages} pages, {Retries} retries ({Throttled} after HTTP 429), {Elapsed}")]
    private partial void LogSummary(int collected, int skipped, int failed, long reviews, long pages, long retries,
        long throttled, TimeSpan elapsed);
}
