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

    /// <summary>Steam's maximum page size.</summary>
    public const int FullPageSize = 100;

    /// <param name="pageSize">
    /// 1 to 100. The series-only mode asks for 1: it only needs the page's summary, not the reviews.
    /// </param>
    /// <param name="kind">Only positive or only negative reviews (the pipeline samples each polarity separately).</param>
    Task<ReviewPage> GetPageAsync(
        SteamAppId appId, DateRange range, string cursor, CancellationToken cancellationToken, int pageSize = FullPageSize,
        ReviewKind kind = ReviewKind.All);
}

/// <summary>Steam's <c>review_type</c>: 0 all, 1 positive, 2 negative.</summary>
public enum ReviewKind
{
    All = 0,
    Positive = 1,
    Negative = 2,
}
