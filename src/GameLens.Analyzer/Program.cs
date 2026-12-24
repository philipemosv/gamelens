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
//   dotnet run --project src/GameLens.Analyzer -- --app 814380 --evaluate [--dry-run]  judge the published themes → docs/eval/{appId}.md
//   dotnet run --project src/GameLens.Analyzer -- --make-fixture --app 570 --name "Dota 2" --raw dir --out data/fixtures/570 [--cache dir] [--dry-run]   freeze a sample + vectors (D-052)
//   dotnet run --project src/GameLens.Analyzer -- --eval-ci --app 570 --fixture dir --thresholds eval/thresholds.json --out dir                          CI evaluation (D-052)
// Options: [--data data] [--eval-out docs/eval]. Needs a full collection (data/{appId}/raw). Writes data/{appId}/analysis/themes.json.
// Credentials: AWS through the profile "gamelens" of a least-privilege IAM user (D-028);
// DeepSeek key through dotnet user-secrets. Neither is ever read from a file in the repository.

var dryRun = args.Contains("--dry-run", StringComparer.Ordinal);
var evaluate = args.Contains("--evaluate", StringComparer.Ordinal);
var makeFixture = args.Contains("--make-fixture", StringComparer.Ordinal);
var evalCi = args.Contains("--eval-ci", StringComparer.Ordinal);
var configArgs = args.Where(a => a is not "--dry-run" and not "--evaluate" and not "--make-fixture" and not "--eval-ci").ToArray();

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
    ["--eval-out"] = "EvalDirectory",
    ["--name"] = "FixtureName",
    ["--raw"] = "RawDirectory",
    ["--cache"] = "CacheDirectory",
    ["--fixture"] = "FixtureDirectory",
    ["--thresholds"] = "ThresholdsPath",
    ["--out"] = "OutDirectory",
});

builder.Services.AddOptions<AnalyzerOptions>()
    .Bind(builder.Configuration.GetSection(AnalyzerOptions.SectionName))
    .Validate(o => o.Clusters >= o.ThemesPerPolarity && o.ThemesPerPolarity >= 1, "Analyzer:Clusters must be >= ThemesPerPolarity >= 1.")
    .Validate(o => o.MinPerPolarity >= o.Clusters * 10, "Analyzer:MinPerPolarity must be at least 10 reviews per cluster.")
    .Validate(o => o.MaxPerPolarity >= o.MinPerPolarity, "Analyzer:MaxPerPolarity must be >= MinPerPolarity.")
    .Validate(o => o.EmbeddingRequestsPerSecond > 0 && o.EmbeddingConcurrency >= 1, "Analyzer:EmbeddingRequestsPerSecond must be > 0 and EmbeddingConcurrency >= 1.")
    .Validate(o => o.MaxThemeCallsPerRun >= 1 && o.MaxClassifierCallsPerRun >= 1, "Analyzer call caps must be >= 1.")
    .Validate(o => o.CandidatesPerPolarity >= o.ThemesPerPolarity && o.ClassifiedPerPolarity >= 50 && o.ClassifierReviewsPerCall is >= 1 and <= 50 && o.MinClassifiedReviews >= 1,
        "Analyzer classification options out of range.")
    .ValidateOnStart();
builder.Services.AddOptions<DeepSeekOptions>().Bind(builder.Configuration.GetSection(DeepSeekOptions.SectionName))
    .Validate(o => o.MaxAttempts is >= 1 and <= 5, "DeepSeek:MaxAttempts must be between 1 and 5.")
    .Validate(o => o.MaxTokens is > 0 and <= 4000 && o.GroupingMaxTokens is > 0 and <= 4000, "DeepSeek max tokens must be between 1 and 4000.")
    .ValidateOnStart();
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<AnalyzerOptions>>().Value);
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<DeepSeekOptions>>().Value);
builder.Services.AddSingleton(TimeProvider.System);

