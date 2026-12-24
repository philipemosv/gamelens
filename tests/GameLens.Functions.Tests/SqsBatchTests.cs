using Amazon.Lambda.SQSEvents;

using GameLens.DeepSeek;
using GameLens.Pipeline;

using Microsoft.Extensions.Logging.Abstractions;

namespace GameLens.Functions.Tests;

public sealed class SqsBatchTests
{
    private static SQSEvent Batch(params string[] ids) =>
        new() { Records = [.. ids.Select(id => new SQSEvent.SQSMessage { MessageId = id, Body = id })] };

    [Fact]
    public async Task Process_SomeMessagesFail_ReportsOnlyThoseForRetry()
    {
        var handled = new List<string>();

        var response = await SqsBatch.ProcessAsync(Batch("ok", "invalid", "steam-down", "ok-2"), TimeSpan.FromMinutes(5), (message, _) =>
        {
            handled.Add(message.MessageId);
            return message.Body switch
            {
                "invalid" => throw new InvalidMessageException("bad schema"),
                "steam-down" => throw new HttpRequestException("503"),
                _ => Task.CompletedTask,
            };
        }, NullLogger.Instance);

        Assert.Equal(["ok", "invalid", "steam-down", "ok-2"], handled);
        Assert.Equal(["invalid", "steam-down"], response.BatchItemFailures.Select(f => f.ItemIdentifier));
    }

    [Fact]
    public async Task Process_CancelsWorkBeforeTheLambdaTimeout()
    {
        var response = await SqsBatch.ProcessAsync(Batch("slow"), SqsBatch.SafetyMargin + TimeSpan.FromSeconds(1),
            async (_, ct) => await Task.Delay(TimeSpan.FromMinutes(1), ct), NullLogger.Instance);

        Assert.Equal(["slow"], response.BatchItemFailures.Select(f => f.ItemIdentifier));
    }

    [Fact]
    public void IsTerminal_DeepSeekRefusal_IsNotRetried()
    {
        Assert.True(FunctionHost.IsTerminal(new ThemeWriterException("DeepSeek returned 402")));
        Assert.False(FunctionHost.IsTerminal(new ThemeWriterException("DeepSeek returned 503 three times", transient: true)));
        Assert.True(FunctionHost.IsTerminal(new TerminalPipelineException("no reviews")));
        Assert.False(FunctionHost.IsTerminal(new HttpRequestException("503")));
        Assert.False(FunctionHost.IsTerminal(new OperationCanceledException()));
    }
}
