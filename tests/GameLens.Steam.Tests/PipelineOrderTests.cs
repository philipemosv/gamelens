using System.Net;

using GameLens.Core.Reviews;
using GameLens.Core.Steam;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace GameLens.Steam.Tests;

public class PipelineOrderTests
{
    [Fact]
    public async Task ARetryAlsoNeedsAToken_BecauseTheRateLimiterIsInsideTheRetry()
    {
        // One token, refilled every 500 ms (real time). The retry's backoff runs on fake time and
        // passes instantly, so any real waiting comes from the rate limiter. If the limiter were
        // outside the retry, the second attempt would not wait for a token.
        var handler = new FakeSteamHandler()
            .Enqueue(HttpStatusCode.InternalServerError)
            .EnqueueJson(SteamFixtures.FirstPage);
        var time = new FakeTimeProvider();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(time);
        services.AddSteamReviewClient(o =>
            {
                o.Burst = 1;
                o.RequestsPerSecond = 2;
            })
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<ISteamReviewClient>();
        var range = new DateRange(new DateTimeOffset(2019, 4, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2019, 5, 1, 0, 0, 0, TimeSpan.Zero));
        var started = TimeProvider.System.GetTimestamp();

        await time.AdvanceUntilDone(
            client.GetPageAsync(new SteamAppId(814380), range, "*", TestContext.Current.CancellationToken),
            step: TimeSpan.FromSeconds(1));

        Assert.Equal(2, handler.Calls);
        Assert.True(TimeProvider.System.GetElapsedTime(started) >= TimeSpan.FromMilliseconds(300),
            "The retry should have waited for a token from the shared bucket.");
    }
}
