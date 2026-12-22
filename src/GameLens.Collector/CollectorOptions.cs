namespace GameLens.Collector;

public sealed class CollectorOptions
{
    public const string SectionName = "Collector";

    /// <summary>Steam app id (must be in games.json), or "all" with --series-only.</summary>
    public string App { get; set; } = string.Empty;

    /// <summary>Only read monthly counts (one request per month), no review text.</summary>
    public bool SeriesOnly { get; set; }

    public string OutputDirectory { get; set; } = "data";

    /// <summary>How many months are collected at the same time (the "assistants").</summary>
    public int MaxParallelism { get; set; } = 6;

    public bool AllGames => string.Equals(App, "all", StringComparison.OrdinalIgnoreCase);
}
