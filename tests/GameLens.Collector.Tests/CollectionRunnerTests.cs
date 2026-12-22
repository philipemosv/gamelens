using System.Text.Json;

using GameLens.Collector.Storage;
using GameLens.Core.Games;
using GameLens.Core.Steam;
using GameLens.Steam;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace GameLens.Collector.Tests;

public sealed class CollectionRunnerTests : IDisposable
{
    // "Now" is 2019-06-10, so March to May are closed months and June is the open month.
    private static readonly Game Sekiro = new("Sekiro", new SteamAppId(814380), new DateOnly(2019, 3, 21), new DateOnly(2019, 3, 21));

    private readonly string _output = Path.Combine(Path.GetTempPath(), "gamelens-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2019, 6, 10, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeSteamClient _steam = new();

    public void Dispose()
    {
        if (Directory.Exists(_output))
        {
            Directory.Delete(_output, recursive: true);
        }
    }

    private string GameDir => Path.Combine(_output, "814380");

    private Task<CollectionReport> RunAsync(int parallelism = 6, CancellationToken? cancellationToken = null) =>
        new CollectionRunner(
                _steam,
                new SteamMetrics(),
                Options.Create(new CollectorOptions { OutputDirectory = _output, MaxParallelism = parallelism }),
                _time,
                NullLogger<CollectionRunner>.Instance)
            .RunAsync(Sekiro, cancellationToken ?? TestContext.Current.CancellationToken);

    private string[] ReadIds(string month) =>
        [.. File.ReadAllLines(Path.Combine(GameDir, "raw", $"{month}.jsonl"))
            .Select(line => JsonDocument.Parse(line).RootElement.GetProperty("id").GetString()!)];

    private CollectionManifest Manifest() =>
        JsonSerializer.Deserialize(File.ReadAllText(Path.Combine(GameDir, "manifest.json")), CollectorJson.Context.CollectionManifest)!;

    [Fact]
    public async Task Run_FollowsTheCursorUntilAnEmptyPage_AndWritesEveryReview()
    {
        _steam.WithMonth("2019-04", ["a", "b"], ["c", "d"], ["e"]);

        var report = await RunAsync();

        Assert.Equal(["a", "b", "c", "d", "e"], ReadIds("2019-04"));
        var april = Manifest().Months["2019-04"];
        Assert.Equal(PartitionStatus.Complete, april.Status);
        Assert.Equal(5, april.Expected);
        Assert.Equal(5, april.Collected);
        Assert.Equal(4, april.Pages);            // 3 pages with reviews + the empty page that ends it
        Assert.Equal(0, report.Failed);
    }

    [Fact]
    public async Task Run_StopsWhenSteamRepeatsTheCursor()
    {
        _steam.WithLoopingMonth("2019-04");

        await RunAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(2, Manifest().Months["2019-04"].Pages);   // "*" then "same", then stop
    }

    [Fact]
    public async Task Run_WritesEachReviewOnce_EvenIfTwoMonthsReturnIt()
    {
        _steam.WithMonth("2019-04", ["a", "boundary"]).WithMonth("2019-05", ["boundary", "z"]);

        await RunAsync(parallelism: 1);

        var all = ReadIds("2019-04").Concat(ReadIds("2019-05")).ToList();
        Assert.Single(all, id => id == "boundary");
        Assert.Equal(3, all.Count);
    }

    [Fact]
    public async Task Run_NeverExceedsMaxParallelism()
    {
        var since = new Game("Old game", new SteamAppId(1), new DateOnly(2018, 1, 1), new DateOnly(2018, 1, 1));   // 18 months
        _steam.HoldUntilInFlight = 3;

        await new CollectionRunner(_steam, new SteamMetrics(),
                Options.Create(new CollectorOptions { OutputDirectory = _output, MaxParallelism = 3 }),
                _time, NullLogger<CollectionRunner>.Instance)
            .RunAsync(since, TestContext.Current.CancellationToken);

        Assert.Equal(3, _steam.MaxInFlight);   // really parallel, and never more than the cap
    }

    [Fact]
    public async Task Run_AFailedMonthDoesNotStopTheOthers()
    {
        _steam.WithMonth("2019-03", ["a"]).WithFailingMonth("2019-04").WithMonth("2019-05", ["b"]);

        var report = await RunAsync();

        var manifest = Manifest();
        Assert.Equal(1, report.Failed);
        Assert.Equal(PartitionStatus.Failed, manifest.Months["2019-04"].Status);
        Assert.Contains("500", manifest.Months["2019-04"].Error, StringComparison.Ordinal);
        Assert.Equal(PartitionStatus.Complete, manifest.Months["2019-03"].Status);
        Assert.Equal(PartitionStatus.Complete, manifest.Months["2019-05"].Status);
        Assert.False(File.Exists(Path.Combine(GameDir, "raw", "2019-04.jsonl")));
    }

    [Fact]
    public async Task Run_LeavesNoTemporaryFiles()
    {
        _steam.WithMonth("2019-03", ["a"]).WithFailingMonth("2019-04");

        await RunAsync();

        Assert.Empty(Directory.GetFiles(GameDir, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Run_Resume_SkipsCompleteMonths_RetriesFailed_AndAlwaysRecollectsTheOpenMonth()
    {
        _steam.WithMonth("2019-03", ["a"]).WithFailingMonth("2019-04").WithMonth("2019-05", ["b"]).WithMonth("2019-06", ["c"]);
        await RunAsync();

        _steam.WithMonth("2019-04", ["fixed"]);
        _steam.Calls.Clear();
        var second = await RunAsync();

        var months = _steam.Calls.Select(c => c.Month).Distinct().Order().ToList();
        Assert.Equal(["2019-04", "2019-06"], months);
        Assert.Equal(2, second.Skipped);
        Assert.Equal(["fixed"], ReadIds("2019-04"));
    }

    [Fact]
    public async Task Run_TheCurrentMonthIsMarkedOpen_NotComplete()
    {
        _steam.WithMonth("2019-06", ["new"]);

        await RunAsync();

        Assert.Equal(PartitionStatus.Open, Manifest().Months["2019-06"].Status);
    }

    [Fact]
    public async Task Run_WritesTheMonthlySeriesFromTheFirstPageOfEachMonth()
    {
        _steam.WithMonth("2019-03", ["a", "b", "c"]).WithMonth("2019-04", ["d", "e"]);

        await RunAsync();

        var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(GameDir, "monthly.json"))).RootElement;
        var series = file.GetProperty("months");
        Assert.Equal(_time.GetUtcNow(), file.GetProperty("asOf").GetDateTimeOffset());
        Assert.Equal("2019-03", series[0].GetProperty("month").GetString());
        Assert.Equal(2, series[0].GetProperty("positive").GetInt32());
        Assert.Equal(1, series[0].GetProperty("negative").GetInt32());
        Assert.Equal(4, series.GetArrayLength());   // March to June, empty months included
        Assert.False(series[0].GetProperty("partial").GetBoolean());
        Assert.True(series[3].GetProperty("partial").GetBoolean());   // June is the open month
    }

    [Fact]
    public async Task Run_NeverStoresTheAuthorSteamId()
    {
        _steam.WithMonth("2019-04", ["a"]);

        await RunAsync();

        var line = File.ReadAllLines(Path.Combine(GameDir, "raw", "2019-04.jsonl"))[0];
        Assert.DoesNotContain("steamid", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("author", line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Run_StopsAPageLoopThatReturnsOnlyDuplicates()
    {
        _steam.WithDuplicateLoop("2019-04");

        await RunAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(2, Manifest().Months["2019-04"].Pages);   // second page added nothing new
        Assert.Equal(["dup"], ReadIds("2019-04"));
    }

    [Fact]
    public async Task Run_AClosedMonthFarBelowSteamsCount_IsFailed_AndCollectedAgainNextRun()
    {
        _steam.WithMonth("2019-04", expectedTotal: 2500, ["a", "b"]);

        var first = await RunAsync();

        var april = Manifest().Months["2019-04"];
        Assert.Equal(PartitionStatus.Failed, april.Status);
        Assert.Contains("Incomplete", april.Error, StringComparison.Ordinal);
        Assert.Equal(1, first.Failed);

        _steam.Calls.Clear();
        await RunAsync();
        Assert.Contains(_steam.Calls, c => c.Month == "2019-04");
    }

    [Fact]
    public async Task Run_ASmallGapAgainstSteamsCount_IsStillComplete()
    {
        _steam.WithMonth("2019-04", expectedTotal: 3, ["a", "b"]);   // off by one, like real Steam data

        await RunAsync();

        Assert.Equal(PartitionStatus.Complete, Manifest().Months["2019-04"].Status);
    }

    [Fact]
    public async Task Run_RecollectsAMonthMarkedCompleteWhoseFileIsMissing()
    {
        _steam.WithMonth("2019-04", ["a"]);
        await RunAsync();
        File.Delete(Path.Combine(GameDir, "raw", "2019-04.jsonl"));

        _steam.Calls.Clear();
        await RunAsync();

        Assert.Contains(_steam.Calls, c => c.Month == "2019-04");
        Assert.Equal(["a"], ReadIds("2019-04"));
    }

    [Fact]
    public async Task Run_WhenTheOpenMonthCloses_ItIsCollectedOnceMoreAndBecomesComplete()
    {
        _steam.WithMonth("2019-06", ["a"]);
        await RunAsync();
        Assert.Equal(PartitionStatus.Open, Manifest().Months["2019-06"].Status);

        _time.SetUtcNow(new DateTimeOffset(2019, 7, 2, 0, 0, 0, TimeSpan.Zero));
        _steam.WithMonth("2019-06", ["a", "late"]);
        await RunAsync();

        Assert.Equal(PartitionStatus.Complete, Manifest().Months["2019-06"].Status);
        Assert.Equal(PartitionStatus.Open, Manifest().Months["2019-07"].Status);
        Assert.Equal(["a", "late"], ReadIds("2019-06"));
    }

    [Fact]
    public async Task Run_AFailedMonthWithNoEarlierCounts_DoesNotWriteASeriesWithAGap()
    {
        _steam.WithMonth("2019-03", ["a"]).WithFailingMonth("2019-04").WithMonth("2019-05", ["b"]);

        await RunAsync();

        Assert.False(File.Exists(Path.Combine(GameDir, "monthly.json")));
    }

    [Fact]
    public async Task Run_AFailedRerunOfTheOpenMonth_KeepsThePreviousSeriesFileUnchanged()
    {
        _steam.WithMonth("2019-06", ["a", "b"]);
        await RunAsync();
        var monthlyPath = Path.Combine(GameDir, "monthly.json");
        var before = File.ReadAllText(monthlyPath);

        _steam.WithFailingMonth("2019-06");
        await RunAsync();

        var june = Manifest().Months["2019-06"];
        Assert.Equal(PartitionStatus.Failed, june.Status);
        Assert.Equal(1, june.Positive);

        // Same bytes: June keeps its earlier counts *and* its earlier asOf and partial flag, so the
        // chart never shows a few days of June as a complete month.
        Assert.Equal(before, File.ReadAllText(monthlyPath));
    }

    [Fact]
    public async Task Run_Cancelled_LeavesNoTemporaryFilesAndAReadableManifest()
    {
        _steam.WithMonth("2019-03", ["a"]).WithMonth("2019-04", ["b"], ["c"], ["d"]);
        _steam.Latency = TimeSpan.FromMilliseconds(100);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(250));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(parallelism: 1, cancellationToken: cancellation.Token));

        Assert.Empty(Directory.GetFiles(GameDir, "*.tmp", SearchOption.AllDirectories));
        if (File.Exists(Path.Combine(GameDir, "manifest.json")))
        {
            Assert.NotNull(Manifest());
        }
    }

    [Fact]
    public async Task Run_IgnoresACorruptManifest_AndRebuildsIt()
    {
        Directory.CreateDirectory(GameDir);
        await File.WriteAllTextAsync(Path.Combine(GameDir, "manifest.json"), "{ not json", TestContext.Current.CancellationToken);
        _steam.WithMonth("2019-04", ["a"]);

        var report = await RunAsync();

        Assert.Equal(0, report.Failed);
        Assert.Equal(PartitionStatus.Complete, Manifest().Months["2019-04"].Status);
    }

    [Fact]
    public async Task Run_ATruncatedRecollection_NeverOverwritesAGoodFile()
    {
        _steam.WithMonth("2019-04", ["a", "b", "c", "d", "e", "f", "g", "h", "i", "j"]);
        await RunAsync();

        // The manifest is rebuilt (e.g. it was corrupt), so April is collected again, and this
        // time Steam ends the cursor early.
        File.Delete(Path.Combine(GameDir, "manifest.json"));
        _steam.WithMonth("2019-04", expectedTotal: 2500, ["a"]);
        await RunAsync();

        Assert.Equal(PartitionStatus.Failed, Manifest().Months["2019-04"].Status);
        Assert.Equal(10, ReadIds("2019-04").Length);   // the good file is still there
    }
}
