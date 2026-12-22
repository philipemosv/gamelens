using System.Collections.Concurrent;

using GameLens.Core.Reviews;
using GameLens.Core.Steam;

namespace GameLens.Collector.Tests;

/// <summary>
/// In-memory Steam: pages per month, optional failures, and a record of how many requests were
/// in flight at the same time.
/// </summary>
internal sealed class FakeSteamClient : ISteamReviewClient
{
    private readonly ConcurrentDictionary<string, Func<string, ReviewPage>> _months = new();
    private int _inFlight;
    private int _maxInFlight;

    public ConcurrentQueue<(string Month, string Cursor)> Calls { get; } = new();
    public int MaxInFlight => Volatile.Read(ref _maxInFlight);
    public TimeSpan Latency { get; set; } = TimeSpan.Zero;

    /// <summary>A month whose reviews come in pages; page N's cursor is "c{N}".</summary>
    public FakeSteamClient WithMonth(string month, params string[][] pagesOfIds)
    {
        _months[month] = cursor =>
        {
            var index = cursor == "*" ? 0 : int.Parse(cursor[1..], System.Globalization.CultureInfo.InvariantCulture);
            var ids = index < pagesOfIds.Length ? pagesOfIds[index] : [];
            var total = pagesOfIds.Sum(p => p.Length);
            return new ReviewPage(
                [.. ids.Select(id => NewReview(id, month))],
                $"c{index + 1}",
                index == 0 ? new ReviewSummary(total, total - 1, 1) : null);
        };
        return this;
    }

    public FakeSteamClient WithFailingMonth(string month)
    {
        _months[month] = _ => throw new HttpRequestException("Response status code does not indicate success: 500.");
        return this;
    }

    /// <summary>A month where Steam keeps returning the same cursor (a loop).</summary>
    public FakeSteamClient WithLoopingMonth(string month)
    {
        _months[month] = cursor => new ReviewPage([NewReview($"{month}-{cursor}", month)], "same", null);
        return this;
    }

    public async Task<ReviewPage> GetPageAsync(SteamAppId appId, DateRange range, string cursor, CancellationToken cancellationToken)
    {
        var month = range.MonthKey;
        Calls.Enqueue((month, cursor));

        var now = Interlocked.Increment(ref _inFlight);
        int max;
        while (now > (max = Volatile.Read(ref _maxInFlight)) && Interlocked.CompareExchange(ref _maxInFlight, now, max) != max)
        {
        }

        try
        {
            if (Latency > TimeSpan.Zero)
            {
                await Task.Delay(Latency, cancellationToken);
            }

            return _months.TryGetValue(month, out var pages)
                ? pages(cursor)
                : new ReviewPage([], "*", new ReviewSummary(0, 0, 0));
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }

    private static Review NewReview(string id, string month) => new(
        id,
        DateTimeOffset.Parse($"{month}-15T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
        DateTimeOffset.Parse($"{month}-15T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
        "english", VotedUp: true, PlaytimeAtReviewMinutes: 600, VotesUp: 0, PrimarilySteamDeck: false, Text: $"review {id}");
}
