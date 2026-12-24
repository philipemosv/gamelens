using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.Extensions.Logging;

namespace GameLens.Pipeline;

/// <summary>
/// Public status of a game's analysis, polled by open pages through CloudFront
/// (data/status/{appId}.json, cached 5 s). A projection of the database: written only after a
/// transition succeeded there, so polling never wakes the database (D-043).
/// </summary>
public sealed record PublicStatus(
    int SchemaVersion,
    uint AppId,
    [property: JsonConverter(typeof(LowerCaseJobState))] JobState State,
    DateTimeOffset UpdatedAt);

/// <summary>"queued", "collecting"...: the same names as in the database.</summary>
public sealed class LowerCaseJobState() : JsonStringEnumConverter<JobState>(JsonNamingPolicy.CamelCase);

/// <summary>
/// Moves a job in the database, then publishes its status file. Also the one place where a job's
/// outcome is counted (D-049): the database refuses a second move to ready or failed, so a
/// redelivered message, a give-up after a failure, or a late duplicate never counts twice.
/// </summary>
public sealed partial class JobProgress(IJobStore jobs, IObjectStore site, TimeProvider time, ILogger<JobProgress> logger, IMetrics? metrics = null)
{
    public const int StatusSchemaVersion = 1;

    /// <returns>False when the database refused the transition; the status file is then left as it is.</returns>
    public async Task<bool> MoveAsync(string requestId, uint appId, JobState to, string detail, CancellationToken cancellationToken)
    {
        if (await jobs.MoveAsync(requestId, to, detail, cancellationToken).ConfigureAwait(false) is not { } age)
        {
            // A job created by an older CLI, a late duplicate, or one expired meanwhile: the work
            // itself goes on (a report may still be published), only the job row is not touched.
            LogNotMoved(requestId, JobStates.Name(to));
            return false;
        }

        if (to == JobState.Ready)
        {
            metrics?.Emit([new(MetricNames.AnalysisWaitSeconds, age.TotalSeconds, MetricUnit.Seconds)], requestId, appId);
        }
        else if (to == JobState.Failed)
        {
            metrics?.Emit([new(MetricNames.JobsFailed, 1, MetricUnit.Count)], requestId, appId);
        }

        await PublishBestEffortAsync(requestId, appId, to, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// The database already moved, so throwing here would retry the message and repeat finished
    /// (possibly paid) work. Retried a few times, then logged as an error (alarm); the page treats
    /// an active status older than the stale limit as failed, so a game is never locked for good.
    /// </summary>
    private async Task PublishBestEffortAsync(string requestId, uint appId, JobState state, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await PublishAsync(appId, state, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && attempt < PublishAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), time, cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // See the summary: logged, never rethrown.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogNotPublished(ex, requestId, JobStates.Name(state));
                return;
            }
        }
    }

    public const int PublishAttempts = 3;

    [LoggerMessage(Level = LogLevel.Error, Message = "Request {RequestId}: job moved to {State} but its status file was not written")]
    private partial void LogNotPublished(Exception exception, string requestId, string state);

    public Task PublishAsync(uint appId, JobState state, CancellationToken cancellationToken) =>
        site.PutAsync(StorageKeys.SiteStatus(appId),
            PipelineJson.Serialize(new PublicStatus(StatusSchemaVersion, appId, state, time.GetUtcNow()), PipelineJson.Context.PublicStatus),
            StorageKeys.StatusJson, cancellationToken);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Request {RequestId}: job not moved to {State} (not in an allowed state); status file unchanged")]
    private partial void LogNotMoved(string requestId, string state);
}
