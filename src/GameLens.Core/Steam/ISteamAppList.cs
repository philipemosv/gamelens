namespace GameLens.Core.Steam;

/// <param name="LastModified">Unix seconds, as Steam returns it.</param>
public sealed record SteamApp(uint AppId, string Name, long LastModified);

/// <param name="LastAppId">Pass it to the next call; pages come in app id order.</param>
public sealed record AppListPage(IReadOnlyList<SteamApp> Apps, bool HaveMore, uint LastAppId);

/// <summary>
/// The Steam catalog: IStoreService/GetAppList (documented; needs a Steam Web API key). Games
/// only, up to 50,000 per page. The response has the name, though the documentation does not
/// list it (checked with a live call on 2026-12-23: 210,625 games in 5 pages).
/// </summary>
public interface ISteamAppList
{
    Task<AppListPage> GetPageAsync(uint lastAppId, CancellationToken cancellationToken);
}
