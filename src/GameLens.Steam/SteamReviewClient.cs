using System.Net.Http.Json;
using System.Text.Encodings.Web;
using System.Text.Json;

using GameLens.Core.Reviews;
using GameLens.Core.Steam;

namespace GameLens.Steam;

/// <summary>
/// Calls GetAppReviews. Rate limiting and retries live in the HttpClient pipeline
/// (see <see cref="SteamServiceCollectionExtensions"/>), so this class only builds
/// requests and maps responses.
/// </summary>
internal sealed class SteamReviewClient(HttpClient http, SteamMetrics metrics, SteamThrottleGate gate) : ISteamReviewClient
{
    // filter=1 sorts by creation date, the same field date_range filters on. With filter=2
    // (updated) a review edited mid-run would move and could be skipped or read twice.
    private const int FilterRecent = 1;
    private const int AllPurchaseTypes = 1;

    // 1 = exclude periods Steam flags as off-topic review bombs (Steam's default, made explicit).
    // Borderlands 2, April 2019: 724 reviews with 1, 4,804 with 0.
    private const int ExcludeOfftopicActivity = 1;

    private static readonly string[] English = ["english"];

    // Writes '+' literally instead of "\u002B", matching the requests verified by hand. Safe here:
    // the JSON is URL-encoded afterwards and never embedded in HTML.
    private static readonly SteamJsonContext RequestJson = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    public async Task<ReviewPage> GetPageAsync(
        SteamAppId appId, DateRange range, string cursor, CancellationToken cancellationToken,
        int pageSize = ISteamReviewClient.FullPageSize, ReviewKind kind = ReviewKind.All)
    {
        ArgumentException.ThrowIfNullOrEmpty(cursor);

        // If any worker was throttled, every worker waits here before its next page.
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        using var response = await http.GetAsync(BuildRequestUri(appId, range, cursor, pageSize, kind), cancellationToken)
            .ConfigureAwait(false);

        // Throws with the status code only. The body is never logged: it contains author ids.
        response.EnsureSuccessStatusCode();

        var envelope = await response.Content
            .ReadFromJsonAsync(SteamJsonContext.Default.GetAppReviewsEnvelope, cancellationToken)
            .ConfigureAwait(false);

        var body = envelope?.Response
            ?? throw new JsonException("Steam response has no 'response' object.");

        metrics.PageReceived();
        return Map(body);
    }

    /// <remarks>
    /// The full collection and the series-only mode both build their request here, so they can
    /// only differ in page size (same filters, same language, same date bounds).
    /// </remarks>
    internal static string BuildRequestUri(
        SteamAppId appId, DateRange range, string cursor, int pageSize = ISteamReviewClient.FullPageSize,
        ReviewKind kind = ReviewKind.All)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, ISteamReviewClient.FullPageSize);

        if (range.End <= range.Start)
        {
            throw new ArgumentException("Empty or default date range.", nameof(range));
        }

        var request = new GetAppReviewsRequest(
            Appid: appId.Value,
            Cursor: cursor,
            NumPerPage: pageSize,
            Filter: FilterRecent,
            ReviewType: (int)kind,
            PurchaseType: AllPurchaseTypes,
            Languages: English,
            FilterOfftopicActivity: ExcludeOfftopicActivity,
            DateRangeStart: range.Start.ToUnixTimeSeconds(),
            // Steam's end is inclusive (verified: a [t, t] range returns the review created at t);
            // our ranges are half-open, so the last included second is End - 1.
            DateRangeEnd: range.End.ToUnixTimeSeconds() - 1);

        var json = JsonSerializer.Serialize(request, RequestJson.GetAppReviewsRequest);

        // Cursors contain '+', '/' and '='. Unescaped, '+' would turn into a space and Steam
        // would return the wrong page.
        return "IUserReviewsService/GetAppReviews/v1/?input_json=" + Uri.EscapeDataString(json);
    }

    private static ReviewPage Map(GetAppReviewsResponse body)
    {
        var reviews = (body.Reviews ?? [])
            .Select(r => new Review(
                Id: r.Recommendationid,
                CreatedAt: DateTimeOffset.FromUnixTimeSeconds(r.TimestampCreated),
                UpdatedAt: DateTimeOffset.FromUnixTimeSeconds(r.TimestampUpdated),
                Language: r.Language ?? string.Empty,
                VotedUp: r.VotedUp,
                PlaytimeAtReviewMinutes: r.Author?.PlaytimeAtReview,
                VotesUp: r.VotesUp,
                PrimarilySteamDeck: r.PrimarilySteamDeck,
                Text: r.Review ?? string.Empty))
            .ToList();

        var summary = body.QuerySummary is { } s
            ? new ReviewSummary(s.TotalReviews, s.TotalPositive, s.TotalNegative)
            : null;

        return new ReviewPage(reviews, body.Cursor, summary);
    }
}
