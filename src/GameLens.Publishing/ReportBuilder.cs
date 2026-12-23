using GameLens.Core.Analysis;
using GameLens.Core.Games;
using GameLens.Core.Reviews;

namespace GameLens.Publishing;

/// <summary>Turns collected data into the public contract. Pure: same input, same output.</summary>
public static class ReportBuilder
{
    public const int SchemaVersion = 1;
    public const string Language = "english";

    /// <param name="analysis">Themes from the analyzer, or null: the report is then partial.</param>
    public static ReportDocument Build(Game game, MonthlySeries series, AnalysisResult? analysis = null)
    {
        EnsureContiguous(game, series.Months);
        var positive = series.Months.Sum(m => m.Positive);
        var negative = series.Months.Sum(m => m.Negative);

        return new ReportDocument(
            SchemaVersion,
            game.AppId.Value,
            game.Name,
            AsOf: TruncateToSeconds(series.AsOf),
            Language,
            game.ReviewsSince,
            game.ReleaseDate,
            new ReportTotals(positive + negative, positive, negative, Percent(positive, positive + negative)),
            Analysis: analysis is null ? null : new ThemeAnalysis(analysis.ReviewsAnalyzed, analysis.From, analysis.To),
            Complaints: ToThemes(analysis?.Complaints),
            Praise: ToThemes(analysis?.Praise),
            Monthly: [.. series.Months.Select(m => new MonthPoint(m.Month, m.Positive, m.Negative, m.Partial ? true : null))]);
    }

    public static GameIndexDocument BuildIndex(IEnumerable<ReportDocument> reports) => Sorted(reports.Select(IndexEntry));

    /// <summary>The index with this report's entry added or replaced; other games are kept as they are.</summary>
    public static GameIndexDocument MergeIndex(GameIndexDocument? current, ReportDocument report) =>
        Sorted((current?.Games ?? []).Where(e => e.AppId != report.AppId).Append(IndexEntry(report)));

    private static GameIndexEntry IndexEntry(ReportDocument r) =>
        new(r.AppId, r.Name, r.Totals.Reviews, r.Totals.PositivePercent, ReportPath(r.AppId));

    private static GameIndexDocument Sorted(IEnumerable<GameIndexEntry> entries) =>
        new(SchemaVersion, [.. entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.AppId)]);

    public static string ReportPath(uint appId) => $"reports/{appId}.json";

    private static List<Theme> ToThemes(IReadOnlyList<AnalysedTheme>? themes) =>
        themes is null ? [] : [.. themes.Select(t => new Theme(t.Id, t.Title, t.Summary, t.Share))];

    /// <summary>
    /// The chart places months by position: a missing month would silently join its neighbours
    /// and lower the totals. Only the last month may be partial.
    /// </summary>
    private static void EnsureContiguous(Game game, IReadOnlyList<MonthlyScore> months)
    {
        for (var i = 0; i < months.Count; i++)
        {
            var month = DateOnly.ParseExact(months[i].Month + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (i > 0)
            {
                var previous = DateOnly.ParseExact(months[i - 1].Month + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                if (month != previous.AddMonths(1))
                {
                    throw new InvalidDataException($"{game.Name}: monthly series jumps from {months[i - 1].Month} to {months[i].Month}.");
                }
            }

            if (months[i].Partial && i != months.Count - 1)
            {
                throw new InvalidDataException($"{game.Name}: only the last month may be partial, but {months[i].Month} is.");
            }
        }
    }

    internal static double Percent(int part, int total) =>
        total == 0 ? 0 : Math.Round(100.0 * part / total, 1, MidpointRounding.AwayFromZero);

    private static DateTimeOffset TruncateToSeconds(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
    }
}
