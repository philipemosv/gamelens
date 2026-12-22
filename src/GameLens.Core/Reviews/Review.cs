namespace GameLens.Core.Reviews;

/// <summary>
/// A Steam review as stored by GameLens. The author's Steam id is deliberately absent:
/// we keep nothing that identifies the person.
/// </summary>
public sealed record Review(
    string Id,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string Language,
    bool VotedUp,
    int? PlaytimeAtReviewMinutes,
    int VotesUp,
    bool PrimarilySteamDeck,
    string Text);
