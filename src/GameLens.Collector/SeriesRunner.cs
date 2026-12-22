using GameLens.Collector.Storage;
using GameLens.Core.Games;
using GameLens.Core.Reviews;
using GameLens.Steam;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GameLens.Collector;

internal sealed record SeriesReport(int Written, int Skipped, int Failed);

/// <summary>
/// Series-only mode: one request per month (page size 1) to read Steam's positive/negative counts
/// for that month, without downloading review text. Gives every game a chart cheaply.
/// </summary>
internal sealed partial class SeriesRunner(
    ISteamReviewClient steam,
    SteamMetrics metrics,
    IOptions<CollectorOptions> options,
    TimeProvider time,
    ILogger<SeriesRunner> logger)
{
    public async Task<SeriesReport> RunAsync(IReadOnlyList<Game> games, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var now = time.GetUtcNow();
        int written = 0, skipped = 0, failedGames = 0;

        foreach (var game in games)
        {
            var store = new ReviewStore(settings.OutputDirectory, game.AppId);

            // One owner per game's monthly.json: if a full collection exists, it owns the series.
            if (store.HasFullCollection)
            {
                LogSkipped(game.Name);
                skipped++;
                continue;
            }

            // Cost: one request per month (page size 1, retries aside), e.g. 419 requests for five games
            // with 40 to 119 months each, against ~5,800 pages for a full Elden Ring collection.
            var plan = MonthPlanner.Plan(game.ReviewsSince, now);
            var scores = new MonthlyScore[plan.Count];
            var failedMonths = 0;
            var parallel = new ParallelOptions { MaxDegreeOfParallelism = settings.MaxParallelism, CancellationToken = cancellationToken };

            await Parallel.ForEachAsync(Enumerable.Range(0, plan.Count), parallel, async (i, ct) =>
            {
                var month = plan[i];
                try
                {
                    var page = await steam.GetPageAsync(game.AppId, month.Range, ISteamReviewClient.FirstPageCursor, ct, pageSize: 1)
                        .ConfigureAwait(false);
                    var summary = page.Summary ?? throw new InvalidDataException("First page has no summary.");
                    scores[i] = new MonthlyScore(month.Key, summary.TotalPositive, summary.TotalNegative, Partial: month.IsOpen);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    Interlocked.Increment(ref failedMonths);
                    LogMonthFailed(game.Name, month.Key, $"{ex.GetType().Name}: {ex.Message}");
                }
            }).ConfigureAwait(false);

            // A series with holes would draw a misleading chart: keep the previous file instead.
            if (failedMonths > 0)
            {
                failedGames++;
                LogGameFailed(game.Name, failedMonths);
                continue;
            }

            await store.SaveMonthlyAsync(new MonthlySeries(now, scores), cancellationToken).ConfigureAwait(false);
            written++;
            var reviews = scores.Sum(s => s.Positive + s.Negative);
            LogWritten(game.Name, plan.Count, reviews);
        }

        LogSummary(written, skipped, failedGames, metrics.Pages, metrics.Retries, metrics.Throttled);
        return new SeriesReport(written, skipped, failedGames);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Game}: skipped, a full collection owns its series")]
    private partial void LogSkipped(string game);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Game} {Month}: failed after retries: {Error}")]
    private partial void LogMonthFailed(string game, string month, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Game}: {Failed} months failed, previous monthly.json kept")]
    private partial void LogGameFailed(string game, int failed);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Game}: series written, {Months} months, {Reviews} reviews")]
    private partial void LogWritten(string game, int months, int reviews);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Done: {Written} series written, {Skipped} skipped, {Failed} failed; {Pages} requests, {Retries} retries ({Throttled} after HTTP 429)")]
    private partial void LogSummary(int written, int skipped, int failed, long pages, long retries, long throttled);
}
