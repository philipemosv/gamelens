using System.Text.Json.Serialization;

namespace GameLens.Steam;

// Shapes of IUserReviewsService/GetAppReviews/v1, verified with live calls on 2026-12-22.
// Only the fields GameLens uses are mapped. author.steamid is deliberately NOT mapped,
// so it can never be stored or logged.

internal sealed record GetAppReviewsRequest(
    uint Appid,
    string Cursor,
    int NumPerPage,
    int Filter,
    int ReviewType,
    int PurchaseType,
    IReadOnlyList<string> Languages,
    int FilterOfftopicActivity,
    long DateRangeStart,
    long DateRangeEnd);

internal sealed record GetAppReviewsEnvelope(GetAppReviewsResponse? Response);

/// <remarks>
/// For an empty range Steam omits "reviews" instead of sending an empty array.
/// "query_summary" only comes with the first page.
/// </remarks>
internal sealed record GetAppReviewsResponse(
    QuerySummaryDto? QuerySummary,
    IReadOnlyList<ReviewDto>? Reviews,
    string? Cursor);

internal sealed record QuerySummaryDto(int TotalReviews, int TotalPositive, int TotalNegative);

internal sealed record ReviewDto(
    string Recommendationid,
    AuthorDto? Author,
    string? Language,
    string? Review,
    long TimestampCreated,
    long TimestampUpdated,
    bool VotedUp,
    int VotesUp,
    bool PrimarilySteamDeck);

internal sealed record AuthorDto(int? PlaytimeAtReview);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(GetAppReviewsRequest))]
[JsonSerializable(typeof(GetAppReviewsEnvelope))]
internal sealed partial class SteamJsonContext : JsonSerializerContext;
