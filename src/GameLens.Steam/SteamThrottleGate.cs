namespace GameLens.Steam;

/// <summary>
/// A pause shared by all workers. When any request gets HTTP 429, the whole program waits,
/// not only the worker that was throttled; otherwise the other workers keep sending requests at
/// full rate and collect more 429s (the token bucket does not react to throttling by itself).
/// </summary>
public sealed class SteamThrottleGate(TimeProvider time)
{
    private readonly Lock _lock = new();
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;

    public TimeSpan Remaining
    {
        get
        {
            lock (_lock)
            {
                var remaining = _pausedUntil - time.GetUtcNow();
                return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
            }
        }
    }

    /// <summary>Extends the pause; never shortens one already in place.</summary>
    public void PauseFor(TimeSpan duration)
    {
        lock (_lock)
        {
            var until = time.GetUtcNow() + duration;
            if (until > _pausedUntil)
            {
                _pausedUntil = until;
            }
        }
    }

    public Task WaitAsync(CancellationToken cancellationToken)
    {
        var remaining = Remaining;
        return remaining > TimeSpan.Zero
            ? Task.Delay(remaining, time, cancellationToken)
            : Task.CompletedTask;
    }
}
