using GameLens.Core.Reviews;
using GameLens.Core.Steam;

using Microsoft.Extensions.DependencyInjection;

namespace GameLens.Steam.Tests;

/// <summary>
/// Calls the real Steam API. Skipped unless GAMELENS_LIVE_TESTS=1, so CI never depends on Steam.
/// Run: GAMELENS_LIVE_TESTS=1 dotnet test --project tests/GameLens.Steam.Tests
/// </summary>
public class LiveSteamTests
{
    [Fact]
    public async Task RealApi_ReturnsAMonthOfSekiroReviewsWithASummary()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("GAMELENS_LIVE_TESTS") == "1", "Set GAMELENS_LIVE_TESTS=1 to call the real Steam API.");

        var services = new ServiceCollection();
        services.AddSteamReviewClient();
        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<ISteamReviewClient>();
        var april2019 = new DateRange(
            new DateTimeOffset(2019, 4, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2019, 5, 1, 0, 0, 0, TimeSpan.Zero));

        var first = await client.GetPageAsync(new SteamAppId(814380), april2019, "*", TestContext.Current.CancellationToken);
        var second = await client.GetPageAsync(new SteamAppId(814380), april2019, first.NextCursor!, TestContext.Current.CancellationToken);

        Assert.NotNull(first.Summary);
        Assert.InRange(first.Summary.TotalReviews, 2000, 3000);   // 2,553 on 2026-12-22
        Assert.Equal(100, first.Reviews.Count);
        Assert.All(first.Reviews.Concat(second.Reviews), r => Assert.InRange(r.CreatedAt, april2019.Start, april2019.End));
        Assert.Empty(first.Reviews.Select(r => r.Id).Intersect(second.Reviews.Select(r => r.Id)));
    }
}
