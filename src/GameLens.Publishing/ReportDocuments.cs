using System.Text.Json.Serialization;

namespace GameLens.Publishing;

// The public data contract read by the web app (web/public/data). Rules:
// - Adding a field keeps SchemaVersion; removing or renaming one bumps it.
// - Everything here is an aggregate: no review text, no author data.

/// <summary>One game's report: reports/{appId}.json.</summary>
/// <param name="AsOf">Data cutoff (when the series was collected), never the publish time.</param>
/// <param name="Analysis">Null until themes are computed (stage 3): the report is partial.</param>
public sealed record ReportDocument(
    int SchemaVersion,
    uint AppId,
    string Name,
    DateTimeOffset AsOf,
    string Language,
    DateOnly ReviewsSince,
    DateOnly ReleaseDate,
    ReportTotals Totals,
    ThemeAnalysis? Analysis,
    IReadOnlyList<Theme> Complaints,
    IReadOnlyList<Theme> Praise,
    IReadOnlyList<MonthPoint> Monthly);

/// <param name="PositivePercent">0 to 100, one decimal, rounded half away from zero.</param>
public sealed record ReportTotals(int Reviews, int Positive, int Negative, double PositivePercent);

/// <summary>Which reviews the themes were extracted from (a sample, not the totals).</summary>
public sealed record ThemeAnalysis(int ReviewsAnalyzed, DateOnly From, DateOnly To);

/// <param name="Id">Slug of the title, unique within the report. Not stable across runs: themes are rediscovered each time (PROJECT.md §9, item 0).</param>
/// <param name="Share">
/// 0..1: fraction of the analysed reviews of this polarity whose <b>main</b> topic is this theme (one
/// cluster per review). Generic clusters stay in the denominator, so shares sum to less than 1.
/// </param>
public sealed record Theme(string Id, string Title, string Summary, double Share);

/// <param name="Partial">True only for the current, still-growing month; omitted otherwise.</param>
public sealed record MonthPoint(
    string Month,
    int Positive,
    int Negative,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Partial = null);

/// <summary>The search index: games.json.</summary>
public sealed record GameIndexDocument(int SchemaVersion, IReadOnlyList<GameIndexEntry> Games);

/// <param name="ReportPath">Relative to the data root. Lets stage 4 switch to hashed file names.</param>
public sealed record GameIndexEntry(uint AppId, string Name, int TotalReviews, double PositivePercent, string ReportPath);
