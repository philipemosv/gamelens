namespace GameLens.Collector;

public sealed class CollectorOptions
{
    public const string SectionName = "Collector";

    /// <summary>Steam app id of the game to collect (must be in games.json).</summary>
    public uint AppId { get; set; }

    public string OutputDirectory { get; set; } = "data";

    /// <summary>How many months are collected at the same time (the "assistants").</summary>
    public int MaxParallelism { get; set; } = 6;
}
