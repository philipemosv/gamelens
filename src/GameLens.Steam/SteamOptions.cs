namespace GameLens.Steam;

public sealed class SteamOptions
{
    public const string SectionName = "Steam";

    public Uri BaseAddress { get; set; } = new("https://api.steampowered.com/");

    /// <summary>Sustained request rate shared by all workers and retries (the token bucket).</summary>
    public double RequestsPerSecond { get; set; } = 5;

    /// <summary>Tokens available at once; allows a short burst after an idle moment.</summary>
    public int Burst { get; set; } = 5;

    /// <summary>Requests waiting for a token. Zero would reject instead of wait.</summary>
    public int QueueLimit { get; set; } = 1_000;

    /// <summary>Retries after the first attempt (so up to 1 + this many calls per page).</summary>
    public int MaxRetryAttempts { get; set; } = 5;

    /// <summary>Base delay for exponential backoff: about 1 s, 2 s, 4 s... plus jitter.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Ceiling for a single wait, including Steam's Retry-After. A misbehaving header cannot park
    /// the collector for hours.
    /// </summary>
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Shared pause after a 429 without Retry-After.</summary>
    public TimeSpan DefaultThrottlePause { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Timeout for one HTTP attempt (not for the whole retry sequence).</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(10);
}
