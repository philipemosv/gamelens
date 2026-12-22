using System.Threading.RateLimiting;

namespace GameLens.Steam;

/// <summary>
/// The single token bucket shared by every request to Steam, across all workers and retries.
/// </summary>
/// <remarks>
/// Refill uses the limiter's own timer (AutoReplenishment). Manual replenishment would not make
/// it testable with a fake clock: TryReplenish adds tokens based on real elapsed time.
/// </remarks>
public sealed class SteamRateLimiter : IDisposable
{
    private readonly TokenBucketRateLimiter _bucket;

    public SteamRateLimiter(SteamOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.RequestsPerSecond);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.Burst);

        _bucket = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = options.Burst,
            TokensPerPeriod = 1,
            ReplenishmentPeriod = TimeSpan.FromSeconds(1 / options.RequestsPerSecond),
            AutoReplenishment = true,
            QueueLimit = options.QueueLimit,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        });
    }

    public RateLimiter Limiter => _bucket;

    public void Dispose() => _bucket.Dispose();
}
