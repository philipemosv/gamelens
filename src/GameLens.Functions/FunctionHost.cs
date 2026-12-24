using Amazon;
using Amazon.BedrockRuntime;
using Amazon.S3;
using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;
using Amazon.SQS;

using GameLens.Analysis;
using GameLens.Bedrock;
using GameLens.Core.Games;
using GameLens.Core.Reviews;
using GameLens.DeepSeek;
using GameLens.Pipeline;
using GameLens.Steam;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GameLens.Functions;

/// <summary>
/// Services of one function, built once per Lambda container (cold start) and reused by every
/// invocation it serves. Settings come from appsettings.json; resource names from environment
/// variables set by the CDK stack. Credentials come from the function's IAM role, never from config.
/// </summary>
internal static class FunctionHost
{
    public const string DataBucketVariable = "GAMELENS_DATA_BUCKET";
    public const string SiteBucketVariable = "GAMELENS_SITE_BUCKET";
    public const string AnalyzeQueueVariable = "GAMELENS_ANALYZE_QUEUE_URL";
    public const string DeepSeekKeyVariable = "GAMELENS_DEEPSEEK_KEY_PARAMETER";

    public static IHost BuildCollector()
    {
        var builder = CreateBuilder();
        var services = builder.Services;
        services.AddSteamReviewClient();
        services.AddOptions<SteamOptions>().Bind(builder.Configuration.GetSection(SteamOptions.SectionName));
        services.AddSingleton<IAmazonSQS>(_ => new AmazonSQSClient());
        services.AddSingleton<IAnalyzeSender>(sp => new SqsAnalyzeSender(sp.GetRequiredService<IAmazonSQS>(), Required(AnalyzeQueueVariable)));
        services.AddSingleton<IReadOnlyList<Game>>(_ => GameCatalog.Load(Path.Combine(AppContext.BaseDirectory, GameCatalog.FileName)));
        services.AddSingleton(sp => new GameResolver(sp.GetRequiredService<ISteamReviewClient>(), sp.GetRequiredService<IReadOnlyList<Game>>(),
            sp.GetRequiredService<PipelineOptions>()));
        services.AddSingleton(sp => new SampleCollector(sp.GetRequiredService<ISteamReviewClient>(), sp.GetRequiredService<PipelineOptions>(),
            sp.GetRequiredService<AnalyzerOptions>().Sample, sp.GetRequiredService<ILogger<SampleCollector>>()));
        services.AddSingleton(sp => new CollectJob(sp.GetRequiredKeyedService<IObjectStore>(DataStore), sp.GetRequiredService<IAnalyzeSender>(),
            sp.GetRequiredService<GameResolver>(), sp.GetRequiredService<SampleCollector>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<CollectJob>>()));
        return builder.Build();
    }

