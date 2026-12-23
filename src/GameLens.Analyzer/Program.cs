using System.Globalization;

using Amazon;
using Amazon.BedrockRuntime;

using GameLens.Analysis;
using GameLens.Bedrock;
using GameLens.Core.Games;
using GameLens.DeepSeek;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

// Usage (from the repository root):
//   dotnet run --project src/GameLens.Analyzer -- --app 814380 --dry-run    sample + cost estimate, no calls
//   dotnet run --project src/GameLens.Analyzer -- --app 814380              embeddings (Bedrock) + themes (DeepSeek)
// Options: [--data data]. Needs a full collection (data/{appId}/raw). Writes data/{appId}/analysis/themes.json.
// Credentials: AWS through the profile "gamelens" of a least-privilege IAM user (D-028);
// DeepSeek key through dotnet user-secrets. Neither is ever read from a file in the repository.

var dryRun = args.Contains("--dry-run", StringComparer.Ordinal);
var configArgs = args.Where(a => a != "--dry-run").ToArray();

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = configArgs,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Configuration.AddUserSecrets(typeof(Program).Assembly, optional: true);
builder.Configuration.AddCommandLine(configArgs, new Dictionary<string, string>
{
    ["--app"] = "App",
    ["--data"] = "DataDirectory",
});

builder.Services.AddOptions<AnalyzerOptions>()
    .Bind(builder.Configuration.GetSection(AnalyzerOptions.SectionName))
    .Validate(o => o.Clusters >= o.ThemesPerPolarity && o.ThemesPerPolarity >= 1, "Analyzer:Clusters must be >= ThemesPerPolarity >= 1.")
    .Validate(o => o.MinPerPolarity >= o.Clusters * 10, "Analyzer:MinPerPolarity must be at least 10 reviews per cluster.")
    .Validate(o => o.MaxPerPolarity >= o.MinPerPolarity, "Analyzer:MaxPerPolarity must be >= MinPerPolarity.")
    .Validate(o => o.EmbeddingRequestsPerSecond > 0 && o.EmbeddingConcurrency >= 1, "Analyzer:EmbeddingRequestsPerSecond must be > 0 and EmbeddingConcurrency >= 1.")
    .Validate(o => o.MaxThemeCallsPerRun >= 1, "Analyzer:MaxThemeCallsPerRun must be >= 1.")
    .ValidateOnStart();
builder.Services.AddOptions<DeepSeekOptions>().Bind(builder.Configuration.GetSection(DeepSeekOptions.SectionName))
    .Validate(o => o.MaxAttempts is >= 1 and <= 5, "DeepSeek:MaxAttempts must be between 1 and 5.")
    .Validate(o => o.MaxTokens is > 0 and <= 4000 && o.GroupingMaxTokens is > 0 and <= 4000, "DeepSeek max tokens must be between 1 and 4000.")
    .ValidateOnStart();
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<AnalyzerOptions>>().Value);
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<DeepSeekOptions>>().Value);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient<IThemeWriter, DeepSeekThemeWriter>((sp, http) =>
{
    http.BaseAddress = sp.GetRequiredService<DeepSeekOptions>().BaseAddress;
    http.Timeout = TimeSpan.FromSeconds(90);
});
builder.Services.AddSingleton<IEmbeddingClient>(_ =>
{
    var region = builder.Configuration["Aws:Region"] ?? "us-east-1";
    var profile = builder.Configuration["Aws:Profile"];
    // Lazy: a dry run never touches AWS, so it works before the account exists.
    return new TitanEmbeddingClient(new Lazy<IAmazonBedrockRuntime>(() =>
    {
        if (!string.IsNullOrWhiteSpace(profile) && Environment.GetEnvironmentVariable("AWS_PROFILE") is null)
        {
            AWSConfigs.AWSProfileName = profile;
        }

        // Adaptive retry slows the client down by itself after throttling responses.
        return new AmazonBedrockRuntimeClient(new AmazonBedrockRuntimeConfig
        {
            RegionEndpoint = RegionEndpoint.GetBySystemName(region),
            RetryMode = Amazon.Runtime.RequestRetryMode.Adaptive,
            MaxErrorRetry = 8,
        });
    }));
});
builder.Services.AddSingleton<ThemeAnalyzer>();

using var host = builder.Build();

