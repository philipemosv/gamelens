using Amazon;
using Amazon.BedrockRuntime;
using Amazon.RDSDataService;
using Amazon.S3;
using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;
using Amazon.SQS;

using GameLens.Analysis;
using GameLens.Bedrock;
using GameLens.Core.Games;
using GameLens.Core.Reviews;
using GameLens.Core.Steam;
using GameLens.Database;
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
    public const string SteamKeyVariable = "GAMELENS_STEAM_KEY_PARAMETER";
    public const string CollectQueueVariable = "GAMELENS_COLLECT_QUEUE_URL";
    public const string ClusterArnVariable = "GAMELENS_DB_CLUSTER_ARN";
    public const string SecretArnVariable = "GAMELENS_DB_SECRET_ARN";
    public const string DatabaseNameVariable = "GAMELENS_DB_NAME";
    public const string MaxReceiveCountVariable = "GAMELENS_MAX_RECEIVE_COUNT";

    /// <summary>Queue workers can wait for a resuming database: a long resume after a day asleep takes 30 s or more.</summary>
    private static readonly TimeSpan WorkerResumeBudget = TimeSpan.FromSeconds(60);

    /// <summary>Below the API's 25 s timeout (itself below API Gateway's and CloudFront's 30 s): then the page is told "starting".</summary>
    private static readonly TimeSpan ApiResumeBudget = TimeSpan.FromSeconds(18);

    /// <summary>Receives allowed by the function's queue (0 when unset: never "last attempt").</summary>
    public static int MaxReceiveCount =>
        int.TryParse(Environment.GetEnvironmentVariable(MaxReceiveCountVariable), System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;

    public static IHost BuildCollector()
    {
        var builder = CreateBuilder(WorkerResumeBudget, withProgress: true);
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
        var builder = CreateBuilder(WorkerResumeBudget, withProgress: true);
        var services = builder.Services;
        builder.Configuration["DeepSeek:ApiKey"] = await ReadSecureParameterAsync(Required(DeepSeekKeyVariable)).ConfigureAwait(false);

        services.AddOptions<DeepSeekOptions>().Bind(builder.Configuration.GetSection(DeepSeekOptions.SectionName))
            .Validate(o => o.MaxAttempts is >= 1 and <= 5, "DeepSeek:MaxAttempts must be between 1 and 5.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.ApiKey), "The DeepSeek key parameter is empty.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<DeepSeekOptions>>().Value);

        // What the run spends (D-048): one meter per container, fed by every paid client.
        services.AddOptions<SpendPrices>().Bind(builder.Configuration.GetSection(SpendPrices.SectionName))
            .Validate(o => o.ChatCacheHitPerMillion > 0 && o.ChatCacheMissPerMillion > 0 && o.ChatOutputPerMillion > 0 && o.EmbeddingPerMillion > 0,
                "Spend prices must be > 0: a zero price would turn the cap off for that cost.")
            .ValidateOnStart();
        services.AddSingleton(sp => new SpendMeter(sp.GetRequiredService<IOptions<SpendPrices>>().Value));
        services.AddSingleton<ISpendLedger>(sp => new PostgresSpendLedger(sp.GetRequiredService<IDataApi>()));
        services.AddSingleton(sp => new SpendRecorder(sp.GetRequiredService<SpendMeter>(), sp.GetRequiredService<ISpendLedger>(),
            sp.GetRequiredService<SpendCaps>(), sp.GetRequiredService<ILogger<SpendRecorder>>()));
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
        services.AddSingleton<IEmbeddingClient>(sp => new MeteredEmbeddingClient(new CohereEmbeddingClient(new Lazy<IAmazonBedrockRuntime>(() =>
            new AmazonBedrockRuntimeClient(new AmazonBedrockRuntimeConfig
            {
                RegionEndpoint = RegionEndpoint.GetBySystemName(bedrockRegion),
                RetryMode = Amazon.Runtime.RequestRetryMode.Adaptive,
                MaxErrorRetry = 8,
            }))), sp.GetRequiredService<SpendMeter>()));
        services.AddSingleton<ThemeAnalyzer>();
        services.AddSingleton<IEmbeddingStore>(sp => new PostgresEmbeddingStore(sp.GetRequiredService<IDataApi>()));
        services.AddSingleton(sp => new ReportPublisher(sp.GetRequiredKeyedService<IObjectStore>(SiteStore), sp.GetRequiredService<PipelineOptions>(),
            sp.GetRequiredService<ILogger<ReportPublisher>>()));
        services.AddSingleton(sp => new AnalyzeJob(sp.GetRequiredKeyedService<IObjectStore>(DataStore), sp.GetRequiredService<ThemeAnalyzer>(),
            sp.GetRequiredService<ReportPublisher>(), sp.GetRequiredService<AnalyzerOptions>(), sp.GetRequiredService<PipelineOptions>(),
            sp.GetRequiredService<DeepSeekOptions>().MaxAttempts, Path.GetTempPath(), sp.GetRequiredService<ILogger<AnalyzeJob>>(),
            sp.GetRequiredService<IEmbeddingStore>(), sp.GetRequiredService<SpendRecorder>(), sp.GetRequiredService<IMetrics>()));
        return builder.Build();
    }

    /// <summary>POST /api/analyses: reads the site bucket, writes status files, one database call, one SQS message.</summary>
    public static IHost BuildApi()
    {
        var builder = CreateBuilder(ApiResumeBudget, withProgress: true);
        var services = builder.Services;
        services.AddOptions<RequestOptions>().Bind(builder.Configuration.GetSection(RequestOptions.SectionName))
            .Validate(o => o.DailyLimit >= 1 && o.MonthlyLimit >= o.DailyLimit, "Requests limits out of range.")
            .Validate(o => o.FreshFor > TimeSpan.Zero && o.StaleAfter >= TimeSpan.FromHours(10), "Requests:StaleAfter must outlive every queue retry (10 h).")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<RequestOptions>>().Value);
        services.AddSingleton<IAmazonSQS>(_ => new AmazonSQSClient());
        services.AddSingleton<ICollectSender>(sp => new SqsCollectSender(sp.GetRequiredService<IAmazonSQS>(), Required(CollectQueueVariable)));
        services.AddSingleton(sp => new AnalysisRequests(sp.GetRequiredKeyedService<IObjectStore>(SiteStore), sp.GetRequiredService<IJobStore>(),
            sp.GetRequiredService<JobProgress>(), sp.GetRequiredService<ICollectSender>(), sp.GetRequiredService<RequestOptions>(),
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<AnalysisRequests>>(), sp.GetRequiredService<SpendCaps>(),
            sp.GetRequiredService<IMetrics>()));
        return builder.Build();
    }

    /// <summary>Weekly catalog import: Steam (with the owner's Web API key) → database and search shards.</summary>
    public static async Task<IHost> BuildImporterAsync()
    {
        var builder = CreateBuilder(WorkerResumeBudget, withProgress: false);
        var services = builder.Services;
        var key = await ReadSecureParameterAsync(Required(SteamKeyVariable)).ConfigureAwait(false);

        // No HttpClient logging: the key is in the query string, and the default handlers log URLs.
        services.AddHttpClient(nameof(SteamAppListClient), http =>
        {
            http.BaseAddress = new Uri("https://api.steampowered.com/");
            http.Timeout = TimeSpan.FromSeconds(60);
        }).RemoveAllLoggers();
        services.AddSingleton<ISteamAppList>(sp => new SteamAppListClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(SteamAppListClient)), key, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ICatalogStore>(sp => new PostgresCatalogStore(sp.GetRequiredService<IDataApi>()));
        services.AddSingleton(sp => new CatalogImportJob(sp.GetRequiredService<ISteamAppList>(), sp.GetRequiredService<ICatalogStore>(),
            sp.GetRequiredKeyedService<IObjectStore>(SiteStore), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<CatalogImportJob>>()));
        return builder.Build();
    }

    /// <summary>
    /// Read once per container from SSM Parameter Store (SecureString, decrypted with the
    /// AWS-managed key). The value is never logged or written anywhere.
    /// </summary>
    private static async Task<string> ReadSecureParameterAsync(string name)
    {
        using var ssm = new AmazonSimpleSystemsManagementClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var parameter = await ssm.GetParameterAsync(new GetParameterRequest { Name = name, WithDecryption = true }, timeout.Token).ConfigureAwait(false);
        return parameter.Parameter.Value;
    }

    /// <summary>
    /// Terminal for the functions: the library's own cases, plus DeepSeek refusing the key or the
    /// account, or never giving a valid answer. DeepSeek being down (network, 429, 5xx) is retried.
    /// </summary>
    public static bool IsTerminal(Exception ex) => StageRunner.IsKnownTerminal(ex) || ex is ThemeWriterException { Transient: false };

    private const string DataStore = "data";
    private const string SiteStore = "site";

    private static HostApplicationBuilder CreateBuilder(TimeSpan resumeBudget, bool withProgress)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false);

        // One JSON object per line: CloudWatch Logs Insights can filter on any field (e.g. RequestId).
        builder.Logging.AddConfiguration(builder.Configuration.GetSection("Logging"));
        builder.Logging.AddJsonConsole(o => o.IncludeScopes = true);

        var services = builder.Services;
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IMetrics>(sp => new EmfMetrics(Console.Out, sp.GetRequiredService<TimeProvider>()));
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
        services.AddOptions<SpendCaps>().Bind(builder.Configuration.GetSection(SpendCaps.SectionName))
            .Validate(o => o.DailyCapUsd > 0 && o.MonthlyCapUsd >= o.DailyCapUsd, "Spend caps out of range.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<SpendCaps>>().Value);
        services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client());
        services.AddKeyedSingleton<IObjectStore>(DataStore, (sp, _) => new S3ObjectStore(sp.GetRequiredService<IAmazonS3>(), Required(DataBucketVariable)));
        services.AddKeyedSingleton<IObjectStore>(SiteStore, (sp, _) => new S3ObjectStore(sp.GetRequiredService<IAmazonS3>(), Required(SiteBucketVariable)));

        // The database, through the Data API (D-043). Created lazily: nothing here calls it, so a
        // cold start never wakes the database by itself.
        services.AddSingleton<IAmazonRDSDataService>(_ => new AmazonRDSDataServiceClient());
        services.AddSingleton<IDataApi>(sp => new RdsDataApi(sp.GetRequiredService<IAmazonRDSDataService>(),
            new DataApiTarget(Required(ClusterArnVariable), Required(SecretArnVariable), Required(DatabaseNameVariable)),
            resumeBudget, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<RdsDataApi>>()));
        services.AddSingleton<IJobStore>(sp => new PostgresJobStore(sp.GetRequiredService<IDataApi>()));
        services.AddSingleton(sp => new JobProgress(sp.GetRequiredService<IJobStore>(), sp.GetRequiredKeyedService<IObjectStore>(SiteStore),
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<JobProgress>>(), sp.GetRequiredService<IMetrics>()));
        services.AddSingleton(sp => new StageRunner(sp.GetRequiredKeyedService<IObjectStore>(DataStore), IsTerminal,
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<StageRunner>>(),
            withProgress ? sp.GetRequiredService<JobProgress>() : null));
        return builder;
    }

    private static string Required(string variable) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Environment variable {variable} is not set.");

    /// <summary>Steam calls retried after a 429 during <paramref name="work"/> (<see cref="SteamMetrics.Throttled"/> is per container, never reset), as one metric line.</summary>
    public static async Task CountSteamThrottlingAsync(Func<long> throttled, IMetrics metrics, string requestId, uint appId, Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(throttled);
        var before = throttled();
        try
        {
            await work().ConfigureAwait(false);
        }
        finally
        {
            metrics.Emit([new(MetricNames.SteamThrottled, throttled() - before, MetricUnit.Count)], requestId, appId);
        }
    }

    /// <summary>Longest wait for closing a job whose retries ran out: inside the 30 s deadline margin, even if the database must resume.</summary>
    public static readonly TimeSpan GiveUpTimeout = TimeSpan.FromSeconds(20);

    public static async Task GiveUpAsync(JobProgress progress, string requestId, uint appId)
    {
        using var bounded = new CancellationTokenSource(GiveUpTimeout);
        await progress.MoveAsync(requestId, appId, JobState.Failed, "Retries exhausted.", bounded.Token).ConfigureAwait(false);
    }
}