// Measures DeepSeek spend from each answer's usage (D-048); the CI evaluation stops at its cap (D-052).
builder.Services.AddSingleton(new SpendMeter(new SpendPrices()));
builder.Services.AddHttpClient<IThemeWriter, DeepSeekThemeWriter>((sp, http) =>
{
    http.BaseAddress = sp.GetRequiredService<DeepSeekOptions>().BaseAddress;
    http.Timeout = TimeSpan.FromSeconds(90);
});
builder.Services.AddSingleton<IEmbeddingClient>(_ =>
{
    var region = builder.Configuration["Aws:Region"] ?? "us-east-1";
    var profile = builder.Configuration["Aws:Profile"];
    var provider = builder.Configuration["Embeddings:Provider"] ?? "Cohere";
    // Lazy: a dry run never touches AWS, so it works before the account exists.
    var runtime = new Lazy<IAmazonBedrockRuntime>(() =>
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
    });
    return provider switch
    {
        "Cohere" => (IEmbeddingClient)new CohereEmbeddingClient(runtime),
        "Titan" => new TitanEmbeddingClient(runtime),
        _ => throw new OptionsValidationException("Embeddings", typeof(IEmbeddingClient), [$"Embeddings:Provider must be Cohere or Titan, not '{provider}'."]),
    };
});
builder.Services.AddHttpClient<IThemeClassifier, DeepSeekThemeClassifier>((sp, http) =>
{
    http.BaseAddress = sp.GetRequiredService<DeepSeekOptions>().BaseAddress;
    http.Timeout = TimeSpan.FromSeconds(120);
});
builder.Services.AddSingleton<ThemeAnalyzer>();
builder.Services.AddOptions<EvalOptions>().Bind(builder.Configuration.GetSection(EvalOptions.SectionName))
    .Validate(o => o.ReviewsPerPolarity >= 10 && o.ReviewsPerCall is >= 1 and <= 50 && o.MaxCallsPerRun >= 1, "Evaluation options out of range.")
    .ValidateOnStart();
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<EvalOptions>>().Value);
builder.Services.AddHttpClient<IThemeJudge, DeepSeekThemeJudge>((sp, http) =>
{
    http.BaseAddress = sp.GetRequiredService<DeepSeekOptions>().BaseAddress;
    http.Timeout = TimeSpan.FromSeconds(300);   // thinking takes longer
});
builder.Services.AddSingleton<ThemeEvaluator>();

using var host = builder.Build();

AnalyzerOptions options;
try
{
    options = host.Services.GetRequiredService<AnalyzerOptions>();
    _ = host.Services.GetRequiredService<EvalOptions>();
    _ = host.Services.GetRequiredService<IEmbeddingClient>();   // validates Embeddings:Provider
}
catch (OptionsValidationException ex)
{
    await Console.Error.WriteLineAsync(string.Join(Environment.NewLine, ex.Failures));
    return 2;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = !cancellation.IsCancellationRequested;
    cancellation.Cancel();
};

var appId = builder.Configuration["App"];
var dataDirectory = builder.Configuration["DataDirectory"] ?? "data";

// The fixture modes come before the catalog checks: Dota 2 is not in games.json, and CI has no collection.
if (evalCi)
{
    if (!uint.TryParse(appId, CultureInfo.InvariantCulture, out var evalApp) || builder.Configuration["FixtureDirectory"] is not { } fixture
        || builder.Configuration["ThresholdsPath"] is not { } thresholds || builder.Configuration["OutDirectory"] is not { } evalOut)
    {
        await Console.Error.WriteLineAsync("--eval-ci needs --app, --fixture, --thresholds and --out.");
        return 2;
    }

    try
    {
        return await GameLens.Analyzer.EvalCommands.EvaluateFixtureAsync(host.Services, evalApp, fixture, thresholds, evalOut, cancellation.Token);
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
    {
        await Console.Error.WriteLineAsync("Cancelled.");
        return 130;
    }
}

if (makeFixture)
{
    if (!uint.TryParse(appId, CultureInfo.InvariantCulture, out var fixtureApp) || builder.Configuration["OutDirectory"] is not { } fixtureOut)
    {
        await Console.Error.WriteLineAsync("--make-fixture needs --app and --out (and --name and --raw for a game outside games.json).");
        return 2;
    }

    var known = GameCatalog.Load(Path.Combine(AppContext.BaseDirectory, GameCatalog.FileName)).FirstOrDefault(g => g.AppId.Value == fixtureApp);
    var fixtureName = builder.Configuration["FixtureName"] ?? known?.Name;
    var raw = builder.Configuration["RawDirectory"] ?? Path.Combine(dataDirectory, appId!, "raw");
    var cacheFrom = builder.Configuration["CacheDirectory"] ?? Path.Combine(dataDirectory, appId!, "analysis");
    if (fixtureName is null || !Directory.Exists(raw))
    {
        await Console.Error.WriteLineAsync($"--make-fixture needs --name for a game outside games.json, and reviews in {raw}.");
        return 2;
    }

    try
    {
        return await GameLens.Analyzer.EvalCommands.MakeFixtureAsync(host.Services, fixtureApp, fixtureName, raw, cacheFrom, fixtureOut, dryRun, cancellation.Token);
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
    {
        await Console.Error.WriteLineAsync("Cancelled. Embeddings done so far are cached.");
        return 130;
    }
}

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
var themesPath = Path.Combine(analysisDirectory, "themes.json");
var assignmentsPath = Path.Combine(analysisDirectory, "assignments.json");

if (evaluate)
{
    return await EvaluateAsync();
}

var analyzer = host.Services.GetRequiredService<ThemeAnalyzer>();
var attempts = host.Services.GetRequiredService<DeepSeekOptions>().MaxAttempts;
var plan = analyzer.Plan(sample, cache, attempts);

Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"""
    {game.Name}: window {sample.From:yyyy-MM-dd} to {sample.To:yyyy-MM-dd} ({sample.Months} months)
      eligible reviews: {sample.EligiblePositive:N0} positive, {sample.EligibleNegative:N0} negative
      sample:           {sample.Positive.Count:N0} positive, {sample.Negative.Count:N0} negative
      to embed:         {plan.ReviewsToEmbed:N0} reviews, ~{plan.EmbeddingTokens:N0} tokens (rest cached)
      LLM calls:        up to {plan.MaxThemeCalls} naming and grouping (cap {options.MaxThemeCallsPerRun} new), up to {plan.MaxClassifierCalls} classifying (cap {options.MaxClassifierCallsPerRun} new); each retried up to {attempts}x on a bad answer
      estimated cost:   ~US$ {plan.EstimatedUsd} (worst case: every call retried; cached results cost nothing)
    """));

