using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;
using Amazon.Lambda.Serialization.SystemTextJson;
using Amazon.Lambda.SQSEvents;

using GameLens.Pipeline;
using GameLens.Steam;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

[assembly: LambdaSerializer(typeof(DefaultLambdaJsonSerializer))]

namespace GameLens.Functions;

/// <summary>Handler: GameLens.Functions::GameLens.Functions.CollectFunction::HandleAsync (queue gamelens-collect).</summary>
public sealed class CollectFunction
{
    private static readonly CachedHost Host = new(() => Task.FromResult(FunctionHost.BuildCollector()));

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Lambda instantiates the handler class; an instance method is the documented shape.")]
    public async Task<SQSBatchResponse> HandleAsync(SQSEvent sqsEvent, ILambdaContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var services = (await Host.GetAsync().ConfigureAwait(false)).Services;
        var job = services.GetRequiredService<CollectJob>();
        var runner = services.GetRequiredService<StageRunner>();
        return await SqsBatch.ProcessAsync(sqsEvent, context.RemainingTime, async (message, ct) =>
        {
            var request = Messages.ReadCollect(message.Body);
            using var scope = services.GetRequiredService<ILogger<CollectFunction>>().BeginScope(new Dictionary<string, object>
            {
                ["RequestId"] = request.RequestId,
                ["AppId"] = request.AppId,
            });
            var steam = services.GetRequiredService<SteamMetrics>();
            await FunctionHost.CountSteamThrottlingAsync(() => steam.Throttled, services.GetRequiredService<IMetrics>(),
                request.RequestId, request.AppId,
                () => runner.RunAsync(StageRunner.Collect, request.RequestId, request.AppId, token => job.HandleAsync(request, token), ct)).ConfigureAwait(false);
        }, services.GetRequiredService<ILogger<CollectFunction>>(), FunctionHost.MaxReceiveCount, message =>
        {
            var request = Messages.ReadCollect(message.Body);
            return FunctionHost.GiveUpAsync(services.GetRequiredService<JobProgress>(), request.RequestId, request.AppId);
        }).ConfigureAwait(false);
    }
}

/// <summary>Handler: GameLens.Functions::GameLens.Functions.AnalyzeFunction::HandleAsync (queue gamelens-analyze).</summary>
public sealed class AnalyzeFunction
{
    private static readonly CachedHost Host = new(FunctionHost.BuildAnalyzerAsync);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Lambda instantiates the handler class; an instance method is the documented shape.")]
    public async Task<SQSBatchResponse> HandleAsync(SQSEvent sqsEvent, ILambdaContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var services = (await Host.GetAsync().ConfigureAwait(false)).Services;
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
            await runner.RunAsync(StageRunner.Analyze, request.RequestId, request.AppId, token => job.HandleAsync(request, token), ct).ConfigureAwait(false);
        }, services.GetRequiredService<ILogger<AnalyzeFunction>>(), FunctionHost.MaxReceiveCount, message =>
        {
            var request = Messages.ReadAnalyze(message.Body);
            return FunctionHost.GiveUpAsync(services.GetRequiredService<JobProgress>(), request.RequestId, request.AppId);
        }).ConfigureAwait(false);
    }
}

/// <summary>Handler: GameLens.Functions::GameLens.Functions.ApiFunction::HandleAsync (HTTP API, POST /api/analyses).</summary>
public sealed class ApiFunction
{
    private static readonly CachedHost Host = new(() => Task.FromResult(FunctionHost.BuildApi()));

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Lambda instantiates the handler class; an instance method is the documented shape.")]
    public async Task<APIGatewayHttpApiV2ProxyResponse> HandleAsync(APIGatewayHttpApiV2ProxyRequest request, ILambdaContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var services = (await Host.GetAsync().ConfigureAwait(false)).Services;
        using var deadline = new CancellationTokenSource(context.RemainingTime - TimeSpan.FromSeconds(2));
        return await ApiHandler.HandleAsync(request, services.GetRequiredService<AnalysisRequests>(),
            services.GetRequiredService<ILogger<ApiFunction>>(), deadline.Token).ConfigureAwait(false);
    }
}

/// <summary>Handler: GameLens.Functions::GameLens.Functions.ImportCatalogFunction::HandleAsync (weekly schedule).</summary>
public sealed class ImportCatalogFunction
{
    private static readonly CachedHost Host = new(FunctionHost.BuildImporterAsync);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Lambda instantiates the handler class; an instance method is the documented shape.")]
    public async Task HandleAsync(Stream input, ILambdaContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var services = (await Host.GetAsync().ConfigureAwait(false)).Services;
        using var deadline = new CancellationTokenSource(context.RemainingTime - SqsBatch.SafetyMargin);
        await services.GetRequiredService<CatalogImportJob>().RunAsync(deadline.Token).ConfigureAwait(false);
    }
}
