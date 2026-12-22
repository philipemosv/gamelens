using System.Net;
using System.Net.Http.Headers;

using Microsoft.Extensions.Time.Testing;

namespace GameLens.Steam.Tests;

public class RetryDelaysTests
{
    private static readonly TimeSpan Max = TimeSpan.FromMinutes(2);
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero));

    private static HttpResponseMessage Throttled(RetryConditionHeaderValue? retryAfter = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = retryAfter;
        return response;
    }

    [Fact]
    public void Choose_WithoutRetryAfterOrPause_KeepsExponentialBackoff()
    {
        using var response = Throttled();
        Assert.Null(RetryDelays.Choose(response, TimeSpan.Zero, Max, _time));
    }

    [Fact]
    public void Choose_UsesRetryAfterSeconds()
    {
        using var response = Throttled(new RetryConditionHeaderValue(TimeSpan.FromSeconds(30)));
        Assert.Equal(TimeSpan.FromSeconds(30), RetryDelays.Choose(response, TimeSpan.Zero, Max, _time));
    }

    [Fact]
    public void Choose_UsesRetryAfterDate()
    {
        using var response = Throttled(new RetryConditionHeaderValue(_time.GetUtcNow().AddSeconds(45)));
        Assert.Equal(TimeSpan.FromSeconds(45), RetryDelays.Choose(response, TimeSpan.Zero, Max, _time));
    }

    [Fact]
    public void Choose_WaitsForTheLongerOfRetryAfterAndTheSharedPause()
    {
        using var response = Throttled(new RetryConditionHeaderValue(TimeSpan.FromSeconds(10)));
        Assert.Equal(TimeSpan.FromSeconds(25), RetryDelays.Choose(response, TimeSpan.FromSeconds(25), Max, _time));
    }

    [Fact]
    public void Choose_CapsAbsurdRetryAfter()
    {
        using var response = Throttled(new RetryConditionHeaderValue(TimeSpan.FromHours(6)));
        Assert.Equal(Max, RetryDelays.Choose(response, TimeSpan.Zero, Max, _time));
    }

    [Fact]
    public void Choose_SharedPauseAppliesEvenToNonThrottledFailures()
    {
        Assert.Equal(TimeSpan.FromSeconds(8), RetryDelays.Choose(null, TimeSpan.FromSeconds(8), Max, _time));
    }
}
