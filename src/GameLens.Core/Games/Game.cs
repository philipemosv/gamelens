using GameLens.Core.Steam;

namespace GameLens.Core.Games;

/// <param name="ReviewsSince">
/// First day with Steam reviews. For games with early access this is the early access
/// date, not the official release (Hades and Dead Cells have reviews before release).
/// </param>
/// <param name="ReleaseDate">Official release (end of early access, if any).</param>
public sealed record Game(string Name, SteamAppId AppId, DateOnly ReviewsSince, DateOnly ReleaseDate);
