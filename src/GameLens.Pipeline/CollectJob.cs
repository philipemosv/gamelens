using GameLens.Core.Games;

using Microsoft.Extensions.Logging;

namespace GameLens.Pipeline;

/// <summary>
/// Handles one collect message: snapshot of the game (series + sample) in the data bucket, then a
/// message to the analyze queue. Idempotent: the snapshot is named by the request id and its
/// manifest is written last, so a repeated message only re-sends the analyze message.
/// </summary>
public sealed partial class CollectJob(
    IObjectStore data,
    IAnalyzeSender analyzeQueue,
    GameResolver resolver,
    SampleCollector collector,
    TimeProvider time,
    ILogger<CollectJob> logger)
{
    public async Task HandleAsync(CollectRequest request, CancellationToken cancellationToken)
    {
        var next = new AnalyzeRequest(Messages.Schema, request.RequestId, request.AppId);

        // Covers a crash (or timeout) after the snapshot was written but before the message was sent.
        if (await data.GetAsync(StorageKeys.Manifest(request.AppId, request.RequestId), cancellationToken).ConfigureAwait(false) is not null)
        {
            LogAlreadyCollected(request.RequestId);
            await analyzeQueue.SendAsync(next, cancellationToken).ConfigureAwait(false);
            return;
        }

        var now = time.GetUtcNow();
        var (game, resolveCalls) = await resolver.ResolveAsync(request.AppId, request.Name, now, cancellationToken).ConfigureAwait(false);
        var sample = await collector.CollectAsync(game, now, resolveCalls, cancellationToken).ConfigureAwait(false);

        await data.PutAsync(StorageKeys.Reviews(request.AppId, request.RequestId), PipelineJson.WriteReviews(sample.Reviews),
            StorageKeys.JsonLines, cancellationToken).ConfigureAwait(false);
        await data.PutAsync(StorageKeys.Monthly(request.AppId, request.RequestId),
            PipelineJson.Serialize(sample.Series, PipelineJson.Context.MonthlySeries), StorageKeys.Json, cancellationToken).ConfigureAwait(false);
        await data.PutAsync(StorageKeys.Manifest(request.AppId, request.RequestId),
            PipelineJson.Serialize(Manifest(request, game, now, sample), PipelineJson.Context.SnapshotManifest), StorageKeys.Json, cancellationToken)
            .ConfigureAwait(false);

        await analyzeQueue.SendAsync(next, cancellationToken).ConfigureAwait(false);
        LogCollected(request.RequestId, game.Name);
    }

    private static SnapshotManifest Manifest(CollectRequest request, Game game, DateTimeOffset now, CollectedSample sample) =>
        new(Messages.Schema, request.RequestId, request.AppId, game.Name, game.ReviewsSince, game.ReleaseDate, now,
            sample.WindowFrom, sample.WindowMonths, sample.SteamCalls,
            sample.DownloadedPositive, sample.DownloadedNegative, sample.EligiblePositive, sample.EligibleNegative);

    [LoggerMessage(Level = LogLevel.Information, Message = "Request {RequestId}: snapshot already complete, analyze message sent again")]
    private partial void LogAlreadyCollected(string requestId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Request {RequestId}: {Game} collected, analysis queued")]
    private partial void LogCollected(string requestId, string game);
}