AnalyzerOptions options;
try
{
    options = host.Services.GetRequiredService<AnalyzerOptions>();
}
catch (OptionsValidationException ex)
{
    await Console.Error.WriteLineAsync(string.Join(Environment.NewLine, ex.Failures));
    return 2;
}

var appId = builder.Configuration["App"];
var dataDirectory = builder.Configuration["DataDirectory"] ?? "data";
var catalog = GameCatalog.Load(Path.Combine(AppContext.BaseDirectory, GameCatalog.FileName));
var game = catalog.FirstOrDefault(g => g.AppId.Value.ToString(CultureInfo.InvariantCulture) == appId);
if (game is null)
{
    await Console.Error.WriteLineAsync($"--app is required. Known: {string.Join(", ", catalog.Select(g => $"{g.AppId} ({g.Name})"))}");
    return 2;
}

var gameDirectory = Path.Combine(dataDirectory, game.AppId.ToString());
var rawDirectory = Path.Combine(gameDirectory, "raw");
if (!Directory.Exists(rawDirectory))
{
    await Console.Error.WriteLineAsync($"No reviews in {rawDirectory}. Run a full collection first: dotnet run --project src/GameLens.Collector -- --app {game.AppId}");
    return 2;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = !cancellation.IsCancellationRequested;
    cancellation.Cancel();
};

ReviewSample sample;
try
{
    sample = ReviewSampler.Draw(AnalysisJson.ReadReviews(rawDirectory), options.Sample);
}
catch (InsufficientReviewsException ex)
{
    await Console.Error.WriteLineAsync($"{game.Name}: {ex.Message}");
    return 1;
}

var analysisDirectory = Path.Combine(gameDirectory, "analysis");
using var cache = new AnalysisCache(analysisDirectory);
var analyzer = host.Services.GetRequiredService<ThemeAnalyzer>();
var attempts = host.Services.GetRequiredService<DeepSeekOptions>().MaxAttempts;
var plan = analyzer.Plan(sample, cache, attempts);

Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"""
    {game.Name}: window {sample.From:yyyy-MM-dd} to {sample.To:yyyy-MM-dd} ({sample.Months} months)
      eligible reviews: {sample.EligiblePositive:N0} positive, {sample.EligibleNegative:N0} negative
      sample:           {sample.Positive.Count:N0} positive, {sample.Negative.Count:N0} negative
      to embed:         {plan.ReviewsToEmbed:N0} reviews, ~{plan.EmbeddingTokens:N0} tokens (rest cached)
      theme calls:      up to {plan.MaxThemeCalls} (cap {options.MaxThemeCallsPerRun} new; each retried up to {attempts}x on a bad answer)
      estimated cost:   ~US$ {plan.EstimatedUsd} (worst case, every call retried; cached results cost nothing)
    """));

if (dryRun)
{
    Console.WriteLine("Dry run: no call made.");
    return 0;
}

try
{
    var result = await analyzer.RunAsync(game.Name, plan, cache, cancellation.Token);

    // Written only after everything succeeded: a failed run keeps the previous themes.json.
    var path = Path.Combine(analysisDirectory, "themes.json");
    await File.WriteAllBytesAsync(path + ".tmp", AnalysisJson.Serialize(result), cancellation.Token);
    File.Move(path + ".tmp", path, overwrite: true);

    foreach (var (label, themes) in new[] { ("Complaints", result.Complaints), ("Praise", result.Praise) })
    {
        Console.WriteLine(label);
        foreach (var theme in themes)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {theme.Share:P0}  {theme.Title}: {theme.Summary}"));
        }
    }

    Console.WriteLine($"Written {path}. Next: dotnet run --project src/GameLens.Publisher");
    return 0;
}
catch (Exception ex) when (ex is CostLimitExceededException or ThemeAnalysisException or ThemeWriterException
    or AmazonBedrockRuntimeException or Amazon.Runtime.AmazonClientException
    or InvalidDataException or System.Text.Json.JsonException or IOException)
{
    await Console.Error.WriteLineAsync($"Failed: {ex.Message}");
    await Console.Error.WriteLineAsync("Nothing written; the previous themes.json (if any) is unchanged. Paid results are cached.");
    return 1;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    await Console.Error.WriteLineAsync("Cancelled. Embeddings done so far are cached.");
    return 130;
}
