using GameLens.Analysis;
using GameLens.Publishing;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace GameLens.Pipeline.Tests;

public sealed class AnalyzeTests : IDisposable
{
    private const string RequestId = CollectTests.RequestId;
    private readonly string _work = Path.Combine(Path.GetTempPath(), "gamelens-pipeline-" + Guid.NewGuid().ToString("N"));
    private readonly InMemoryObjectStore _data = new();
    private readonly InMemoryObjectStore _site = new();
    private readonly FakeAnalysis.Embeddings _embeddings = new();
    private readonly PipelineOptions _options = new();
    private readonly AnalyzerOptions _analyzerOptions = new()
    {
        Clusters = 4,
        ThemesPerPolarity = 3,
        StartMonths = 12,
        MinPerPolarity = 50,
        MaxPerPolarity = 200,
        Seed = 1,
        EmbeddingRequestsPerSecond = 10_000,
        EmbeddingConcurrency = 1,
    };

    public void Dispose()
    {
        if (Directory.Exists(_work))
        {
            Directory.Delete(_work, recursive: true);
        }
    }

    private static AnalyzeRequest Request() => new(Messages.Schema, RequestId, 42);

    private async Task SnapshotAsync(int months = 24, int positive = 400, int negative = 100)
    {
        var steam = CollectTests.Steam(months, positive, negative);
        var game = CollectTests.GameFrom(months);
        var job = new CollectJob(_data, new FakeSender(), new GameResolver(steam, [game], _options),
            new SampleCollector(steam, _options, _analyzerOptions.Sample, NullLogger<SampleCollector>.Instance),
            new FakeTimeProvider(CollectTests.Now), NullLogger<CollectJob>.Instance);
        await job.HandleAsync(new CollectRequest(Messages.Schema, RequestId, 42, "Test Game", CollectTests.Now), TestContext.Current.CancellationToken);
    }

    private readonly FakeSpendLedger _ledger = new();
    private readonly FakeMetrics _metrics = new();
    private readonly SpendMeter _meter = new(new SpendPrices());

    private AnalyzeJob Job(IEmbeddingStore? store = null, bool withSpend = false)
    {
        IEmbeddingClient embeddings = withSpend ? new MeteredEmbeddingClient(_embeddings, _meter) : _embeddings;
        var analyzer = new ThemeAnalyzer(embeddings, new FakeAnalysis.Writer(), new FakeAnalysis.Classifier(), _analyzerOptions, NullLogger<ThemeAnalyzer>.Instance);
        var spend = withSpend ? new SpendRecorder(_meter, _ledger, new SpendCaps(), NullLogger<SpendRecorder>.Instance) : null;
        return new AnalyzeJob(_data, analyzer, new ReportPublisher(_site, _options, NullLogger<ReportPublisher>.Instance),
            _analyzerOptions, _options, writerAttempts: 1, _work, NullLogger<AnalyzeJob>.Instance, store, spend, _metrics);
    }

    [Fact]
    public async Task Analyze_RecordsWhatTheRunSpent_UnderItsRequest()
    {
        await SnapshotAsync();

        await Job(withSpend: true).HandleAsync(Request(), TestContext.Current.CancellationToken);

        Assert.NotEmpty(_ledger.Entries);
        Assert.All(_ledger.Entries, e => Assert.Equal(RequestId, e.RequestId));
        Assert.True(_ledger.Entries.Sum(e => e.Entry.EmbeddingTokens) > 0);
        Assert.Null(_meter.Drain());   // nothing left unrecorded
    }

    [Fact]
    public async Task Analyze_EmitsTheAttemptsCostAndEmbeddingReuse_AndARepublishEmitsNothing()
    {
        await SnapshotAsync();
        await Job(withSpend: true).HandleAsync(Request(), TestContext.Current.CancellationToken);
        var recorded = _ledger.Entries.Sum(e => e.Entry.MicroUsd) / 1_000_000d;

        await Job(withSpend: true).HandleAsync(Request(), TestContext.Current.CancellationToken);   // themes exist: publish only

        Assert.Equal([recorded], _metrics.Values(MetricNames.AnalysisCostUsd));
        Assert.Equal([0d], _metrics.Values(MetricNames.EmbeddingsReused));
        Assert.Equal([0d], _metrics.Values(MetricNames.AnswersRejected));
        Assert.All(_metrics.Emitted, e => Assert.Equal(RequestId, e.RequestId));
    }

