using GameLens.Core.Games;
using GameLens.Publishing;

// Publishes the public data contract from collected data. Offline: files in, files out.
// Usage: dotnet run --project src/GameLens.Publisher -- [--data data] [--out web/public/data]
var dataDirectory = Option("--data", "data");
var outputDirectory = Option("--out", Path.Combine("web", "public", "data"));

var games = GameCatalog.Load(Path.Combine(AppContext.BaseDirectory, GameCatalog.FileName));
var reports = new List<ReportDocument>();
var changed = 0;

foreach (var game in games)
{
    var seriesPath = Path.Combine(dataDirectory, game.AppId.ToString(), "monthly.json");
    if (!File.Exists(seriesPath))
    {
        Console.WriteLine($"{game.Name}: no {seriesPath}, skipped (run the collector first)");
        continue;
    }

    using var stream = File.OpenRead(seriesPath);
    var report = ReportBuilder.Build(game, ContractJson.ReadSeries(stream));
    reports.Add(report);

    var written = PublishedFiles.WriteIfChanged(
        Path.Combine(outputDirectory, ReportBuilder.ReportPath(report.AppId)), ContractJson.Serialize(report));
    changed += written ? 1 : 0;
    Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{game.Name}: {report.Totals.Reviews:N0} reviews, {report.Totals.PositivePercent}% positive{(written ? "" : " (unchanged)")}"));
}

var indexChanged = PublishedFiles.WriteIfChanged(
    Path.Combine(outputDirectory, "games.json"), ContractJson.Serialize(ReportBuilder.BuildIndex(reports)));
Console.WriteLine($"Done: {reports.Count} reports ({changed} changed), index {(indexChanged ? "changed" : "unchanged")} → {outputDirectory}");
return 0;

string Option(string name, string fallback)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
}
