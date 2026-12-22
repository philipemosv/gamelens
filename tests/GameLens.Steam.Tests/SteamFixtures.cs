namespace GameLens.Steam.Tests;

/// <summary>Synthetic responses with the real shape (no real user text or ids).</summary>
internal static class SteamFixtures
{
    public const string CursorWithSpecialChars = "AoJ+wt8/yn=z";

    public const string FirstPage = """
        {
          "response": {
            "query_summary": { "num_reviews": 2, "review_score": 8, "review_score_desc": "Very Positive",
                               "total_positive": 1771, "total_negative": 230, "total_reviews": 2001 },
            "reviews": [
              {
                "recommendationid": "1001",
                "author": { "steamid": "76500000000000001", "num_reviews": 3, "playtime_forever": 4000,
                            "playtime_last_two_weeks": 0, "playtime_at_review": 3599, "last_played": 1557265921 },
                "language": "english",
                "review": "Great parry system.",
                "timestamp_created": 1556664227,
                "timestamp_updated": 1556664300,
                "voted_up": true,
                "votes_up": 12,
                "votes_funny": 0,
                "weighted_vote_score": "0.5",
                "comment_count": 0,
                "steam_purchase": true,
                "received_for_free": false,
                "written_during_early_access": false,
                "primarily_steam_deck": false
              },
              {
                "recommendationid": "1002",
                "language": "english",
                "review": "Too hard for me.",
                "timestamp_created": 1556600000,
                "timestamp_updated": 1556600000,
                "voted_up": false,
                "votes_up": 0,
                "primarily_steam_deck": true
              }
            ],
            "cursor": "AoJ+wt8/yn=z",
            "total_matching": 2001
          }
        }
        """;

    /// <summary>What Steam returns for a range with no reviews: no "reviews" field at all.</summary>
    public const string EmptyRange = """
        { "response": { "query_summary": { "num_reviews": 0, "total_positive": 0, "total_negative": 0, "total_reviews": 0 },
                        "cursor": "*", "total_matching": 0 } }
        """;
}
