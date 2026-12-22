namespace GameLens.Steam.Tests;

// The token bucket refills on a real timer, so these tests use a high rate (one token every
// 50 ms) to stay fast, and generous upper bounds to avoid flakiness.
public class SteamRateLimiterTests
{
    [Fact]
    public async Task Burst_IsGrantedImmediately_ThenTheNextRequestWaitsForARefill()
    {
        using var limiter = new SteamRateLimiter(new SteamOptions { RequestsPerSecond = 20, Burst = 2 });
        var ct = TestContext.Current.CancellationToken;

        using var first = limiter.Limiter.AttemptAcquire();
        using var second = limiter.Limiter.AttemptAcquire();
        using var third = limiter.Limiter.AttemptAcquire();

        Assert.True(first.IsAcquired);
        Assert.True(second.IsAcquired);
        Assert.False(third.IsAcquired);           // bucket empty

        using var waited = await limiter.Limiter.AcquireAsync(1, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(2), ct);
        Assert.True(waited.IsAcquired);           // granted after a refill, not rejected
    }

    [Fact]
    public async Task SustainedRate_IsCappedByRequestsPerSecond()
    {
        using var limiter = new SteamRateLimiter(new SteamOptions { RequestsPerSecond = 20, Burst = 1 });
        var ct = TestContext.Current.CancellationToken;
        var started = TimeProvider.System.GetTimestamp();

        for (var i = 0; i < 6; i++)
        {
            using var lease = await limiter.Limiter.AcquireAsync(1, ct);
            Assert.True(lease.IsAcquired);
        }

        // 1 token up front + 5 refills at 50 ms each: at least ~250 ms.
        Assert.True(TimeProvider.System.GetElapsedTime(started) >= TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task WaitingRequests_AreServedInArrivalOrder()
    {
        using var limiter = new SteamRateLimiter(new SteamOptions { RequestsPerSecond = 20, Burst = 1 });
        var ct = TestContext.Current.CancellationToken;
        using var initial = limiter.Limiter.AttemptAcquire();

        var order = new List<string>();
        var a = limiter.Limiter.AcquireAsync(1, ct).AsTask().ContinueWith(_ => { lock (order) { order.Add("a"); } }, ct, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        var b = limiter.Limiter.AcquireAsync(1, ct).AsTask().ContinueWith(_ => { lock (order) { order.Add("b"); } }, ct, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(2), ct);
        Assert.Equal(["a", "b"], order);
    }
}
