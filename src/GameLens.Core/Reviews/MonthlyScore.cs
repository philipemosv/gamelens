namespace GameLens.Core.Reviews;

/// <summary>One point of the "positive reviews over time" chart.</summary>
/// <param name="Partial">True for the current month: it is still receiving reviews.</param>
public sealed record MonthlyScore(string Month, int Positive, int Negative, bool Partial = false);

/// <summary>
/// The monthly series of one game, as written by the collector to data/{appId}/monthly.json.
/// </summary>
/// <param name="AsOf">
/// When the series was last collected (the run's fixed "now"). It is the data cutoff, so
/// consumers never have to guess it from their own clock.
/// </param>
public sealed record MonthlySeries(DateTimeOffset AsOf, IReadOnlyList<MonthlyScore> Months);
