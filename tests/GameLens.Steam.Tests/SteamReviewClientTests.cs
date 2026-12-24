using System.Net;
using System.Text.Json;

using GameLens.Core.Reviews;
using GameLens.Core.Steam;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace GameLens.Steam.Tests;

public sealed class SteamReviewClientTests : IDisposable
{
    private static readonly SteamAppId Sekiro = new(814380);
    private static readonly DateRange April2019 = new(
        new DateTimeOffset(2019, 4, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2019, 5, 1, 0, 0, 0, TimeSpan.Zero));

    private readonly FakeSteamHandler _handler = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero));
    private readonly ServiceProvider _services;

    public SteamReviewClientTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(_time);
        services.AddSteamReviewClient(o =>
            {
                o.Burst = 100;            // rate limiting has its own tests
                o.RequestsPerSecond = 100;
            })
            .ConfigurePrimaryHttpMessageHandler(() => _handler);
        _services = services.BuildServiceProvider();
    }

    private ISteamReviewClient Client => _services.GetRequiredService<ISteamReviewClient>();
    private SteamMetrics Metrics => _services.GetRequiredService<SteamMetrics>();

    public void Dispose() => _services.Dispose();

    [Fact]
    public void BuildRequestUri_EscapesTheCursor()
    {
        var uri = SteamReviewClient.BuildRequestUri(Sekiro, April2019, SteamFixtures.CursorWithSpecialChars);

        Assert.DoesNotContain("+", uri, StringComparison.Ordinal);
        Assert.DoesNotContain("u002B", uri, StringComparison.Ordinal); // '+' is written literally in the JSON
        Assert.Contains("%2B", uri, StringComparison.Ordinal);
        Assert.Contains("%2F", uri, StringComparison.Ordinal);
        Assert.Contains("%3D", uri, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildRequestUri_SendsTheAgreedParameters()
    {
        var uri = SteamReviewClient.BuildRequestUri(Sekiro, April2019, SteamFixtures.CursorWithSpecialChars);
        var json = Uri.UnescapeDataString(uri[(uri.IndexOf('=', StringComparison.Ordinal) + 1)..]);
        var input = JsonDocument.Parse(json).RootElement;

        Assert.Equal(814380u, input.GetProperty("appid").GetUInt32());
        Assert.Equal(SteamFixtures.CursorWithSpecialChars, input.GetProperty("cursor").GetString());
        Assert.Equal(100, input.GetProperty("num_per_page").GetInt32());
        Assert.Equal(1, input.GetProperty("filter").GetInt32());
        Assert.Equal(1, input.GetProperty("purchase_type").GetInt32());
        Assert.Equal(1, input.GetProperty("filter_offtopic_activity").GetInt32());
        Assert.Equal("english", input.GetProperty("languages")[0].GetString());
        Assert.Equal(April2019.Start.ToUnixTimeSeconds(), input.GetProperty("date_range_start").GetInt64());
        Assert.Equal(April2019.End.ToUnixTimeSeconds() - 1, input.GetProperty("date_range_end").GetInt64());
    }

    [Fact]
    public async Task GetPageAsync_MapsReviewsSummaryAndCursor()
    {
        _handler.EnqueueJson(SteamFixtures.FirstPage);

        var page = await Client.GetPageAsync(Sekiro, April2019, "*", TestContext.Current.CancellationToken);

        Assert.Equal(SteamFixtures.CursorWithSpecialChars, page.NextCursor);
        Assert.Equal(new ReviewSummary(2001, 1771, 230), page.Summary);
        Assert.Equal(2, page.Reviews.Count);

        var first = page.Reviews[0];
        Assert.Equal("1001", first.Id);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1556664227), first.CreatedAt);
        Assert.Equal(3599, first.PlaytimeAtReviewMinutes);
        Assert.True(first.VotedUp);
        Assert.Equal(12, first.VotesUp);
        Assert.Equal("Great parry system.", first.Text);
    }

    [Fact]
    public async Task GetPageAsync_ReviewWithoutAuthor_HasNoPlaytime()
    {
        _handler.EnqueueJson(SteamFixtures.FirstPage);

        var page = await Client.GetPageAsync(Sekiro, April2019, "*", TestContext.Current.CancellationToken);

        Assert.Null(page.Reviews[1].PlaytimeAtReviewMinutes);
        Assert.True(page.Reviews[1].PrimarilySteamDeck);
    }

    [Fact]
    public async Task GetPageAsync_EmptyRangeWithoutReviewsField_ReturnsEmptyPage()
    {
        _handler.EnqueueJson(SteamFixtures.EmptyRange);

        var page = await Client.GetPageAsync(Sekiro, April2019, "*", TestContext.Current.CancellationToken);

        Assert.Empty(page.Reviews);
        Assert.Equal(0, page.Summary!.TotalReviews);
    }

    [Fact]
    public async Task GetPageAsync_RetriesAfter429_AndCountsIt()
    {
        _handler.Enqueue(HttpStatusCode.TooManyRequests).EnqueueJson(SteamFixtures.FirstPage);

        var page = await _time.AdvanceUntilDone(
            Client.GetPageAsync(Sekiro, April2019, "*", TestContext.Current.CancellationToken),
            step: TimeSpan.FromSeconds(1));

        Assert.Equal(2, page.Reviews.Count);
        Assert.Equal(2, _handler.Calls);
        Assert.Equal(1, Metrics.Retries);
        Assert.Equal(1, Metrics.Throttled);
    }

    [Fact]
    public async Task GetPageAsync_HonorsRetryAfter()
    {
        _handler.Enqueue(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromSeconds(30))
            .EnqueueJson(SteamFixtures.FirstPage);

        var task = Client.GetPageAsync(Sekiro, April2019, "*", TestContext.Current.CancellationToken);
        await TestTime.WaitFor(() => _handler.Calls == 1);

        _time.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(1, _handler.Calls);          // still waiting: Steam asked for 30 s

        await _time.AdvanceUntilDone(task, step: TimeSpan.FromSeconds(1));
        Assert.Equal(2, _handler.Calls);
    }

    [Fact]
    public async Task GetPageAsync_GivesUpAfterMaxRetries()
    {
        for (var i = 0; i < 6; i++)
        {
            _handler.Enqueue(HttpStatusCode.InternalServerError);
        }

        var task = Client.GetPageAsync(Sekiro, April2019, "*", TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => _time.AdvanceUntilDone(task, step: TimeSpan.FromSeconds(5)));
        Assert.Equal(HttpStatusCode.InternalServerError, error.StatusCode);
        Assert.Equal(6, _handler.Calls);          // 1 attempt + 5 retries
        Assert.Equal(0, Metrics.Throttled);
    }

    [Fact]
    public async Task GetPageAsync_DoesNotRetryClientErrors()
    {
        _handler.Enqueue(HttpStatusCode.BadRequest);

        await Assert.ThrowsAsync<HttpRequestException>(
            () => Client.GetPageAsync(Sekiro, April2019, "*", TestContext.Current.CancellationToken));
        Assert.Equal(1, _handler.Calls);
    }

    [Fact]
    public async Task GetPageAsync_A429PausesOtherWorkersToo()
    {
        _handler.Enqueue(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromSeconds(30))
            .EnqueueJson(SteamFixtures.FirstPage)
            .EnqueueJson(SteamFixtures.FirstPage);
        var gate = _services.GetRequiredService<SteamThrottleGate>();
        var ct = TestContext.Current.CancellationToken;

        var throttledWorker = Client.GetPageAsync(Sekiro, April2019, "*", ct);
        await TestTime.WaitFor(() => gate.Remaining > TimeSpan.Zero);

        var otherWorker = Client.GetPageAsync(Sekiro, April2019, "*", ct);
        await Task.Delay(50, ct);
        Assert.Equal(1, _handler.Calls);          // the other worker did not send anything

        await _time.AdvanceUntilDone(Task.WhenAll(throttledWorker, otherWorker).ContinueWith(_ => 0, ct), TimeSpan.FromSeconds(1));
        Assert.Equal(3, _handler.Calls);
    }

    [Fact]
    public async Task GetPageAsync_RetriesWhenAnAttemptTimesOut()
    {
        _handler.EnqueueHang().EnqueueJson(SteamFixtures.FirstPage);

        var page = await _time.AdvanceUntilDone(
            Client.GetPageAsync(Sekiro, April2019, "*", TestContext.Current.CancellationToken),
            step: TimeSpan.FromSeconds(2));

        Assert.Equal(2, page.Reviews.Count);
        Assert.Equal(2, _handler.Calls);
    }

    [Fact]
    public void BuildRequestUri_RejectsADefaultRange()
    {
        Assert.Throws<ArgumentException>(() => SteamReviewClient.BuildRequestUri(Sekiro, default, "*"));
    }

    [Fact]
    public void BuildRequestUri_SeriesAndFullRequests_DifferOnlyInPageSize()
    {
        static Dictionary<string, string> Parse(string uri) =>
            JsonDocument.Parse(Uri.UnescapeDataString(uri[(uri.IndexOf('=', StringComparison.Ordinal) + 1)..]))
                .RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetRawText());

        var full = Parse(SteamReviewClient.BuildRequestUri(Sekiro, April2019, "*"));
        var series = Parse(SteamReviewClient.BuildRequestUri(Sekiro, April2019, "*", pageSize: 1));

        Assert.Equal("100", full["num_per_page"]);
        Assert.Equal("1", series["num_per_page"]);
        full.Remove("num_per_page");
        series.Remove("num_per_page");
        Assert.Equal(full, series);
    }

    [Fact]
    public void BuildRequestUri_ReviewKind_SetsReviewType()
    {
        static string ReviewType(string uri) =>
            JsonDocument.Parse(Uri.UnescapeDataString(uri[(uri.IndexOf('=', StringComparison.Ordinal) + 1)..]))
                .RootElement.GetProperty("review_type").GetRawText();

        Assert.Equal("0", ReviewType(SteamReviewClient.BuildRequestUri(Sekiro, April2019, "*")));
        Assert.Equal("1", ReviewType(SteamReviewClient.BuildRequestUri(Sekiro, April2019, "*", kind: ReviewKind.Positive)));
        Assert.Equal("2", ReviewType(SteamReviewClient.BuildRequestUri(Sekiro, April2019, "*", kind: ReviewKind.Negative)));
    }
}
