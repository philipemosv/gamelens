namespace GameLens.Pipeline;

public sealed class PipelineOptions
{
    public const string SectionName = "Pipeline";

    /// <summary>
    /// Share of reviews expected to pass the text filters, used to size the window before any text
    /// is read. Conservative: Sekiro measured 34% of positive and 64% of negative reviews.
    /// </summary>
    public double PriorEligibleRate { get; set; } = 0.25;

    /// <summary>Downloads this much more than needed, for duplicates and rounding.</summary>
    public double OverCollect { get; set; } = 1.1;

    /// <summary>
    /// Hard cap on Steam requests for one game (series + sample + top-up), checked before each
    /// phase. Expected: 200 to 400. Must fit the collector's timeout at the configured rate with
    /// room for retries (600 at 2.5/s = 4 minutes of a 10-minute function).
    /// </summary>
    public int MaxSteamCallsPerRequest { get; set; } = 600;

    /// <summary>Steam requests in flight per function instance; the rate limit is set in Steam:RequestsPerSecond.</summary>
    public int SteamParallelism { get; set; } = 2;

    /// <summary>Hard cap on the worst-case estimate of one analysis, checked before the first paid call.</summary>
    public decimal MaxUsdPerRun { get; set; } = 1.00m;

    /// <summary>Lower bound when searching a new game's first review (Steam reviews started in late 2013).</summary>
    public DateOnly EarliestReviewDate { get; set; } = new(2013, 1, 1);

    /// <summary>Attempts at the conditional write of games.json when another analysis wrote it first.</summary>
    public int IndexWriteAttempts { get; set; } = 5;
}