if (dryRun)
{
    Console.WriteLine("Dry run: no call made.");
    return 0;
}

try
{
    var (result, assignments, themeOrder) = await analyzer.RunAsync(game.Name, plan, cache, cancellation.Token);

    // Written only after everything succeeded: a failed run keeps the previous files.
    var path = themesPath;
    var themesBytes = AnalysisJson.Serialize(result);
    await File.WriteAllBytesAsync(path + ".tmp", themesBytes, cancellation.Token);
    await File.WriteAllBytesAsync(assignmentsPath + ".tmp",
        AnalysisJson.Serialize(new AssignmentsFile(AnalysisJson.Sha256(themesBytes), assignments, themeOrder)), cancellation.Token);
    File.Move(path + ".tmp", path, overwrite: true);
    File.Move(assignmentsPath + ".tmp", assignmentsPath, overwrite: true);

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

async Task<int> EvaluateAsync()
{
    var evalOptions = host.Services.GetRequiredService<EvalOptions>();
    var evaluator = host.Services.GetRequiredService<ThemeEvaluator>();
    try
    {
        var assignmentsFile = AnalysisJson.ReadAssignments(assignmentsPath);
        if (!File.Exists(themesPath) || assignmentsFile is null)
        {
            await Console.Error.WriteLineAsync($"No themes.json or assignments.json in {analysisDirectory}. Run the analysis first.");
            return 2;
        }

        var themesBytes = await File.ReadAllBytesAsync(themesPath, cancellation.Token);
        if (!EvalInputs.Matches(themesBytes, assignmentsFile))
        {
            await Console.Error.WriteLineAsync("assignments.json belongs to another themes.json (theme ids change between runs). Run the analysis again.");
            return 2;
        }

        var analysis = System.Text.Json.JsonSerializer.Deserialize(themesBytes, AnalysisJsonPublic.AnalysisResult)
            ?? throw new InvalidDataException($"{themesPath} is empty.");
        var calls = evaluator.PlannedCalls;
        var usd = evalOptions.EstimateUsd(deepSeekAttempts(), options.ThemeInputPricePerMillionTokens, options.ThemeOutputPricePerMillionTokens);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"""
            {game.Name}: evaluating {analysis.Complaints.Count} complaints and {analysis.Praise.Count} praise themes
              sample:         up to {evalOptions.ReviewsPerPolarity} reviews per polarity, {evalOptions.ReviewsPerCall} per judge call
              judge calls:    up to {calls} (cap {evalOptions.MaxCallsPerRun} new; cached answers are free)
              estimated cost: ~US$ {usd} (worst case: every call retried, skipped reviews asked again)
            """));
        if (dryRun)
        {
            Console.WriteLine("Dry run: no call made.");
            return 0;
        }

        var result = await evaluator.RunAsync(game.Name, analysis, sample, assignmentsFile.Assignments, assignmentsFile.ThemeOrder, cache,
            DateOnly.FromDateTime(DateTime.UtcNow), cancellation.Token);
        var outDirectory = builder.Configuration["EvalDirectory"] ?? Path.Combine("docs", "eval");
        Directory.CreateDirectory(outDirectory);
        var outPath = Path.Combine(outDirectory, $"{game.AppId}.md");
        await File.WriteAllTextAsync(outPath, EvalReport.ToMarkdown(result), cancellation.Token);
        foreach (var p in result.Polarities)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  {p.Polarity}: agreement {p.Metrics.Agreement:P0}, lenient {p.Metrics.LenientAgreement:P0}, kappa {p.Metrics.Kappa:F2}, missed topics {p.Missed.Count}"));
        }

        Console.WriteLine($"Written {outPath}.");
        return 0;
    }
    catch (Exception ex) when (ex is CostLimitExceededException or ThemeAnalysisException or ThemeWriterException
        or InvalidDataException or System.Text.Json.JsonException or IOException)
    {
        await Console.Error.WriteLineAsync($"Evaluation failed: {ex.Message} Judge answers so far are cached.");
        return 1;
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
    {
        await Console.Error.WriteLineAsync("Cancelled. Judge answers so far are cached.");
        return 130;
    }

    int deepSeekAttempts() => host.Services.GetRequiredService<DeepSeekOptions>().MaxAttempts;
}
