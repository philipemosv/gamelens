using GameLens.Pipeline;

using Microsoft.Extensions.Logging.Abstractions;

using Npgsql;

namespace GameLens.Database.Tests;

/// <summary>The SQL rules on a real PostgreSQL (Docker). Run with GAMELENS_DB_TESTS=1; CI runs them in their own step.</summary>
[Trait("Category", "Integration")]
public sealed class PostgresTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly RequestLimits VisitorLimits = new(Daily: 2, Monthly: 3, StaleAfter: TimeSpan.FromHours(10));
    private static readonly RequestLimits OwnerLimits = new(null, null, TimeSpan.FromHours(10));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migrate_SecondRun_AppliesNothing()
    {
        var (db, source) = await fixture.NewDatabaseAsync();
        await using var _ = source;

        var again = await new Migrator(db, NullLogger<Migrator>.Instance).ApplyAsync(Token);

        Assert.Empty(again);
    }

    [Fact]
    public async Task RequestAnalysis_UnknownGame_CreatesNothing()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;

        var result = await jobs.RequestAnalysisAsync(10, NewId(), Requester.Visitor, null, VisitorLimits, Token);

        Assert.Equal(RequestOutcome.UnknownGame, result.Outcome);
        Assert.Equal(0L, await CountAsync(source, "SELECT count(*) FROM jobs"));
    }

    [Fact]
    public async Task RequestAnalysis_CatalogGame_CreatesQueuedJobWithCatalogName()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;
        var id = NewId();

        var result = await jobs.RequestAnalysisAsync(504230, id, Requester.Visitor, "ignored", VisitorLimits, Token);

        Assert.Equal(new AnalysisRequestResult(RequestOutcome.Created, id, JobState.Queued, "Celeste"), result);
        Assert.Equal(1L, await CountAsync(source, "SELECT analyses FROM usage_counters WHERE period LIKE 'day:%'"));
        Assert.Equal(1L, await CountAsync(source, "SELECT analyses FROM usage_counters WHERE period LIKE 'month:%'"));
    }

    [Fact]
    public async Task RequestAnalysis_ActiveJob_ReturnsItWithoutCounting()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;
        var first = NewId();
        await jobs.RequestAnalysisAsync(504230, first, Requester.Visitor, null, VisitorLimits, Token);
        await jobs.MoveAsync(first, JobState.Collecting, "", Token);

        var second = await jobs.RequestAnalysisAsync(504230, NewId(), Requester.Visitor, null, VisitorLimits, Token);

        Assert.Equal(new AnalysisRequestResult(RequestOutcome.Existing, first, JobState.Collecting, "Celeste"), second);
        Assert.Equal(1L, await CountAsync(source, "SELECT analyses FROM usage_counters WHERE period LIKE 'day:%'"));
    }

    [Fact]
    public async Task RequestAnalysis_DailyLimitReached_RefusesAndLeavesNoJob()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;
        await jobs.RequestAnalysisAsync(504230, NewId(), Requester.Visitor, null, VisitorLimits, Token);
        await jobs.RequestAnalysisAsync(367520, NewId(), Requester.Visitor, null, VisitorLimits, Token);

        var third = await jobs.RequestAnalysisAsync(1145360, NewId(), Requester.Visitor, null, VisitorLimits, Token);

        Assert.Equal(RequestOutcome.DailyLimit, third.Outcome);
        Assert.Equal(0L, await CountAsync(source, "SELECT count(*) FROM jobs WHERE app_id = 1145360"));
        Assert.Equal(2L, await CountAsync(source, "SELECT analyses FROM usage_counters WHERE period LIKE 'day:%'"));
    }

    [Fact]
    public async Task RequestAnalysis_MonthlyLimitReached_RollsBackTheDayCount()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;
        await ExecuteAsync(source, "INSERT INTO usage_counters VALUES ('month:' || to_char(now() AT TIME ZONE 'UTC', 'YYYY-MM'), 3)");

        var result = await jobs.RequestAnalysisAsync(504230, NewId(), Requester.Visitor, null, VisitorLimits, Token);

        Assert.Equal(RequestOutcome.MonthlyLimit, result.Outcome);
        Assert.Equal(0L, await CountAsync(source, "SELECT count(*) FROM jobs"));
        Assert.Equal(0L, await CountAsync(source, "SELECT count(*) FROM usage_counters WHERE period LIKE 'day:%'"));
    }

    [Fact]
    public async Task RequestAnalysis_Owner_IsCountedNeverCappedAndMayNameAnUnknownGame()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;
        await ExecuteAsync(source, "INSERT INTO usage_counters VALUES ('day:' || to_char(now() AT TIME ZONE 'UTC', 'YYYY-MM-DD'), 99)");

        var result = await jobs.RequestAnalysisAsync(999999, NewId(), Requester.Owner, "Brand New Game", OwnerLimits, Token);

        Assert.Equal(RequestOutcome.Created, result.Outcome);
        Assert.Equal("Brand New Game", result.Name);
        Assert.Equal(100L, await CountAsync(source, "SELECT analyses FROM usage_counters WHERE period LIKE 'day:%'"));
    }

    [Fact]
    public async Task RequestAnalysis_ConcurrentForOneGame_CreatesOneJob()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;
        var limits = VisitorLimits with { Daily = 100, Monthly = 100 };

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            jobs.RequestAnalysisAsync(504230, NewId(), Requester.Visitor, null, limits, Token)));

        Assert.Single(results, r => r.Outcome == RequestOutcome.Created);
        Assert.Equal(9, results.Count(r => r.Outcome == RequestOutcome.Existing));
        Assert.Single(results.Select(r => r.RequestId).Distinct());
        Assert.Equal(1L, await CountAsync(source, "SELECT analyses FROM usage_counters WHERE period LIKE 'day:%'"));
    }

    [Fact]
    public async Task RequestAnalysis_ConcurrentAtTheCap_NeverExceedsIt()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;
        var apps = Enumerable.Range(1, 12).Select(i => (uint)i).ToList();
        await new PostgresCatalogStore(jobs.Db).UpsertAsync([.. apps.Select(a => new CatalogGame(a, $"Game {a}", DateTimeOffset.UnixEpoch))], Token);

        var results = await Task.WhenAll(apps.Select(a => jobs.RequestAnalysisAsync(a, NewId(), Requester.Visitor, null, VisitorLimits, Token)));

        Assert.Equal(2, results.Count(r => r.Outcome == RequestOutcome.Created));
        Assert.Equal(2L, await CountAsync(source, "SELECT count(*) FROM jobs"));
        Assert.Equal(2L, await CountAsync(source, "SELECT analyses FROM usage_counters WHERE period LIKE 'day:%'"));
    }

    [Fact]
    public async Task RequestAnalysis_StaleActiveJob_IsExpiredAndReplaced()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;
        var old = NewId();
        await jobs.RequestAnalysisAsync(504230, old, Requester.Visitor, null, VisitorLimits, Token);
        await ExecuteAsync(source, "UPDATE jobs SET updated_at = now() - interval '11 hours'");

        var result = await jobs.RequestAnalysisAsync(504230, NewId(), Requester.Visitor, null, VisitorLimits, Token);

        Assert.Equal(RequestOutcome.Created, result.Outcome);
        Assert.Equal(1L, await CountAsync(source, $"SELECT count(*) FROM jobs WHERE request_id = '{old}' AND status = 'expired'"));
        Assert.Null(await jobs.MoveAsync(old, JobState.Collecting, "", Token));
    }

    [Fact]
    public async Task Move_OnlyFromAllowedStates()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;
        var id = NewId();
        await jobs.RequestAnalysisAsync(504230, id, Requester.Visitor, null, VisitorLimits, Token);

        Assert.NotNull(await jobs.MoveAsync(id, JobState.Collecting, "", Token));
        Assert.NotNull(await jobs.MoveAsync(id, JobState.Collecting, "", Token));
        Assert.NotNull(await jobs.MoveAsync(id, JobState.Analyzing, "", Token));
        Assert.Null(await jobs.MoveAsync(id, JobState.Collecting, "", Token));
        Assert.NotNull(await jobs.MoveAsync(id, JobState.Ready, "", Token));
        Assert.Null(await jobs.MoveAsync(id, JobState.Failed, "late", Token));
        Assert.Null(await jobs.MoveAsync(NewId(), JobState.Failed, "unknown", Token));
    }

    [Fact]
    public async Task Move_ReturnsTheJobsAgeSinceItsRequest()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;
        var id = NewId();
        await jobs.RequestAnalysisAsync(504230, id, Requester.Visitor, null, VisitorLimits, Token);
        await ExecuteAsync(source, $"UPDATE jobs SET created_at = now() - interval '95 seconds' WHERE request_id = '{id}'");

        var age = await jobs.MoveAsync(id, JobState.Failed, "test", Token);

        Assert.InRange(age!.Value.TotalSeconds, 95, 125);
    }

    [Fact]
    public async Task Embeddings_RoundTripAndFirstWriteWins()
    {
        var (db, source) = await fixture.NewDatabaseAsync();
        await using var _ = source;
        var store = new PostgresEmbeddingStore(db);
        var key = new string('a', 64);
        var vector = Enumerable.Range(0, 512).Select(i => (i - 256) / 300f).ToArray();
        var other = new float[512];

        await store.AddAsync([KeyValuePair.Create(key, vector)], Token);
        await store.AddAsync([KeyValuePair.Create(key, other)], Token);
        var found = await store.GetAsync([key, new string('b', 64)], Token);

        Assert.Equal(vector, Assert.Single(found).Value);
    }

    [Fact]
    public async Task Catalog_Upsert_RewritesOnlyChangedRows()
    {
        var (db, source) = await fixture.NewDatabaseAsync();
        await using var _ = source;
        var store = new PostgresCatalogStore(db);
        var at = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        await store.UpsertAsync([new(1, "One", at), new(2, "Two", at)], Token);

        var changed = await store.UpsertAsync([new(1, "One", at), new(2, "Two (Remastered)", at), new(3, "Three", at)], Token);

        Assert.Equal(2, changed);
        Assert.Equal(1L, await CountAsync(source, "SELECT count(*) FROM games WHERE name = 'Two (Remastered)'"));
    }

    private static readonly RequestLimits SpendCapped = VisitorLimits with { DailySpendMicroUsd = 2_000_000, MonthlySpendMicroUsd = 15_000_000 };

    [Fact]
    public async Task RequestAnalysis_DailySpendCapReached_RefusesAndLeavesNoJobOrCount()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;
        await new PostgresSpendLedger(jobs.Db).RecordAsync(NewId(), NewId(), new(0, 0, 0, 0, 2_000_000), Token);

        var result = await jobs.RequestAnalysisAsync(504230, NewId(), Requester.Visitor, null, SpendCapped, Token);

        Assert.Equal(RequestOutcome.DailySpendLimit, result.Outcome);
        Assert.Equal(0L, await CountAsync(source, "SELECT count(*) FROM jobs"));
        Assert.Equal(0L, await CountAsync(source, "SELECT count(*) FROM usage_counters"));
    }

    [Fact]
    public async Task RequestAnalysis_MonthlySpendCapReached_Refuses()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;
        await new PostgresSpendLedger(jobs.Db).RecordAsync(NewId(), NewId(), new(0, 0, 0, 0, 1_000_000), Token);

        var result = await jobs.RequestAnalysisAsync(504230, NewId(), Requester.Visitor, null,
            SpendCapped with { MonthlySpendMicroUsd = 1_000_000 }, Token);

        Assert.Equal(RequestOutcome.MonthlySpendLimit, result.Outcome);
    }

    [Fact]
    public async Task RequestAnalysis_OverTheSpendCap_StillShowsAnActiveJob()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;
        var running = NewId();
        await jobs.RequestAnalysisAsync(504230, running, Requester.Visitor, null, SpendCapped, Token);
        await new PostgresSpendLedger(jobs.Db).RecordAsync(NewId(), running, new(0, 0, 0, 0, 5_000_000), Token);

        var result = await jobs.RequestAnalysisAsync(504230, NewId(), Requester.Visitor, null, SpendCapped, Token);

        Assert.Equal(RequestOutcome.Existing, result.Outcome);
        Assert.Equal(running, result.RequestId);
    }

    [Fact]
    public async Task RequestAnalysis_OwnerOverTheSpendCap_IsNeverRefused()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;
        await new PostgresSpendLedger(jobs.Db).RecordAsync(NewId(), NewId(), new(0, 0, 0, 0, 50_000_000), Token);

        var result = await jobs.RequestAnalysisAsync(504230, NewId(), Requester.Owner, null, OwnerLimits, Token);

        Assert.Equal(RequestOutcome.Created, result.Outcome);
    }

    [Fact]
    public async Task RequestAnalysis_OnlyVersion2IsLeft()
    {
        var (_, source) = await JobsAsync();
        await using var __ = source;

        Assert.Equal(1L, await CountAsync(source, "SELECT count(*) FROM pg_proc WHERE proname = 'request_analysis'"));
        Assert.Equal(1L, await CountAsync(source, "SELECT count(*) FROM pg_proc WHERE proname = 'request_analysis' AND pronargs = 9"));
    }

    [Fact]
    public async Task Spend_SameEntryTwice_CountsOnce_AndTotalsSayWhoAsked()
    {
        var (jobs, source) = await JobsAsync();
        await using var _ = source;
        var ledger = new PostgresSpendLedger(jobs.Db);
        var owner = NewId();
        await jobs.RequestAnalysisAsync(504230, owner, Requester.Owner, null, OwnerLimits, Token);
        var entry = NewId();

        await ledger.RecordAsync(entry, owner, new(10, 20, 30, 40, 1_234), Token);
        await ledger.RecordAsync(entry, owner, new(10, 20, 30, 40, 1_234), Token);
        await ledger.RecordAsync(NewId(), owner, new(0, 0, 0, 0, 766), Token);

        Assert.Equal(new SpendTotals(2_000, 2_000, OwnerJob: true), await ledger.TotalsAsync(owner, Token));
        Assert.False((await ledger.TotalsAsync(NewId(), Token)).OwnerJob);
    }

    private async Task<(Jobs Store, NpgsqlDataSource Source)> JobsAsync()
    {
        var (db, source) = await fixture.NewDatabaseAsync();
        var at = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        await new PostgresCatalogStore(db).UpsertAsync([new(504230, "Celeste", at), new(367520, "Hollow Knight", at), new(1145360, "Hades", at)], Token);
        return (new Jobs(db), source);
    }

    private static string NewId() => Guid.NewGuid().ToString("D");

    private static async Task<long> CountAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Token) ?? 0L, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Token);
    }

    /// <summary>The store plus its connection, for tests that also need the catalog.</summary>
    private sealed class Jobs(NpgsqlDataApi db) : IJobStore
    {
        private readonly PostgresJobStore _store = new(db);

        public NpgsqlDataApi Db => db;

        public Task<AnalysisRequestResult> RequestAnalysisAsync(
            uint appId, string requestId, Requester requester, string? fallbackName, RequestLimits limits, CancellationToken cancellationToken) =>
            _store.RequestAnalysisAsync(appId, requestId, requester, fallbackName, limits, cancellationToken);

        public Task<TimeSpan?> MoveAsync(string requestId, JobState target, string detail, CancellationToken cancellationToken) =>
            _store.MoveAsync(requestId, target, detail, cancellationToken);
    }
}
