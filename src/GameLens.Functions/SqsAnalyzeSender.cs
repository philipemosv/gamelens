using Amazon.SQS;

using GameLens.Pipeline;

namespace GameLens.Functions;

internal sealed class SqsAnalyzeSender(IAmazonSQS sqs, string queueUrl) : IAnalyzeSender
{
    public Task SendAsync(AnalyzeRequest request, CancellationToken cancellationToken) =>
        sqs.SendMessageAsync(queueUrl, Messages.Write(request), cancellationToken);
}
