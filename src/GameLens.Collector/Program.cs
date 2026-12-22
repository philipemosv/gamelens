using GameLens.Collector;
using GameLens.Steam;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

// Usage: dotnet run --project src/GameLens.Collector -- --app 814380 [--out data] [--parallelism 6] [--rate 5]
var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddCommandLine(args, new Dictionary<string, string>
{
    ["--app"] = "Collector:AppId",
    ["--out"] = "Collector:OutputDirectory",
    ["--parallelism"] = "Collector:MaxParallelism",
    ["--rate"] = "Steam:RequestsPerSecond",
});

builder.Services.Configure<CollectorOptions>(builder.Configuration.GetSection(CollectorOptions.SectionName));
builder.Services.Configure<SteamOptions>(builder.Configuration.GetSection(SteamOptions.SectionName));
builder.Services.AddSteamReviewClient();
builder.Services.AddSingleton<CollectionRunner>();

using var host = builder.Build();

var settings = host.Services.GetRequiredService<IOptions<CollectorOptions>>().Value;
var games = GameCatalog.Load(Path.Combine(AppContext.BaseDirectory, "games.json"));
var game = games.FirstOrDefault(g => g.AppId.Value == settings.AppId);
if (game is null)
{
    await Console.Error.WriteLineAsync(
        $"Unknown --app {settings.AppId}. Known: {string.Join(", ", games.Select(g => $"{g.AppId} ({g.Name})"))}");
    return 2;
}

// Ctrl+C stops gracefully: running months are discarded (their .tmp files are deleted) and the
// next run picks them up again.
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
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
