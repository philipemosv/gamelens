using GameLens.Publishing;

using Microsoft.Extensions.Logging;

namespace GameLens.Pipeline;

public interface ICollectSender
{
    Task SendAsync(CollectRequest request, CancellationToken cancellationToken);
}

public sealed class RequestOptions
{
    public const string SectionName = "Requests";

    /// <summary>A report younger than this is shown as it is, never analysed again on request.</summary>
    public TimeSpan FreshFor { get; set; } = TimeSpan.FromDays(30);

    /// <summary>New analyses per UTC day from visitors. Worst case per analysis: Pipeline:MaxUsdPerRun.</summary>
    public int DailyLimit { get; set; } = 15;

    /// <summary>New analyses per UTC month from visitors.</summary>
    public int MonthlyLimit { get; set; } = 150;

    /// <summary>
    /// An active job not updated for this long is expired. Longer than every retry of both queues:
    /// collect 60 min × 5 receives + analyze 90 min × 3 receives = 9.5 h.
    /// </summary>
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromHours(10);
}

/// <summary>What the API answers. <paramref name="State"/> is a job state or one of the reasons below.</summary>
public sealed record RequestReply(int HttpStatus, string State, int? RetryAfterSeconds = null)
{
    public const string Starting = "starting";
    public const string UnknownGame = "unknown-game";
    public const string DailyLimit = "daily-limit";
    public const string MonthlyLimit = "monthly-limit";
    public const string Unavailable = "unavailable";
}

/// <summary>
/// "Analyse this game", from a visitor (D-043). Order matters, cheapest first:
/// 1. a fresh report in S3 → ready (the database is not touched, so it stays asleep);
/// 2. one database call creates the job and counts it, or says why not;
/// 3. status file "queued", then the collect message. If either fails the job is closed as failed.
/// No outbox: a poller would keep the database awake. A job stuck queued expires after <see cref="RequestOptions.StaleAfter"/>.
/// </summary>
public sealed partial class AnalysisRequests(
    IObjectStore site,
    IJobStore jobs,
    JobProgress progress,
    ICollectSender collect,
    RequestOptions options,
    TimeProvider time,
    ILogger<AnalysisRequests> logger,
    SpendCaps? spendCaps = null,
    IMetrics? metrics = null)
{
    public async Task<RequestReply> RequestAsync(uint appId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (await IsFreshAsync(appId, now, cancellationToken).ConfigureAwait(false))
        {
            return new RequestReply(200, JobStates.Name(JobState.Ready));
        }

        var requestId = Guid.NewGuid().ToString("D");
        AnalysisRequestResult result;
        try
        {
            result = await jobs.RequestAnalysisAsync(appId, requestId, Requester.Visitor, fallbackName: null,
                new RequestLimits(options.DailyLimit, options.MonthlyLimit, options.StaleAfter, spendCaps?.DailyMicroUsd, spendCaps?.MonthlyMicroUsd),
                cancellationToken).ConfigureAwait(false);
        }
        catch (DatabaseStartingException)
        {
            // The call itself woke the database: the page retries in a few seconds.
            return new RequestReply(503, RequestReply.Starting, RetryAfterSeconds: 5);
        }
        catch (Exception)
        {
            // The server may have committed the job before the answer was lost (deadline, network):
            // close it, or the game would answer "queued" with nothing queued until it expires.
            // A no-op when the job was never created.
            await CloseAsync(requestId, appId).ConfigureAwait(false);
            throw;
        }

        if (result.Outcome == RequestOutcome.Existing && result.RequestId == requestId)
        {
            // The SDK retried a call whose answer was lost: the existing job is this request's own.
            result = result with { Outcome = RequestOutcome.Created };
        }

        switch (result.Outcome)
        {
            case RequestOutcome.UnknownGame:
                return new RequestReply(404, RequestReply.UnknownGame);
            // Spend caps answer like the count caps (the site needs nothing new), but are logged apart (D-048).
            case RequestOutcome.DailyLimit or RequestOutcome.DailySpendLimit:
                LogLimit(appId, result.Outcome == RequestOutcome.DailySpendLimit ? "daily-spend-limit" : RequestReply.DailyLimit);
                metrics?.Emit([new(MetricNames.RequestsRefused, 1, MetricUnit.Count)], appId: appId);
                return new RequestReply(429, RequestReply.DailyLimit, SecondsUntil(now.UtcDateTime.Date.AddDays(1), now));
            case RequestOutcome.MonthlyLimit or RequestOutcome.MonthlySpendLimit:
                LogLimit(appId, result.Outcome == RequestOutcome.MonthlySpendLimit ? "monthly-spend-limit" : RequestReply.MonthlyLimit);
                metrics?.Emit([new(MetricNames.RequestsRefused, 1, MetricUnit.Count)], appId: appId);
                var month = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1);
                return new RequestReply(429, RequestReply.MonthlyLimit, SecondsUntil(month, now));
            case RequestOutcome.Existing:
                return new RequestReply(202, JobStates.Name(result.State ?? JobState.Queued));
            case RequestOutcome.Created:
                break;
            default:
                throw new InvalidDataException($"Unknown outcome {result.Outcome}.");
        }

        try
        {
            await progress.PublishAsync(appId, JobState.Queued, cancellationToken).ConfigureAwait(false);
            var name = result.Name ?? throw new InvalidDataException("A created job has no name.");
            await collect.SendAsync(new CollectRequest(Messages.Schema, requestId, appId, name, now), cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Any failure leaves a job nobody will run: close it, so the game is not blocked until it expires.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogNotQueued(requestId, ex.GetType().Name, ex.Message);
            await CloseAsync(requestId, appId).ConfigureAwait(false);
            return new RequestReply(503, RequestReply.Unavailable, RetryAfterSeconds: 30);
        }

        LogQueued(requestId, appId);
        metrics?.Emit([new(MetricNames.AnalysesRequested, 1, MetricUnit.Count)], requestId, appId);
        return new RequestReply(202, JobStates.Name(JobState.Queued));
    }

    private async Task<bool> IsFreshAsync(uint appId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var report = await site.GetAsync(StorageKeys.SiteReport(appId), cancellationToken).ConfigureAwait(false);
        if (report is null)
        {
            return false;
        }

        try
        {
            return now - ContractJson.ReadReport(new MemoryStream(report.Content)).AsOf < options.FreshFor;
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        {
            // An unreadable report is replaced by a new analysis.
            return false;
        }
    }

    private async Task CloseAsync(string requestId, uint appId)
    {
        try
        {
            await progress.MoveAsync(requestId, appId, JobState.Failed, "Could not be queued.", CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Best effort: if this fails too, the job expires on its own.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogNotClosed(requestId, ex.GetType().Name, ex.Message);
        }
    }

    private static int SecondsUntil(DateTime utc, DateTimeOffset now) => Math.Max(1, (int)Math.Ceiling((utc - now.UtcDateTime).TotalSeconds));

    [LoggerMessage(Level = LogLevel.Information, Message = "Request {RequestId}: app {AppId} queued")]
    private partial void LogQueued(string requestId, uint appId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "App {AppId}: request refused, {Limit} reached")]
    private partial void LogLimit(uint appId, string limit);

    [LoggerMessage(Level = LogLevel.Error, Message = "Request {RequestId}: created but not queued ({Type}: {Reason}); closing it")]
    private partial void LogNotQueued(string requestId, string type, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Request {RequestId}: could not be closed either ({Type}: {Reason}); it will expire")]
    private partial void LogNotClosed(string requestId, string type, string reason);
}
