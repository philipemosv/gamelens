using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace GameLens.Steam.Tests;

/// <summary>Replaces the network: returns queued responses and records every request.</summary>
internal sealed class FakeSteamHandler : HttpMessageHandler
{
    private readonly ConcurrentQueue<Func<CancellationToken, Task<HttpResponseMessage>>> _responses = new();
    private int _calls;

    public ConcurrentQueue<Uri> Requests { get; } = new();
    public int Calls => Volatile.Read(ref _calls);

    public FakeSteamHandler Enqueue(HttpStatusCode status, string json = "{}", TimeSpan? retryAfter = null)
    {
        _responses.Enqueue(_ =>
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            if (retryAfter is { } delay)
            {
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(delay);
            }

            return Task.FromResult(response);
        });
        return this;
    }

    /// <summary>A request that never answers; only the per-attempt timeout ends it.</summary>
    public FakeSteamHandler EnqueueHang()
    {
        _responses.Enqueue(async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("Unreachable.");
        });
        return this;
    }

    public FakeSteamHandler EnqueueJson(string json) => Enqueue(HttpStatusCode.OK, json);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        Requests.Enqueue(request.RequestUri!);
        return _responses.TryDequeue(out var next)
            ? next(cancellationToken)
            : throw new InvalidOperationException($"No response queued for call {Calls}.");
    }
}
