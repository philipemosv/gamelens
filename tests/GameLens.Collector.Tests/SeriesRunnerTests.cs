using System.Text.Json;

using GameLens.Core.Games;
using GameLens.Core.Steam;
using GameLens.Steam;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace GameLens.Collector.Tests;

public sealed class SeriesRunnerTests : IDisposable
{
    private static readonly Game Hades = new("Hades", new SteamAppId(1145360), new DateOnly(2019, 12, 10), new DateOnly(2020, 9, 17));

    private readonly string _output = Path.Combine(Path.GetTempPath(), "gamelens-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2020, 2, 10, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeSteamClient _steam = new();

    public void Dispose()
    {
        if (Directory.Exists(_output))
        {
            Directory.Delete(_output, recursive: true);
        }
    }

    private string MonthlyPath => Path.Combine(_output, "1145360", "monthly.json");

    private Task<SeriesReport> RunAsync(params Game[] games) =>
        new SeriesRunner(_steam, new SteamMetrics(),
                Options.Create(new CollectorOptions { OutputDirectory = _output, MaxParallelism = 6 }),
                _time, NullLogger<SeriesRunner>.Instance)
            .RunAsync(games, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Run_MakesOneSmallRequestPerMonth_AndDownloadsNoReviewText()
    {
        _steam.WithMonth("2019-12", ["a", "b"]).WithMonth("2020-01", ["c"]);

        await RunAsync(Hades);

        Assert.Equal(3, _steam.Calls.Count);                 // Dec, Jan, Feb: one request each
        Assert.All(_steam.PageSizes, size => Assert.Equal(1, size));
        Assert.False(Directory.Exists(Path.Combine(_output, "1145360", "raw")));
    }

    [Fact]
    public async Task Run_WritesTheSeriesWithAsOfAndThePartialMonth()
    {
        _steam.WithMonth("2019-12", ["a", "b", "c"]);

        await RunAsync(Hades);

        var file = JsonDocument.Parse(await File.ReadAllTextAsync(MonthlyPath, TestContext.Current.CancellationToken)).RootElement;
        var months = file.GetProperty("months");
        Assert.Equal(_time.GetUtcNow(), file.GetProperty("asOf").GetDateTimeOffset());
        Assert.Equal(["2019-12", "2020-01", "2020-02"], months.EnumerateArray().Select(m => m.GetProperty("month").GetString()));
        Assert.Equal(2, months[0].GetProperty("positive").GetInt32());
        Assert.True(months[2].GetProperty("partial").GetBoolean());
        Assert.False(months[1].GetProperty("partial").GetBoolean());
    }

    [Fact]
    public async Task Run_SkipsAGameThatHasAFullCollection()
    {
        Directory.CreateDirectory(Path.Combine(_output, "1145360"));
        await File.WriteAllTextAsync(Path.Combine(_output, "1145360", "manifest.json"), "{}", TestContext.Current.CancellationToken);

        var report = await RunAsync(Hades);

        Assert.Equal(1, report.Skipped);
        Assert.Empty(_steam.Calls);
        Assert.False(File.Exists(MonthlyPath));
    }

    [Fact]
    public async Task Run_AFailedMonthKeepsThePreviousFile()
    {
        _steam.WithMonth("2019-12", ["a"]);
        await RunAsync(Hades);
        var before = await File.ReadAllTextAsync(MonthlyPath, TestContext.Current.CancellationToken);

        _steam.WithFailingMonth("2020-01");
        var report = await RunAsync(Hades);

        Assert.Equal(1, report.Failed);
        Assert.Equal(before, await File.ReadAllTextAsync(MonthlyPath, TestContext.Current.CancellationToken));
    }
}
