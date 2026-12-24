using Microsoft.Extensions.Logging;

namespace GameLens.Pipeline;

/// <summary>
/// Runs one stage for one message and decides its fate:
/// success or terminal failure → acknowledged, status written;
/// anything else (Steam down, throttling, the deadline) → thrown, so the queue delivers it again
/// after its visibility timeout and, after maxReceiveCount, moves it to the dead-letter queue.
/// </summary>
public sealed partial class StageRunner(IObjectStore data, Func<Exception, bool> isTerminal, TimeProvider time, ILogger<StageRunner> logger)
{
    public const string Completed = "completed";
    public const string Rejected = "rejected";

    public async Task RunAsync(string stage, string requestId, uint appId, Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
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

        var status = new StageStatus(requestId, appId, stage, outcome, detail, time.GetUtcNow());
        await data.PutAsync(StorageKeys.Status(requestId, stage), PipelineJson.Serialize(status, PipelineJson.Context.StageStatus),
            StorageKeys.Json, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Failures this library knows cannot be fixed by a retry.</summary>
    public static bool IsKnownTerminal(Exception ex) =>
        ex is TerminalPipelineException or GameLens.Analysis.CostLimitExceededException or GameLens.Analysis.ThemeAnalysisException;

    [LoggerMessage(Level = LogLevel.Error, Message = "{Stage} of request {RequestId} rejected, not retried: {Type}: {Reason}")]
    private partial void LogRejected(string stage, string requestId, string type, string reason);
}
