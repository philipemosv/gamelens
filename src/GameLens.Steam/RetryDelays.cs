namespace GameLens.Steam;

internal static class RetryDelays
{
    /// <summary>
    /// The wait before a retry: the longest of Steam's Retry-After and the shared pause, capped.
    /// Returns null to keep Polly's exponential backoff with jitter.
    /// </summary>
    public static TimeSpan? Choose(HttpResponseMessage? response, TimeSpan sharedPause, TimeSpan max, TimeProvider time)
    {
        var retryAfter = response?.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - time.GetUtcNow(),
            _ => TimeSpan.Zero,
        };

        var wait = retryAfter > sharedPause ? retryAfter : sharedPause;
        if (wait <= TimeSpan.Zero)
        {
            return null;
        }

        return wait < max ? wait : max;
    }
}