    [Fact]
    public async Task Analyze_SecondRequestOfTheSameGame_ReusesEveryEmbedding()
    {
        await SnapshotAsync();
        await Job().HandleAsync(Request(), TestContext.Current.CancellationToken);
        _data.Objects.Remove(StorageKeys.Themes(42, RequestId), out _);

        await Job().HandleAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal([0d, 100d], _metrics.Values(MetricNames.EmbeddingsReused));
        Assert.Empty(_metrics.Values(MetricNames.AnalysisCostUsd));   // no meter, no cost line
    }

    [Fact]
    public async Task Analyze_OverTheDailySpendCap_IsTerminalAndPaysNothing()
    {
        await SnapshotAsync();
        _ledger.Totals = new SpendTotals(new SpendCaps().DailyMicroUsd, 0, OwnerJob: false);

        var ex = await Assert.ThrowsAsync<TerminalPipelineException>(() => Job(withSpend: true).HandleAsync(Request(), TestContext.Current.CancellationToken));

        Assert.Contains("Daily spend cap", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, _embeddings.Calls);
    }

    [Fact]
    public async Task Analyze_OverTheMonthlySpendCap_IsTerminal()
    {
        await SnapshotAsync();
        _ledger.Totals = new SpendTotals(0, new SpendCaps().MonthlyMicroUsd, OwnerJob: false);

        var ex = await Assert.ThrowsAsync<TerminalPipelineException>(() => Job(withSpend: true).HandleAsync(Request(), TestContext.Current.CancellationToken));

        Assert.Contains("Monthly spend cap", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analyze_OwnerJobOverTheSpendCap_StillRuns()
    {
        await SnapshotAsync();
        _ledger.Totals = new SpendTotals(long.MaxValue, long.MaxValue, OwnerJob: true);

        await Job(withSpend: true).HandleAsync(Request(), TestContext.Current.CancellationToken);

        Assert.True(_embeddings.Calls > 0);
    }

    [Fact]
    public async Task Analyze_SpendWriteFails_KeepsTheEntryWithItsIdAndRequest_AndTheNextFlushRecordsItOnce()
    {
        var recorder = new SpendRecorder(_meter, _ledger, new SpendCaps(), NullLogger<SpendRecorder>.Instance);
        _meter.AddEmbedding(1_000);
        _ledger.FailNext = true;

        await recorder.FlushAsync("request-a", final: true, TestContext.Current.CancellationToken);   // never throws
        _meter.AddEmbedding(2_000);
        await recorder.FlushAsync("request-b", final: false, TestContext.Current.CancellationToken);

        Assert.Equal(2, _ledger.Entries.Count);
        var first = _ledger.Entries.Single(e => e.Id == _ledger.FailedIds.Single());
        Assert.Equal(("request-a", 1_000L), (first.RequestId, first.Entry.EmbeddingTokens));
        Assert.Equal("request-b", _ledger.Entries.Single(e => e.Id != first.Id).RequestId);
    }

    [Fact]
    public async Task Analyze_DeadlineInTheMiddle_StillRecordsWhatWasPaid()
    {
        await SnapshotAsync();
        using var deadline = new CancellationTokenSource();
        _embeddings.AfterBatch = calls =>
        {
            if (calls == 3)
            {
                deadline.Cancel();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Job(withSpend: true).HandleAsync(Request(), deadline.Token));

        Assert.True(_ledger.Entries.Sum(e => e.Entry.EmbeddingTokens) > 0);
        Assert.Null(_meter.Drain());
    }

    [Fact]
    public async Task Analyze_WithEmbeddingStore_KeepsVectorsThere_AndASecondRequestPaysNothing()
    {
        var store = new InMemoryEmbeddingStore();
        await SnapshotAsync();
        await Job(store).HandleAsync(Request(), TestContext.Current.CancellationToken);
        var paid = _embeddings.Calls;
        _data.Objects.Clear();
        await SnapshotAsync();

        await Job(store).HandleAsync(Request(), TestContext.Current.CancellationToken);

        Assert.NotEmpty(store.Vectors);
        Assert.False(_data.Objects.ContainsKey(StorageKeys.Cache(42) + "embeddings.jsonl"));
        Assert.Equal(paid, _embeddings.Calls);
    }

    [Fact]
    public async Task Analyze_WithEmbeddingStore_MovesVectorsFromAnOldFileCacheIntoIt()
    {
        await SnapshotAsync();
        await Job().HandleAsync(Request(), TestContext.Current.CancellationToken);
        var paid = _embeddings.Calls;
        _data.Objects.Remove(StorageKeys.Themes(42, RequestId), out _);
        var store = new InMemoryEmbeddingStore();

        await Job(store).HandleAsync(Request(), TestContext.Current.CancellationToken);

        Assert.NotEmpty(store.Vectors);
        Assert.Equal(paid, _embeddings.Calls);
    }

    [Fact]
    public async Task Analyze_EmbeddingStoreDown_KeepsPaidVectorsInTheFileCache_ForTheNextRun()
    {
        var store = new InMemoryEmbeddingStore { Down = true };
        await SnapshotAsync();
        await Job(store).HandleAsync(Request(), TestContext.Current.CancellationToken);
        var paid = _embeddings.Calls;
        Assert.True(_data.Objects.ContainsKey(StorageKeys.Cache(42) + "embeddings.jsonl"));
        _data.Objects.Remove(StorageKeys.Themes(42, RequestId), out _);
        store.Down = false;

        await Job(store).HandleAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal(paid, _embeddings.Calls);
        Assert.NotEmpty(store.Vectors);
    }

    private ReportDocument PublishedReport() => ContractJson.ReadReport(new MemoryStream(_site.Read(StorageKeys.SiteReport(42))));

    [Fact]
    public async Task Analyze_CompleteSnapshot_PublishesThemesReportAndIndex()
    {
        await SnapshotAsync();

        await Job().HandleAsync(Request(), TestContext.Current.CancellationToken);

        var report = PublishedReport();
        Assert.NotNull(report.Analysis);
        Assert.Equal(["Topic 1", "Topic 2", "Topic 3"], report.Complaints.Select(t => t.Title).Order(StringComparer.Ordinal));
        Assert.Equal("public, max-age=60", _site.Objects[StorageKeys.SiteReport(42)].Headers.CacheControl);
        Assert.Equal("public, max-age=60", _site.Objects[StorageKeys.SiteIndex].Headers.CacheControl);
        Assert.Equal([42u], ContractJson.ReadIndex(new MemoryStream(_site.Read(StorageKeys.SiteIndex))).Games.Select(g => g.AppId));
        Assert.True(_data.Objects.ContainsKey(StorageKeys.Themes(42, RequestId)));
        Assert.True(_data.Objects.ContainsKey(StorageKeys.Cache(42) + "embeddings.jsonl"));
        Assert.False(Directory.Exists(Path.Combine(_work, RequestId)));
    }

    [Fact]
    public async Task Analyze_SameMessageTwice_PaysOnceAndPublishesAgain()
    {
        await SnapshotAsync();
        await Job().HandleAsync(Request(), TestContext.Current.CancellationToken);
        var calls = _embeddings.Calls;
        _site.Objects.Clear();

        await Job().HandleAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal(calls, _embeddings.Calls);
        Assert.NotNull(PublishedReport().Analysis);
    }

    [Fact]
    public async Task Analyze_DeadlineInTheMiddle_KeepsPaidEmbeddingsForTheRetry()
    {
        await SnapshotAsync();
        using var deadline = new CancellationTokenSource();
        _embeddings.AfterBatch = calls =>
        {
            if (calls == 3)
            {
                deadline.Cancel();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Job().HandleAsync(Request(), deadline.Token));
        Assert.True(_data.Objects.ContainsKey(StorageKeys.Cache(42) + "embeddings.jsonl"));
        Assert.False(_site.Objects.ContainsKey(StorageKeys.SiteReport(42)));

        _embeddings.AfterBatch = null;
        await Job().HandleAsync(Request(), TestContext.Current.CancellationToken);

        // 400 sampled reviews in batches of 50: 8 calls in all; the 3 paid before the deadline are not repeated.
        Assert.Equal(8, _embeddings.Calls);
        Assert.NotNull(PublishedReport().Analysis);
    }

    [Fact]
    public async Task Analyze_TooFewReviews_PublishesTheChartOnly()
    {
        await SnapshotAsync(months: 30, positive: 10, negative: 1);

        await Job().HandleAsync(Request(), TestContext.Current.CancellationToken);

        var report = PublishedReport();
        Assert.Null(report.Analysis);
        Assert.Equal(30, report.Monthly.Count);
        Assert.Equal(0, _embeddings.Calls);
    }

    [Fact]
    public async Task Analyze_EstimateOverTheCostCap_IsTerminalAndPaysNothing()
    {
        await SnapshotAsync();
        _options.MaxUsdPerRun = 0m;

        await Assert.ThrowsAsync<TerminalPipelineException>(() => Job().HandleAsync(Request(), TestContext.Current.CancellationToken));
        Assert.Equal(0, _embeddings.Calls);
        Assert.Empty(_site.Objects);
    }

    [Fact]
    public async Task Analyze_NoSnapshot_IsTerminal()
    {
        await Assert.ThrowsAsync<TerminalPipelineException>(() => Job().HandleAsync(Request(), TestContext.Current.CancellationToken));
    }
}
