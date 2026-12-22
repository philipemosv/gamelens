using GameLens.Core.Steam;

namespace GameLens.Core.Reviews;

/// <summary>
/// Reads Steam reviews one page at a time. Implementations handle rate limits and retries;
/// callers only see pages or a final exception.
/// </summary>
public interface ISteamReviewClient
{
    /// <summary>First page cursor. Steam returns the next cursor with every page.</summary>
    public const string FirstPageCursor = "*";

    Task<ReviewPage> GetPageAsync(SteamAppId appId, DateRange range, string cursor, CancellationToken cancellationToken);
}
