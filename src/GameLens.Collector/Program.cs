using GameLens.Collector;
using GameLens.Steam;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

// Usage: dotnet run --project src/GameLens.Collector -- --app 814380 [--out data] [--parallelism 6] [--rate 5]
// Content root = the executable's folder, so appsettings.json is found even when running from the
// repo root. Relative output paths (--out data) still resolve against the current directory.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Configuration.AddCommandLine(args, new Dictionary<string, string>
{
    ["--app"] = "Collector:AppId",
    ["--out"] = "Collector:OutputDirectory",
    ["--parallelism"] = "Collector:MaxParallelism",
    ["--rate"] = "Steam:RequestsPerSecond",
});

builder.Services.AddOptions<CollectorOptions>()
    .Bind(builder.Configuration.GetSection(CollectorOptions.SectionName))
    .Validate(o => o.AppId > 0, "--app is required, e.g. --app 814380.")
    .Validate(o => o.MaxParallelism is >= 1 and <= 32, "--parallelism must be between 1 and 32.");
builder.Services.AddOptions<SteamOptions>()
    .Bind(builder.Configuration.GetSection(SteamOptions.SectionName))
    .Validate(o => o.RequestsPerSecond is > 0 and <= 50, "--rate must be between 0 and 50 requests per second.")
    .Validate(o => o.Burst >= 1 && o.MaxRetryAttempts >= 0, "Steam:Burst must be >= 1 and MaxRetryAttempts >= 0.");
builder.Services.AddSteamReviewClient();
builder.Services.AddSingleton<CollectionRunner>();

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

var games = GameCatalog.Load(Path.Combine(AppContext.BaseDirectory, "games.json"));
var game = games.FirstOrDefault(g => g.AppId.Value == settings.AppId);
if (game is null)
{
    await Console.Error.WriteLineAsync(
        $"Unknown --app {settings.AppId}. Known: {string.Join(", ", games.Select(g => $"{g.AppId} ({g.Name})"))}");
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
    var report = await host.Services.GetRequiredService<CollectionRunner>().RunAsync(game, cancellation.Token);
    return report.Failed == 0 ? 0 : 1;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    await Console.Error.WriteLineAsync("Cancelled. Run again to resume.");
    return 130;
}
