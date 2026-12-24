using Amazon.Lambda.SQSEvents;

using GameLens.Pipeline;

using Microsoft.Extensions.Logging;

namespace GameLens.Functions;

/// <summary>
/// Runs each message of a batch and reports only the failed ones (ReportBatchItemFailures), so a
/// success is never delivered again because a neighbour failed. Work is cancelled
/// <see cref="SafetyMargin"/> before the Lambda timeout: a timeout kills the process without
/// running finally blocks, and paid results would be lost. On the last receive the queue allows
/// (<c>maxReceiveCount</c>), a failing message is about to reach the dead-letter queue:
/// <c>onGiveUp</c> runs first, so its job is closed as failed instead of looking active for hours.
/// </summary>
internal static partial class SqsBatch
{
    /// <summary>
    /// After the deadline: final embedding flush (15 s) + spend flush (5 s) + cache save (20 s) +
    /// closing the job on the last receive (20 s) = 60 s, plus 15 s to spare (D-048).
    /// </summary>
    public static readonly TimeSpan SafetyMargin = TimeSpan.FromSeconds(75);

    public static async Task<SQSBatchResponse> ProcessAsync(
        SQSEvent sqsEvent,
        TimeSpan remaining,
        Func<SQSEvent.SQSMessage, CancellationToken, Task> handle,
        ILogger logger,
        int maxReceiveCount = 0,
        Func<SQSEvent.SQSMessage, Task>? onGiveUp = null)
    {
        var budget = remaining - SafetyMargin;
        using var deadline = new CancellationTokenSource(budget > TimeSpan.FromSeconds(1) ? budget : TimeSpan.FromSeconds(1));
        var failures = new List<SQSBatchResponse.BatchItemFailure>();
        foreach (var message in sqsEvent.Records ?? [])
        {
            var receives = message.Attributes?.GetValueOrDefault("ApproximateReceiveCount") ?? "?";
            try
            {
                await handle(message, deadline.Token).ConfigureAwait(false);
            }
            catch (InvalidMessageException ex)
            {
                // The body is not logged: anything can be in it.
                LogInvalid(logger, message.MessageId, receives, ex.Message);
                failures.Add(new SQSBatchResponse.BatchItemFailure { ItemIdentifier = message.MessageId });
            }
            catch (Exception ex)
            {
                LogRetry(logger, message.MessageId, receives, ex.GetType().Name, ex.Message);
                failures.Add(new SQSBatchResponse.BatchItemFailure { ItemIdentifier = message.MessageId });
                if (onGiveUp is not null && maxReceiveCount > 0 && int.TryParse(receives, out var count) && count >= maxReceiveCount)
                {
                    await GiveUpAsync(message, onGiveUp, logger).ConfigureAwait(false);
                }
            }
        }

        return new SQSBatchResponse(failures);
    }

    private static async Task GiveUpAsync(SQSEvent.SQSMessage message, Func<SQSEvent.SQSMessage, Task> onGiveUp, ILogger logger)
    {
        LogGiveUp(logger, message.MessageId);
        try
        {
            await onGiveUp(message).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Best effort: the job still expires on its own.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogGiveUpFailed(logger, message.MessageId, ex.GetType().Name, ex.Message);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Message {MessageId} failed its last attempt and goes to the dead-letter queue; closing its job")]
    private static partial void LogGiveUp(ILogger logger, string messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Message {MessageId}: job not closed ({Type}: {Reason}); it will expire")]
    private static partial void LogGiveUpFailed(ILogger logger, string messageId, string type, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Message {MessageId} (receive {Receives}) is invalid and will reach the dead-letter queue: {Reason}")]
    private static partial void LogInvalid(ILogger logger, string messageId, string receives, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Message {MessageId} (receive {Receives}) failed and will be retried: {Type}: {Reason}")]
    private static partial void LogRetry(ILogger logger, string messageId, string receives, string type, string reason);
}
