namespace GameLens.Steam;

/// <summary>Thread-safe counters for one run, reported at the end.</summary>
public sealed class SteamMetrics
{
    private long _pages;
    private long _retries;
    private long _throttled;

    public long Pages => Interlocked.Read(ref _pages);
    public long Retries => Interlocked.Read(ref _retries);

    /// <summary>Retries caused by HTTP 429 (Steam asking us to slow down).</summary>
    public long Throttled => Interlocked.Read(ref _throttled);

    internal void PageReceived() => Interlocked.Increment(ref _pages);

    internal void RetryScheduled(bool causedByThrottling)
    {
        Interlocked.Increment(ref _retries);
        if (causedByThrottling)
        {
            Interlocked.Increment(ref _throttled);
        }
    }
}
