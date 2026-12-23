using Amazon.Lambda.Core;
using Amazon.Lambda.Serialization.SystemTextJson;
using Amazon.Lambda.SQSEvents;

using GameLens.Pipeline;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

[assembly: LambdaSerializer(typeof(DefaultLambdaJsonSerializer))]

namespace GameLens.Functions;

/// <summary>Handler: GameLens.Functions::GameLens.Functions.CollectFunction::HandleAsync (queue gamelens-collect).</summary>
public sealed class CollectFunction
{
    private static readonly Lazy<IHost> Host = new(FunctionHost.BuildCollector);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Lambda instantiates the handler class; an instance method is the documented shape.")]
    public Task<SQSBatchResponse> HandleAsync(SQSEvent sqsEvent, ILambdaContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var services = Host.Value.Services;
        var job = services.GetRequiredService<CollectJob>();
        var runner = services.GetRequiredService<StageRunner>();
        return SqsBatch.ProcessAsync(sqsEvent, context.RemainingTime, async (message, ct) =>
        {
            var request = Messages.ReadCollect(message.Body);
            using var scope = services.GetRequiredService<ILogger<CollectFunction>>().BeginScope(new Dictionary<string, object>
            {
                ["RequestId"] = request.RequestId,
                ["AppId"] = request.AppId,
            });
            await runner.RunAsync("collect", request.RequestId, request.AppId, token => job.HandleAsync(request, token), ct).ConfigureAwait(false);
        }, services.GetRequiredService<ILogger<CollectFunction>>());
    }
}

/// <summary>Handler: GameLens.Functions::GameLens.Functions.AnalyzeFunction::HandleAsync (queue gamelens-analyze).</summary>
public sealed class AnalyzeFunction
{
    private static readonly Lazy<Task<IHost>> Host = new(FunctionHost.BuildAnalyzerAsync);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Lambda instantiates the handler class; an instance method is the documented shape.")]
    public async Task<SQSBatchResponse> HandleAsync(SQSEvent sqsEvent, ILambdaContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var services = (await Host.Value.ConfigureAwait(false)).Services;
        var job = services.GetRequiredService<AnalyzeJob>();
        var runner = services.GetRequiredService<StageRunner>();
        return await SqsBatch.ProcessAsync(sqsEvent, context.RemainingTime, async (message, ct) =>
        {
            var request = Messages.ReadAnalyze(message.Body);
            using var scope = services.GetRequiredService<ILogger<AnalyzeFunction>>().BeginScope(new Dictionary<string, object>
            {
                ["RequestId"] = request.RequestId,
                ["AppId"] = request.AppId,
            });
            await runner.RunAsync("analyze", request.RequestId, request.AppId, token => job.HandleAsync(request, token), ct).ConfigureAwait(false);
        }, services.GetRequiredService<ILogger<AnalyzeFunction>>()).ConfigureAwait(false);
    }
}
