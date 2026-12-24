using Amazon.SQS;

using GameLens.Pipeline;

namespace GameLens.Functions;

internal sealed class SqsAnalyzeSender(IAmazonSQS sqs, string queueUrl) : IAnalyzeSender
{
    public Task SendAsync(AnalyzeRequest request, CancellationToken cancellationToken) =>
        sqs.SendMessageAsync(queueUrl, Messages.Write(request), cancellationToken);
}

internal sealed class SqsCollectSender(IAmazonSQS sqs, string queueUrl) : ICollectSender
{
    public Task SendAsync(CollectRequest request, CancellationToken cancellationToken) =>
        sqs.SendMessageAsync(queueUrl, Messages.Write(request), cancellationToken);
}
