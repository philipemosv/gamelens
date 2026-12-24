using Microsoft.Extensions.Logging;

namespace GameLens.Pipeline;

/// <summary>
/// Runs one stage for one message and decides its fate:
/// success or terminal failure → acknowledged, status written;
/// anything else (Steam down, throttling, the deadline) → thrown, so the queue delivers it again
/// after its visibility timeout and, after maxReceiveCount, moves it to the dead-letter queue.
/// With <paramref name="progress"/>, the job moves too: to the stage's state before the work, to
/// ready after the last stage, to failed on a terminal failure.
/// </summary>
public sealed partial class StageRunner(
    IObjectStore data, Func<Exception, bool> isTerminal, TimeProvider time, ILogger<StageRunner> logger, JobProgress? progress = null)
{
    public const string Completed = "completed";
    public const string Rejected = "rejected";
    public const string Collect = "collect";
    public const string Analyze = "analyze";

    public async Task RunAsync(string stage, string requestId, uint appId, Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        var running = stage switch
        {
            Collect => JobState.Collecting,
            Analyze => JobState.Analyzing,
            _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unknown stage."),
        };
        await MoveAsync(requestId, appId, running, "", cancellationToken).ConfigureAwait(false);

        string outcome, detail;
        try
        {
            await work(cancellationToken).ConfigureAwait(false);
            (outcome, detail) = (Completed, "");
        }
        catch (Exception ex) when (isTerminal(ex))
        {
            LogRejected(stage, requestId, ex.GetType().Name, ex.Message);
            (outcome, detail) = (Rejected, ex.Message);
        }

        if (outcome == Rejected)
        {
            await MoveAsync(requestId, appId, JobState.Failed, detail, cancellationToken).ConfigureAwait(false);
        }
        else if (stage == Analyze)
        {
            await MoveAsync(requestId, appId, JobState.Ready, "", cancellationToken).ConfigureAwait(false);
        }

        var status = new StageStatus(requestId, appId, stage, outcome, detail, time.GetUtcNow());
        await data.PutAsync(StorageKeys.Status(requestId, stage), PipelineJson.Serialize(status, PipelineJson.Context.StageStatus),
            StorageKeys.Json, CancellationToken.None).ConfigureAwait(false);
    }

    private Task MoveAsync(string requestId, uint appId, JobState to, string detail, CancellationToken cancellationToken) =>
        progress is null ? Task.CompletedTask : progress.MoveAsync(requestId, appId, to, detail, cancellationToken);

    /// <summary>Failures this library knows cannot be fixed by a retry.</summary>
    public static bool IsKnownTerminal(Exception ex) =>
        ex is TerminalPipelineException or GameLens.Analysis.CostLimitExceededException or GameLens.Analysis.ThemeAnalysisException;

    [LoggerMessage(Level = LogLevel.Error, Message = "{Stage} of request {RequestId} rejected, not retried: {Type}: {Reason}")]
    private partial void LogRejected(string stage, string requestId, string type, string reason);
}
