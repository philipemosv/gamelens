using System.Globalization;

using GameLens.Core.Games;
using GameLens.Publishing;

// Publishes the public data contract from collected data. Offline: files in, files out.
// Usage: dotnet run --project src/GameLens.Publisher -- [--data data] [--out web/public/data] [--allow-dropping-themes]
var dataDirectory = Option("--data", "data");
var outputDirectory = Option("--out", Path.Combine("web", "public", "data"));

var games = GameCatalog.Load(Path.Combine(AppContext.BaseDirectory, GameCatalog.FileName));

PublishResult result;
try
{
    result = PublishRun.Publish(games, dataDirectory, outputDirectory, args.Contains("--allow-dropping-themes", StringComparer.Ordinal));
}
catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine($"Invalid data, nothing published: {ex.Message}");
    return 1;
}

if (result.WouldLoseThemes is { Count: > 0 } losing)
{
    Console.Error.WriteLine(
        $"No analysis/themes.json under {dataDirectory} for {string.Join(", ", losing)}, whose published report has themes. "
        + "Nothing published. Run the Analyzer, or pass --allow-dropping-themes to publish them as partial reports.");
    return 1;
}

if (!result.Published)
{
    Console.Error.WriteLine(
        $"No monthly.json under {dataDirectory} for: {string.Join(", ", result.Missing)}. Nothing published (run the collector first).");
    return 1;
}

foreach (var report in result.Reports)
{
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{report.Name}: {report.Totals.Reviews:N0} reviews, {report.Totals.PositivePercent}% positive"));
}

Console.WriteLine(
    $"Done: {result.Reports.Count} reports ({result.Changed} changed), index {(result.IndexChanged ? "changed" : "unchanged")} → {outputDirectory}");
return 0;

string Option(string name, string fallback)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
}
