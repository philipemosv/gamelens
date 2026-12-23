using GameLens.Analysis;
using GameLens.Core.Games;
using GameLens.Core.Reviews;
using GameLens.Core.Steam;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace GameLens.Pipeline.Tests;

public sealed class CollectTests
{
    internal static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    internal static readonly SampleOptions Sample = new(StartMonths: 12, MinPerPolarity: 50, MaxPerPolarity: 200, Seed: 1);
    internal const string RequestId = "6f9619ff-8b86-4011-b42d-00cf4fc964ff";

    private readonly PipelineOptions _options = new();

    /// <summary>Months ending with the current one (December 2026).</summary>
    internal static FakeSteam Steam(int months, int positive, int negative, int eligibleEvery = 1) =>
        FakeSteam.WithMonths(new DateOnly(2026, 12, 1).AddMonths(-(months - 1)), [.. Enumerable.Repeat((positive, negative), months)], eligibleEvery);

    internal static Game GameFrom(int months) =>
        new("Test Game", new SteamAppId(42), new DateOnly(2026, 12, 1).AddMonths(-(months - 1)), new DateOnly(2026, 12, 1).AddMonths(-(months - 1)));

    private SampleCollector Collector(FakeSteam steam) => new(steam, _options, Sample, NullLogger<SampleCollector>.Instance);

