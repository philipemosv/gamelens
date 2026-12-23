using System.Globalization;

using GameLens.Core.Games;

namespace GameLens.Publishing;

public sealed record PublishResult(
    IReadOnlyList<ReportDocument> Reports,
    IReadOnlyList<string> Missing,
    int Changed,
    bool IndexChanged,
    IReadOnlyList<string>? WouldLoseThemes = null)
{
    public bool Published => Missing.Count == 0 && (WouldLoseThemes is null || WouldLoseThemes.Count == 0);
}

/// <summary>Reads each game's monthly.json and writes the reports and the index.</summary>
public static class PublishRun
{
    /// <summary>
    /// All or nothing: if any catalog game has no series (wrong --data, a machine with only part of
    /// the data), nothing is written. Otherwise the published index would silently lose games.
    /// </summary>
    /// <param name="allowDroppingThemes">
    /// Without it, a game whose published report has themes but whose analysis/themes.json is missing
    /// (another machine, a deleted folder) stops the run instead of going back to a partial report.
    /// </param>
    public static PublishResult Publish(IReadOnlyList<Game> games, string dataDirectory, string outputDirectory, bool allowDroppingThemes = false)
    {
        var missing = games
            .Where(g => !File.Exists(SeriesPath(dataDirectory, g)))
            .Select(g => g.Name)
            .ToList();
        if (missing.Count > 0)
        {
            return new PublishResult([], missing, 0, false);
        }

        var reports = new List<ReportDocument>();
        foreach (var game in games)
        {
            using var stream = File.OpenRead(SeriesPath(dataDirectory, game));
            reports.Add(ReportBuilder.Build(game, ContractJson.ReadSeries(stream), ReadAnalysis(dataDirectory, game)));
        }

        var losing = allowDroppingThemes
            ? []
            : reports.Where(r => r.Analysis is null && PublishedHasThemes(Path.Combine(outputDirectory, ReportBuilder.ReportPath(r.AppId))))
                .Select(r => r.Name)
                .ToList();
        if (losing.Count > 0)
        {
            return new PublishResult([], [], 0, false, losing);
        }

        // Write only after every report built: an invalid series stops the run before any file changes.
        var changed = reports.Count(r =>
            PublishedFiles.WriteIfChanged(Path.Combine(outputDirectory, ReportBuilder.ReportPath(r.AppId)), ContractJson.Serialize(r)));
        var indexChanged = PublishedFiles.WriteIfChanged(
            Path.Combine(outputDirectory, "games.json"), ContractJson.Serialize(ReportBuilder.BuildIndex(reports)));
        return new PublishResult(reports, [], changed, indexChanged);
    }

    /// <summary>Themes are optional: a game without analysis is published as a partial report.</summary>
    private static Core.Analysis.AnalysisResult? ReadAnalysis(string dataDirectory, Game game)
    {
        var path = Path.Combine(dataDirectory, game.AppId.Value.ToString(CultureInfo.InvariantCulture), "analysis", "themes.json");
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = File.OpenRead(path);
        return ContractJson.ReadAnalysis(stream);
    }

    private static bool PublishedHasThemes(string reportPath)
    {
        if (!File.Exists(reportPath))
        {
            return false;
        }

        using var stream = File.OpenRead(reportPath);
        return ContractJson.ReadReport(stream).Analysis is not null;
    }

    private static string SeriesPath(string dataDirectory, Game game) =>
        Path.Combine(dataDirectory, game.AppId.Value.ToString(CultureInfo.InvariantCulture), "monthly.json");
}
