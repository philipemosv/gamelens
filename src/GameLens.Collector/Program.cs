using GameLens.Collector;
using GameLens.Core.Games;
using GameLens.Steam;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

// Usage:
//   dotnet run --project src/GameLens.Collector -- --app 814380                 full collection (reviews + series)
//   dotnet run --project src/GameLens.Collector -- --app all --series-only      monthly counts only
// Options: [--out data] [--parallelism 6] [--rate 5]

// "--series-only" is a bare flag; the configuration system expects key/value pairs.
var seriesOnly = args.Contains("--series-only", StringComparer.Ordinal);
var configArgs = args.Where(a => a != "--series-only").ToArray();

// Content root = the executable's folder, so appsettings.json is found even when running from the
// repo root. Relative output paths (--out data) still resolve against the current directory.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = configArgs,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Configuration.AddCommandLine(configArgs, new Dictionary<string, string>
{
    ["--app"] = "Collector:App",
    ["--out"] = "Collector:OutputDirectory",
    ["--parallelism"] = "Collector:MaxParallelism",
    ["--rate"] = "Steam:RequestsPerSecond",
});

builder.Services.AddOptions<CollectorOptions>()
    .Bind(builder.Configuration.GetSection(CollectorOptions.SectionName))
    .PostConfigure(o => o.SeriesOnly |= seriesOnly)
    .Validate(o => !string.IsNullOrWhiteSpace(o.App), "--app is required, e.g. --app 814380 (or --app all with --series-only).")
    .Validate(o => !o.AllGames || o.SeriesOnly, "--app all is only allowed with --series-only.")
    .Validate(o => o.AllGames || uint.TryParse(o.App, out _), "--app must be a Steam app id or 'all'.")
    .Validate(o => o.MaxParallelism is >= 1 and <= 32, "--parallelism must be between 1 and 32.");
builder.Services.AddOptions<SteamOptions>()
    .Bind(builder.Configuration.GetSection(SteamOptions.SectionName))
    .Validate(o => o.RequestsPerSecond is > 0 and <= 50, "--rate must be between 0 and 50 requests per second.")
    .Validate(o => o.Burst >= 1 && o.MaxRetryAttempts >= 0, "Steam:Burst must be >= 1 and MaxRetryAttempts >= 0.");
builder.Services.AddSteamReviewClient();
builder.Services.AddSingleton<CollectionRunner>();
builder.Services.AddSingleton<SeriesRunner>();

using var host = builder.Build();

CollectorOptions settings;
try
{
    settings = host.Services.GetRequiredService<IOptions<CollectorOptions>>().Value;
    _ = host.Services.GetRequiredService<IOptions<SteamOptions>>().Value;
}
catch (OptionsValidationException ex)
{
    await Console.Error.WriteLineAsync(string.Join(Environment.NewLine, ex.Failures));
    return 2;
}

var catalog = GameCatalog.Load(Path.Combine(AppContext.BaseDirectory, GameCatalog.FileName));
var games = settings.AllGames
    ? catalog
    : catalog.Where(g => g.AppId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) == settings.App).ToList();
if (games.Count == 0)
{
    await Console.Error.WriteLineAsync(
        $"Unknown --app {settings.App}. Known: {string.Join(", ", catalog.Select(g => $"{g.AppId} ({g.Name})"))}");
    return 2;
}

// First Ctrl+C stops gracefully: running months are discarded (their .tmp files are deleted) and
// the next run picks them up again. A second Ctrl+C exits immediately.
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    if (cancellation.IsCancellationRequested)
    {
        return;
    }

    e.Cancel = true;
    cancellation.Cancel();
    Console.Error.WriteLine("Stopping... press Ctrl+C again to exit immediately.");
};

try
{
    if (settings.SeriesOnly)
    {
        var series = await host.Services.GetRequiredService<SeriesRunner>().RunAsync(games, cancellation.Token);
        return series.Failed == 0 ? 0 : 1;
    }

    var report = await host.Services.GetRequiredService<CollectionRunner>().RunAsync(games[0], cancellation.Token);
    return report.Failed == 0 ? 0 : 1;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    await Console.Error.WriteLineAsync("Cancelled. Run again to resume.");
    return 130;
}
