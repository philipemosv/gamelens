using Amazon.Lambda.SQSEvents;

using GameLens.Pipeline;

using Microsoft.Extensions.Logging;

namespace GameLens.Functions;

/// <summary>
/// Runs each message of a batch and reports only the failed ones (ReportBatchItemFailures), so a
/// success is never delivered again because a neighbour failed. Work is cancelled
/// <see cref="SafetyMargin"/> before the Lambda timeout: a timeout kills the process without
/// running finally blocks, and paid results would be lost.
/// </summary>
internal static partial class SqsBatch
{
    public static readonly TimeSpan SafetyMargin = TimeSpan.FromSeconds(30);

    public static async Task<SQSBatchResponse> ProcessAsync(
        SQSEvent sqsEvent, TimeSpan remaining, Func<SQSEvent.SQSMessage, CancellationToken, Task> handle, ILogger logger)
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
            }
        }

        return new SQSBatchResponse(failures);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Message {MessageId} (receive {Receives}) is invalid and will reach the dead-letter queue: {Reason}")]
    private static partial void LogInvalid(ILogger logger, string messageId, string receives, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Message {MessageId} (receive {Receives}) failed and will be retried: {Type}: {Reason}")]
    private static partial void LogRetry(ILogger logger, string messageId, string receives, string type, string reason);
}
