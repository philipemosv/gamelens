namespace GameLens.Pipeline;

/// <summary>
/// Life of one analysis request (D-043). Stored in the database (the authority) and mirrored to a
/// public status file that open pages poll. Queued → Collecting → Analyzing → Ready, or Failed
/// from any active state. The database also has "expired": an active job that outlived every retry.
/// </summary>
public enum JobState
{
    Queued,
    Collecting,
    Analyzing,
    Ready,
    Failed,
}

public enum Requester
{
    /// <summary>Anyone on the site: capped per day and per month.</summary>
    Visitor,

    /// <summary>The owner's CLI: counted, never capped.</summary>
    Owner,
}

public enum RequestOutcome
{
    /// <summary>A new job was created; the caller must queue it.</summary>
    Created,

    /// <summary>The game already has an active job; nothing was created or counted.</summary>
    Existing,

    UnknownGame,
    DailyLimit,
    MonthlyLimit,

    /// <summary>Today's recorded spend reached the daily spend cap (D-048).</summary>
    DailySpendLimit,

    MonthlySpendLimit,
}

/// <param name="RequestId">Of the new or the existing job.</param>
/// <param name="Name">Display name from the catalog, never from the visitor.</param>
public sealed record AnalysisRequestResult(RequestOutcome Outcome, string? RequestId = null, JobState? State = null, string? Name = null);

/// <param name="Daily">Null: no cap (owner).</param>
/// <param name="StaleAfter">An active job not updated for this long is expired: longer than every retry of both queues.</param>
/// <param name="DailySpendMicroUsd">Spend caps in micro-dollars (D-048); null for the owner, like the count caps.</param>
public sealed record RequestLimits(int? Daily, int? Monthly, TimeSpan StaleAfter, long? DailySpendMicroUsd = null, long? MonthlySpendMicroUsd = null);

/// <summary>The jobs table. One call per method, each atomic on its own (no distributed transaction).</summary>
public interface IJobStore
{
    /// <summary>
    /// "One active job per game" and the caps, in one transaction: either a job is created and
    /// counted, or nothing changes.
    /// </summary>
    /// <param name="fallbackName">Used when the game is not in the catalog (owner only; visitors get <see cref="RequestOutcome.UnknownGame"/>).</param>
    Task<AnalysisRequestResult> RequestAnalysisAsync(
        uint appId, string requestId, Requester requester, string? fallbackName, RequestLimits limits, CancellationToken cancellationToken);

    /// <summary>Guarded transition: only from the states <see cref="JobStates.AllowedFrom"/> lists.</summary>
    /// <returns>
    /// The job's age (from its request to this move) when it moved; null when it is not in one of
    /// those states (out of order, expired, already finished): nothing changed.
    /// </returns>
    Task<TimeSpan?> MoveAsync(string requestId, JobState target, string detail, CancellationToken cancellationToken);
}

public static class JobStates
{
    public static readonly IReadOnlyList<JobState> Active = [JobState.Queued, JobState.Collecting, JobState.Analyzing];

    /// <summary>
    /// States a job may move from. Never backwards, never out of a final state. A stage may enter
    /// its own state again: SQS can deliver a message twice, and a retry starts the stage over.
    /// </summary>
    public static IReadOnlyList<JobState> AllowedFrom(JobState to) => to switch
    {
        JobState.Collecting => [JobState.Queued, JobState.Collecting],
        JobState.Analyzing or JobState.Ready or JobState.Failed => Active,
        _ => throw new ArgumentOutOfRangeException(nameof(to), to, "A job is created queued; it never moves back to it."),
    };

    /// <summary>Lower-case name, as stored in the database and in the status file.</summary>
    public static string Name(JobState state) => state.ToString().ToLowerInvariant();

    /// <summary>"expired" reads as failed: for a visitor both mean "did not finish, you may ask again".</summary>
    public static JobState Parse(string name) => name switch
    {
        "queued" => JobState.Queued,
        "collecting" => JobState.Collecting,
        "analyzing" => JobState.Analyzing,
        "ready" => JobState.Ready,
        "failed" or "expired" => JobState.Failed,
        _ => throw new InvalidDataException($"Unknown job state '{name}'."),
    };
}

/// <summary>
/// The database is resuming from auto-pause (about 15 s, 30 s or more after a day asleep) and did
/// not answer within the caller's budget. The call itself started the resume: try again shortly.
/// </summary>
public sealed class DatabaseStartingException(string message, Exception? inner = null) : Exception(message, inner);
