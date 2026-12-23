using GameLens.Core.Analysis;
using GameLens.Core.Games;
using GameLens.Core.Reviews;
using GameLens.Publishing;

using Microsoft.Extensions.Logging;

namespace GameLens.Pipeline;

/// <summary>
/// Writes a report and its games.json entry to the site bucket. The report goes first, so the
/// index never lists a missing file. Two analyses may finish together: games.json is updated with
/// a conditional write (If-Match on its ETag) and re-read on conflict, so neither entry is lost.
/// </summary>
public sealed partial class ReportPublisher(IObjectStore site, PipelineOptions options, ILogger<ReportPublisher> logger)
{
    public async Task PublishAsync(Game game, MonthlySeries series, AnalysisResult? analysis, CancellationToken cancellationToken)
    {
        var report = ReportBuilder.Build(game, series, analysis);
        await site.PutAsync(StorageKeys.SiteReport(game.AppId.Value), ContractJson.Serialize(report), StorageKeys.PublicJson, cancellationToken)
            .ConfigureAwait(false);

        for (var attempt = 1; ; attempt++)
        {
            var current = await site.GetAsync(StorageKeys.SiteIndex, cancellationToken).ConfigureAwait(false);
            var index = current is null ? null : ContractJson.ReadIndex(new MemoryStream(current.Content));
            var merged = ContractJson.Serialize(ReportBuilder.MergeIndex(index, report));
            if (await site.TryPutAsync(StorageKeys.SiteIndex, merged, StorageKeys.PublicJson, current?.ETag, cancellationToken).ConfigureAwait(false))
            {
                LogPublished(game.Name, attempt);
                return;
            }

            if (attempt >= options.IndexWriteAttempts)
            {
                // Transient: the message is retried later, when the other writer is done.
                throw new IOException($"games.json changed {attempt} times while publishing {game.Name}.");
            }

            LogIndexConflict(game.Name, attempt);
#pragma warning disable CA5394 // Not security: jitter so two writers do not retry in lockstep.
            await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(100, 400) * attempt), cancellationToken).ConfigureAwait(false);
#pragma warning restore CA5394
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Game}: report and index published (attempt {Attempt})")]
    private partial void LogPublished(string game, int attempt);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Game}: games.json changed by another writer (attempt {Attempt}), retrying")]
    private partial void LogIndexConflict(string game, int attempt);
}
