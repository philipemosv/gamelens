using System.Text.Json;

using GameLens.Core.Analysis;
using GameLens.Core.Games;
using GameLens.Core.Reviews;
using GameLens.Core.Steam;
using GameLens.Publishing;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace GameLens.Pipeline.Tests;

public sealed class JobTests
{
    private const string RequestId = CollectTests.RequestId;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 23, 18, 30, 0, TimeSpan.Zero));
    private readonly FakeJobStore _jobs = new();
    private readonly InMemoryObjectStore _site = new();
    private readonly InMemoryObjectStore _data = new();
    private readonly FakeCollectSender _collect = new();

    private readonly FakeMetrics _metrics = new();

    private JobProgress Progress() => new(_jobs, _site, _time, NullLogger<JobProgress>.Instance, _metrics);

    private StageRunner Runner() => new(_data, StageRunner.IsKnownTerminal, _time, NullLogger<StageRunner>.Instance, Progress());

    private AnalysisRequests Requests() =>
        new(_site, _jobs, Progress(), _collect, new RequestOptions(), _time, NullLogger<AnalysisRequests>.Instance, new SpendCaps(), _metrics);

    private PublicStatus? Status(uint appId) =>
        _site.Objects.TryGetValue(StorageKeys.SiteStatus(appId), out var o) ? JsonSerializer.Deserialize(o.Content, PipelineJson.Context.PublicStatus) : null;

    private void PublishReport(uint appId, DateTimeOffset asOf)
    {
        var game = new Game("Celeste", new SteamAppId(appId), new DateOnly(2018, 1, 25), new DateOnly(2018, 1, 25));
        var report = ReportBuilder.Build(game, new MonthlySeries(asOf, [new MonthlyScore("2026-12", 10, 2, Partial: true)]));
        _site.Objects[StorageKeys.SiteReport(appId)] = (ContractJson.Serialize(report), "\"1\"", StorageKeys.PublicJson);
    }

    [Theory]
    [InlineData(JobState.Collecting, new[] { JobState.Queued, JobState.Collecting })]
    [InlineData(JobState.Analyzing, new[] { JobState.Queued, JobState.Collecting, JobState.Analyzing })]
    [InlineData(JobState.Ready, new[] { JobState.Queued, JobState.Collecting, JobState.Analyzing })]
    [InlineData(JobState.Failed, new[] { JobState.Queued, JobState.Collecting, JobState.Analyzing })]
    public void AllowedFrom_NeverBackwardsNorOutOfAFinalState(JobState target, JobState[] expected)
    {
        Assert.Equal(expected, JobStates.AllowedFrom(target));
    }

    [Fact]
    public void AllowedFrom_Queued_IsNeverATarget()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => JobStates.AllowedFrom(JobState.Queued));
    }

    [Fact]
    public void Parse_Expired_ReadsAsFailed()
    {
        Assert.Equal(JobState.Failed, JobStates.Parse("expired"));
    }

    [Fact]
    public async Task Move_Allowed_PublishesALowerCaseStatusCachedFiveSeconds()
    {
        _jobs.Jobs[RequestId] = JobState.Queued;

        Assert.True(await Progress().MoveAsync(RequestId, 504230, JobState.Collecting, "", Token));

        var file = _site.Objects[StorageKeys.SiteStatus(504230)];
        Assert.Equal("public, max-age=5", file.Headers.CacheControl);
        Assert.Contains("\"state\":\"collecting\"", System.Text.Encoding.UTF8.GetString(file.Content), StringComparison.Ordinal);
    }

    private async Task<T> Advancing<T>(Task<T> task)
    {
        while (!task.IsCompleted)
        {
            await Task.Delay(1, Token);
            _time.Advance(TimeSpan.FromSeconds(1));
        }

        return await task;
    }

    [Fact]
    public async Task Move_StatusWriteFailsOnce_IsRetried()
    {
        _jobs.Jobs[RequestId] = JobState.Queued;
        _site.FailPuts = 1;

        Assert.True(await Advancing(Progress().MoveAsync(RequestId, 504230, JobState.Collecting, "", Token)));

        Assert.Equal(JobState.Collecting, Status(504230)!.State);
    }

    [Fact]
    public async Task Move_StatusWriteKeepsFailing_DoesNotThrow_SoFinishedWorkIsNotRepeated()
    {
        _jobs.Jobs[RequestId] = JobState.Analyzing;
        _site.FailPuts = JobProgress.PublishAttempts;

        Assert.True(await Advancing(Progress().MoveAsync(RequestId, 504230, JobState.Ready, "", Token)));

        Assert.Equal(JobState.Ready, _jobs.Jobs[RequestId]);
        Assert.Null(Status(504230));
    }

    [Fact]
    public async Task Request_DatabaseCallFails_ClosesTheJobItMayHaveCreated()
    {
        _jobs.Failure = new TimeoutException("answer lost");

        await Assert.ThrowsAsync<TimeoutException>(() => Requests().RequestAsync(504230, Token));

        Assert.Equal(JobState.Failed, Assert.Single(_jobs.Moves).Target);
    }

    [Fact]
    public async Task Request_RetriedCallSeesItsOwnJob_StillQueuesIt()
    {
        _jobs.Answer = new AnalysisRequestResult(RequestOutcome.Existing, RequestId, JobState.Queued, "Celeste");
        var requests = new AnalysisRequests(_site, new OwnJobStore(_jobs), Progress(), _collect, new RequestOptions(), _time, NullLogger<AnalysisRequests>.Instance);

        var reply = await requests.RequestAsync(504230, Token);

        Assert.Equal(new RequestReply(202, "queued"), reply);
        Assert.Single(_collect.Sent);
    }

    /// <summary>Answers "existing" with the caller's own request id, as after an SDK retry of a committed call.</summary>
    private sealed class OwnJobStore(FakeJobStore inner) : IJobStore
    {
        public Task<AnalysisRequestResult> RequestAnalysisAsync(
            uint appId, string requestId, Requester requester, string? fallbackName, RequestLimits limits, CancellationToken cancellationToken) =>
            Task.FromResult(new AnalysisRequestResult(RequestOutcome.Existing, requestId, JobState.Queued, "Celeste"));

        public Task<TimeSpan?> MoveAsync(string requestId, JobState target, string detail, CancellationToken cancellationToken) =>
            inner.MoveAsync(requestId, target, detail, cancellationToken);
    }

    [Fact]
    public async Task Run_AnalyzeSucceeds_CountsTheVisitorsWaitOnce()
    {
        _jobs.Jobs[RequestId] = JobState.Collecting;
        _jobs.Age = TimeSpan.FromSeconds(140);

        await Runner().RunAsync(StageRunner.Analyze, RequestId, 504230, _ => Task.CompletedTask, Token);
        await Runner().RunAsync(StageRunner.Analyze, RequestId, 504230, _ => Task.CompletedTask, Token);   // redelivered

        Assert.Equal([140d], _metrics.Values(MetricNames.AnalysisWaitSeconds));
        Assert.Equal((RequestId, (uint?)504230), (_metrics.Emitted[0].RequestId, _metrics.Emitted[0].AppId));
    }

    [Fact]
    public async Task Move_ToFailed_CountsTheJobOnce_EvenWhenTheGiveUpFollows()
    {
        _jobs.Jobs[RequestId] = JobState.Analyzing;

        await Progress().MoveAsync(RequestId, 504230, JobState.Failed, "terminal", Token);
        await Progress().MoveAsync(RequestId, 504230, JobState.Failed, "Retries exhausted.", Token);

        Assert.Equal([1d], _metrics.Values(MetricNames.JobsFailed));
        Assert.Empty(_metrics.Values(MetricNames.AnalysisWaitSeconds));
    }

    [Fact]
    public async Task Move_ToAnActiveState_CountsNothing()
    {
        _jobs.Jobs[RequestId] = JobState.Queued;

        await Progress().MoveAsync(RequestId, 504230, JobState.Collecting, "", Token);

        Assert.Empty(_metrics.Emitted);
    }

    [Fact]
    public async Task Request_Created_CountsTheRequest_AndALimitCountsARefusal()
    {
        await Requests().RequestAsync(504230, Token);
        _jobs.Answer = new AnalysisRequestResult(RequestOutcome.DailySpendLimit);
        await Requests().RequestAsync(367520, Token);

        Assert.Equal([1d], _metrics.Values(MetricNames.AnalysesRequested));
        Assert.Equal([1d], _metrics.Values(MetricNames.RequestsRefused));
    }

    [Fact]
    public async Task Move_Refused_LeavesTheStatusFileAlone()
    {
        _jobs.Jobs[RequestId] = JobState.Ready;

        Assert.False(await Progress().MoveAsync(RequestId, 504230, JobState.Failed, "late", Token));

        Assert.Null(Status(504230));
    }

    [Fact]
    public async Task Run_AnalyzeSucceeds_MovesToAnalyzingThenReady()
    {
        _jobs.Jobs[RequestId] = JobState.Collecting;

        await Runner().RunAsync(StageRunner.Analyze, RequestId, 504230, _ => Task.CompletedTask, Token);

        Assert.Equal([JobState.Analyzing, JobState.Ready], _jobs.Moves.Select(m => m.Target));
        Assert.Equal(JobState.Ready, Status(504230)!.State);
    }

    [Fact]
    public async Task Run_CollectSucceeds_StaysCollectingUntilTheAnalysisStarts()
    {
        _jobs.Jobs[RequestId] = JobState.Queued;

        await Runner().RunAsync(StageRunner.Collect, RequestId, 504230, _ => Task.CompletedTask, Token);

        Assert.Equal(JobState.Collecting, _jobs.Jobs[RequestId]);
    }

    [Fact]
    public async Task Run_TerminalFailure_MovesToFailedWithTheReason()
    {
        _jobs.Jobs[RequestId] = JobState.Queued;

        await Runner().RunAsync(StageRunner.Collect, RequestId, 504230, _ => throw new TerminalPipelineException("No English reviews."), Token);

        Assert.Equal((JobState.Failed, "No English reviews."), (_jobs.Moves[^1].Target, _jobs.Moves[^1].Detail));
        Assert.Equal(JobState.Failed, Status(504230)!.State);
    }

    [Fact]
    public async Task Run_TransientFailure_LeavesTheJobRunningForTheRetry()
    {
        _jobs.Jobs[RequestId] = JobState.Queued;

        await Assert.ThrowsAsync<HttpRequestException>(() => Runner().RunAsync(StageRunner.Collect, RequestId, 504230,
            _ => throw new HttpRequestException("Steam is down"), Token));

        Assert.Equal(JobState.Collecting, _jobs.Jobs[RequestId]);
    }

    [Fact]
    public async Task Request_FreshReport_IsReadyWithoutTouchingTheDatabase()
    {
        PublishReport(504230, _time.GetUtcNow().AddDays(-29));

        var reply = await Requests().RequestAsync(504230, Token);

        Assert.Equal(new RequestReply(200, "ready"), reply);
        Assert.Equal(0, _jobs.Requests);
    }

    [Fact]
    public async Task Request_ReportOlderThan30Days_QueuesANewAnalysis()
    {
        PublishReport(504230, _time.GetUtcNow().AddDays(-31));

        var reply = await Requests().RequestAsync(504230, Token);

        Assert.Equal(new RequestReply(202, "queued"), reply);
        Assert.Single(_collect.Sent);
    }

    [Fact]
    public async Task Request_Created_PublishesQueuedThenSendsTheCatalogName()
    {
        var reply = await Requests().RequestAsync(504230, Token);

        Assert.Equal(new RequestReply(202, "queued"), reply);
        var sent = Assert.Single(_collect.Sent);
        Assert.Equal(("Celeste", 504230u, _time.GetUtcNow()), (sent.Name, sent.AppId, sent.RequestedAt));
        Assert.Equal(JobState.Queued, _jobs.Jobs[sent.RequestId]);
        Assert.Equal(JobState.Queued, Status(504230)!.State);
    }

    [Fact]
    public async Task Request_SendFails_ClosesTheJobAndAsksToRetryLater()
    {
        _collect.Failure = new HttpRequestException("SQS unreachable");

        var reply = await Requests().RequestAsync(504230, Token);

        Assert.Equal(new RequestReply(503, "unavailable", 30), reply);
        Assert.Equal(JobState.Failed, Assert.Single(_jobs.Jobs).Value);
        Assert.Equal(JobState.Failed, Status(504230)!.State);
    }

    [Fact]
    public async Task Request_ActiveJob_ReportsItsStateAndSendsNothing()
    {
        _jobs.Answer = new AnalysisRequestResult(RequestOutcome.Existing, RequestId, JobState.Analyzing, "Celeste");

        var reply = await Requests().RequestAsync(504230, Token);

        Assert.Equal(new RequestReply(202, "analyzing"), reply);
        Assert.Empty(_collect.Sent);
    }

    [Fact]
    public async Task Request_UnknownGame_Is404()
    {
        _jobs.Answer = new AnalysisRequestResult(RequestOutcome.UnknownGame);

        Assert.Equal(new RequestReply(404, "unknown-game"), await Requests().RequestAsync(7, Token));
    }

    [Fact]
    public async Task Request_DailyLimit_Is429UntilMidnightUtc()
    {
        _jobs.Answer = new AnalysisRequestResult(RequestOutcome.DailyLimit);

        var reply = await Requests().RequestAsync(504230, Token);

        Assert.Equal(new RequestReply(429, "daily-limit", (int)TimeSpan.FromHours(5.5).TotalSeconds), reply);
    }

    [Fact]
    public async Task Request_PassesTheSpendCapsInMicroDollars()
    {
        await Requests().RequestAsync(504230, Token);

        Assert.Equal((2_000_000L, 15_000_000L), (_jobs.LastLimits!.DailySpendMicroUsd, _jobs.LastLimits.MonthlySpendMicroUsd));
    }

    [Theory]
    [InlineData(RequestOutcome.DailySpendLimit, "daily-limit")]
    [InlineData(RequestOutcome.MonthlySpendLimit, "monthly-limit")]
    public async Task Request_SpendLimit_AnswersLikeTheCountLimit(RequestOutcome outcome, string state)
    {
        _jobs.Answer = new AnalysisRequestResult(outcome);

        var reply = await Requests().RequestAsync(504230, Token);

        Assert.Equal((429, state), (reply.HttpStatus, reply.State));
    }

    [Fact]
    public async Task Request_MonthlyLimit_Is429UntilTheNextMonth()
    {
        _jobs.Answer = new AnalysisRequestResult(RequestOutcome.MonthlyLimit);

        var reply = await Requests().RequestAsync(504230, Token);

        Assert.Equal(new RequestReply(429, "monthly-limit", (int)(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc) - _time.GetUtcNow().UtcDateTime).TotalSeconds), reply);
    }

    [Fact]
    public async Task Request_DatabaseResuming_Is503StartingRetryInFiveSeconds()
    {
        _jobs.Failure = new DatabaseStartingException("resuming");

        Assert.Equal(new RequestReply(503, "starting", 5), await Requests().RequestAsync(504230, Token));
    }
}