    [Fact]
    public async Task Collect_PopularGame_SamplesEachMonthInProportionWithBoundedRequests()
    {
        var steam = Steam(months: 24, positive: 400, negative: 100);

        var sample = await Collector(steam).CollectAsync(GameFrom(24), Now, 0, TestContext.Current.CancellationToken);

        Assert.Equal(12, sample.WindowMonths);
        Assert.Equal("2026-01", sample.WindowFrom);
        Assert.Equal(24 + 24, sample.SteamCalls);   // series, then one slice per month and polarity
        Assert.Equal(steam.Calls.Count, sample.SteamCalls);
        Assert.InRange(sample.DownloadedPositive, 880, 900);   // target ceil(200 × 1.1 / 0.25) = 880
        // Each month gets its share of the 880 positive reviews, by its count (the open month is only half over).
        var window = sample.Series.Months.TakeLast(12).ToList();
        var total = window.Sum(m => m.Positive);
        var perMonth = sample.Reviews.Where(r => r.VotedUp)
            .GroupBy(r => r.CreatedAt.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture))
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(window.Select(m => m.Month), perMonth.Keys.Order(StringComparer.Ordinal));
        Assert.All(window, m => Assert.InRange(perMonth[m.Month], 880.0 * m.Positive / total - 1, 880.0 * m.Positive / total + 1));
        Assert.Equal(24, sample.Series.Months.Count);
        Assert.True(sample.Series.Months[^1].Partial);
    }

    [Fact]
    public async Task Collect_TooFewReviewsInTheWholeHistory_ReadsOnlyTheSeries()
    {
        var steam = Steam(months: 30, positive: 10, negative: 1);

        var sample = await Collector(steam).CollectAsync(GameFrom(30), Now, 0, TestContext.Current.CancellationToken);

        Assert.Empty(sample.Reviews);
        Assert.Equal(30, steam.Calls.Count);
        Assert.Equal(30, sample.Series.Months.Count);
    }

    [Fact]
    public async Task Collect_FewerEligibleThanExpected_GrowsTheWindowOnce()
    {
        // 1 review in 15 is eligible, far below the 25% prior: 12 months give ~24 eligible per polarity, not 50.
        var steam = Steam(months: 48, positive: 30, negative: 30, eligibleEvery: 15);

        var sample = await Collector(steam).CollectAsync(GameFrom(48), Now, 0, TestContext.Current.CancellationToken);

        Assert.InRange(sample.WindowMonths, 13, 48);
        Assert.True(sample.EligiblePositive >= 45 && sample.EligibleNegative >= 45, $"{sample.EligiblePositive}/{sample.EligibleNegative}");
        // Small months: every review of the window is taken.
        Assert.Equal(sample.Series.Months.TakeLast(sample.WindowMonths).Sum(m => m.Positive + m.Negative), sample.Reviews.Count);
    }

    [Fact]
    public async Task Collect_PlanOverTheRequestCap_StopsBeforeDownloading()
    {
        _options.MaxSteamCallsPerRequest = 30;
        var steam = Steam(months: 24, positive: 400, negative: 100);

        await Assert.ThrowsAsync<TerminalPipelineException>(() => Collector(steam).CollectAsync(GameFrom(24), Now, 0, TestContext.Current.CancellationToken));
        Assert.Equal(24, steam.Calls.Count);
    }

    [Fact]
    public async Task Resolve_CatalogGame_UsesTheCatalogWithoutRequests()
    {
        var steam = Steam(months: 3, positive: 1, negative: 1);
        var sekiro = new Game("Sekiro", new SteamAppId(814380), new DateOnly(2019, 3, 21), new DateOnly(2019, 3, 21));

        var (game, calls) = await new GameResolver(steam, [sekiro], _options).ResolveAsync(814380, "anything", Now, TestContext.Current.CancellationToken);

        Assert.Equal(sekiro, game);
        Assert.Equal(0, calls);
        Assert.Empty(steam.Calls);
    }

    [Fact]
    public async Task Resolve_NewGame_FindsTheFirstReviewDayWithFewRequests()
    {
        var steam = FakeSteam.WithMonths(new DateOnly(2020, 3, 17), [.. Enumerable.Repeat((300, 30), 82)]);

        var (game, calls) = await new GameResolver(steam, [], _options).ResolveAsync(42, " New Game ", Now, TestContext.Current.CancellationToken);

        Assert.Equal(new DateOnly(2020, 3, 17), game.ReviewsSince);
        Assert.Equal(game.ReviewsSince, game.ReleaseDate);
        Assert.Equal("New Game", game.Name);
        Assert.InRange(calls, 10, 15);
    }

    [Fact]
    public async Task Resolve_NoReviews_IsTerminal()
    {
        var steam = FakeSteam.WithMonths(new DateOnly(2026, 12, 1), [(0, 0)]);

        await Assert.ThrowsAsync<TerminalPipelineException>(() =>
            new GameResolver(steam, [], _options).ResolveAsync(42, "Nothing", Now, TestContext.Current.CancellationToken));
    }

    private (CollectJob Job, InMemoryObjectStore Data, FakeSender Sender, FakeSteam Steam) CollectJob()
    {
        var steam = Steam(months: 24, positive: 400, negative: 100);
        var game = GameFrom(24);
        var data = new InMemoryObjectStore();
        var sender = new FakeSender();
        var job = new CollectJob(data, sender, new GameResolver(steam, [game], _options), Collector(steam),
            new FakeTimeProvider(Now), NullLogger<CollectJob>.Instance);
        return (job, data, sender, steam);
    }

    private static CollectRequest Request() => new(Messages.Schema, RequestId, 42, "Test Game", Now);

    [Fact]
    public async Task CollectJob_WritesTheSnapshotThenQueuesTheAnalysis()
    {
        var (job, data, sender, _) = CollectJob();

        await job.HandleAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal(
            [StorageKeys.Manifest(42, RequestId), StorageKeys.Monthly(42, RequestId), StorageKeys.Reviews(42, RequestId)],
            await data.ListAsync("snapshots/", TestContext.Current.CancellationToken));
        Assert.Equal([new AnalyzeRequest(Messages.Schema, RequestId, 42)], sender.Sent);
        var manifest = System.Text.Json.JsonSerializer.Deserialize(data.Read(StorageKeys.Manifest(42, RequestId)), PipelineJson.Context.SnapshotManifest)!;
        Assert.Equal("Test Game", manifest.Name);
        Assert.Equal(12, manifest.WindowMonths);
    }

    [Fact]
    public async Task CollectJob_SameMessageTwice_CollectsOnceAndQueuesAgain()
    {
        var (job, _, sender, steam) = CollectJob();
        await job.HandleAsync(Request(), TestContext.Current.CancellationToken);
        var calls = steam.Calls.Count;

        await job.HandleAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal(calls, steam.Calls.Count);
        Assert.Equal(2, sender.Sent.Count);
    }

    [Fact]
    public async Task CollectJob_CrashBeforeTheManifest_CollectsAgain()
    {
        var (job, data, sender, steam) = CollectJob();
        await data.PutAsync(StorageKeys.Reviews(42, RequestId), [], StorageKeys.JsonLines, TestContext.Current.CancellationToken);

        await job.HandleAsync(Request(), TestContext.Current.CancellationToken);

        Assert.NotEmpty(steam.Calls);
        Assert.NotEmpty(data.Read(StorageKeys.Reviews(42, RequestId)));
        Assert.Single(sender.Sent);
    }
}
