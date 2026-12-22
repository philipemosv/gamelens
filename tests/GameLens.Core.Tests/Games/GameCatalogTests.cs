using GameLens.Core.Games;

namespace GameLens.Core.Tests.Games;

public class GameCatalogTests
{
    private static IReadOnlyList<Game> Load() => GameCatalog.Load(Path.Combine(AppContext.BaseDirectory, GameCatalog.FileName));

    [Fact]
    public void Load_TheRepositoryCatalog_HasTheSixInitialGames()
    {
        Assert.Equal(6, Load().Count);
    }

    [Fact]
    public void Load_AppIdsAreUnique()
    {
        var games = Load();
        Assert.Equal(games.Count, games.Select(g => g.AppId).Distinct().Count());
    }

    [Fact]
    public void Load_ReviewsNeverStartAfterRelease()
    {
        // Early access games start earlier; no game can have reviews only after its release.
        Assert.All(Load(), g => Assert.True(g.ReviewsSince <= g.ReleaseDate, g.Name));
    }
}