    public static async Task<IHost> BuildAnalyzerAsync()
    {
        var builder = CreateBuilder();
        var services = builder.Services;

        // Read once per container from SSM Parameter Store (SecureString, decrypted with the
        // AWS-managed key). The value is never logged or written anywhere.
        using (var ssm = new AmazonSimpleSystemsManagementClient())
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
        {
            var parameter = await ssm.GetParameterAsync(new GetParameterRequest { Name = Required(DeepSeekKeyVariable), WithDecryption = true }, timeout.Token)
                .ConfigureAwait(false);
            builder.Configuration["DeepSeek:ApiKey"] = parameter.Parameter.Value;
        }

        services.AddOptions<DeepSeekOptions>().Bind(builder.Configuration.GetSection(DeepSeekOptions.SectionName))
            .Validate(o => o.MaxAttempts is >= 1 and <= 5, "DeepSeek:MaxAttempts must be between 1 and 5.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.ApiKey), "The DeepSeek key parameter is empty.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<DeepSeekOptions>>().Value);
        services.AddHttpClient<IThemeWriter, DeepSeekThemeWriter>((sp, http) =>
        {
            http.BaseAddress = sp.GetRequiredService<DeepSeekOptions>().BaseAddress;
            http.Timeout = TimeSpan.FromSeconds(90);
        });
        services.AddHttpClient<IThemeClassifier, DeepSeekThemeClassifier>((sp, http) =>
        {
            http.BaseAddress = sp.GetRequiredService<DeepSeekOptions>().BaseAddress;
            http.Timeout = TimeSpan.FromSeconds(120);
        });

        // Bedrock stays in us-east-1 (Cohere Embed v4 is enabled there); the function runs in us-east-2.
        var bedrockRegion = builder.Configuration["Aws:BedrockRegion"] ?? "us-east-1";
        services.AddSingleton<IEmbeddingClient>(_ => new CohereEmbeddingClient(new Lazy<IAmazonBedrockRuntime>(() =>
            new AmazonBedrockRuntimeClient(new AmazonBedrockRuntimeConfig
            {
                RegionEndpoint = RegionEndpoint.GetBySystemName(bedrockRegion),
                RetryMode = Amazon.Runtime.RequestRetryMode.Adaptive,
                MaxErrorRetry = 8,
            }))));
        services.AddSingleton<ThemeAnalyzer>();
        services.AddKeyedSingleton<IObjectStore>(SiteStore, (sp, _) => new S3ObjectStore(sp.GetRequiredService<IAmazonS3>(), Required(SiteBucketVariable)));
        services.AddSingleton(sp => new ReportPublisher(sp.GetRequiredKeyedService<IObjectStore>(SiteStore), sp.GetRequiredService<PipelineOptions>(),
            sp.GetRequiredService<ILogger<ReportPublisher>>()));
        services.AddSingleton(sp => new AnalyzeJob(sp.GetRequiredKeyedService<IObjectStore>(DataStore), sp.GetRequiredService<ThemeAnalyzer>(),
            sp.GetRequiredService<ReportPublisher>(), sp.GetRequiredService<AnalyzerOptions>(), sp.GetRequiredService<PipelineOptions>(),
            sp.GetRequiredService<DeepSeekOptions>().MaxAttempts, Path.GetTempPath(), sp.GetRequiredService<ILogger<AnalyzeJob>>()));
        return builder.Build();
    }

    /// <summary>
    /// Terminal for the functions: the library's own cases, plus DeepSeek refusing the key or the
    /// account, or never giving a valid answer. DeepSeek being down (network, 429, 5xx) is retried.
    /// </summary>
    public static bool IsTerminal(Exception ex) => StageRunner.IsKnownTerminal(ex) || ex is ThemeWriterException { Transient: false };

    private const string DataStore = "data";
    private const string SiteStore = "site";

    private static HostApplicationBuilder CreateBuilder()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false);

        // One JSON object per line: CloudWatch Logs Insights can filter on any field (e.g. RequestId).
        builder.Logging.AddConfiguration(builder.Configuration.GetSection("Logging"));
        builder.Logging.AddJsonConsole(o => o.IncludeScopes = true);

        var services = builder.Services;
        services.AddSingleton(TimeProvider.System);
        services.AddOptions<PipelineOptions>().Bind(builder.Configuration.GetSection(PipelineOptions.SectionName))
            .Validate(o => o.PriorEligibleRate is > 0 and <= 1 && o.OverCollect >= 1, "Pipeline rates out of range.")
            .Validate(o => o.MaxSteamCallsPerRequest >= 1 && o.SteamParallelism >= 1 && o.IndexWriteAttempts >= 1, "Pipeline limits must be >= 1.")
            .Validate(o => o.MaxUsdPerRun >= 0, "Pipeline:MaxUsdPerRun must be >= 0.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<PipelineOptions>>().Value);
        services.AddOptions<AnalyzerOptions>().Bind(builder.Configuration.GetSection(AnalyzerOptions.SectionName))
            .Validate(o => o.MaxPerPolarity >= o.MinPerPolarity && o.MinPerPolarity >= o.Clusters * 10, "Analyzer sample sizes out of range.")
            .Validate(o => o.EmbeddingRequestsPerSecond > 0 && o.EmbeddingConcurrency >= 1, "Analyzer embedding pace out of range.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<AnalyzerOptions>>().Value);
        services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client());
        services.AddKeyedSingleton<IObjectStore>(DataStore, (sp, _) => new S3ObjectStore(sp.GetRequiredService<IAmazonS3>(), Required(DataBucketVariable)));
        services.AddSingleton(sp => new StageRunner(sp.GetRequiredKeyedService<IObjectStore>(DataStore), IsTerminal,
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<StageRunner>>()));
        return builder;
    }

    private static string Required(string variable) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Environment variable {variable} is not set.");
}
