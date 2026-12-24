using System.Globalization;

using GameLens.Pipeline;

namespace GameLens.Database;

/// <summary>Jobs and caps in PostgreSQL. The rules live in SQL (migration 0001): the unique index and request_analysis.</summary>
public sealed class PostgresJobStore(IDataApi db) : IJobStore
{
    public const int MaxDetailLength = 500;

    internal const string RequestSql =
        "SELECT outcome, request_id, status, game_name FROM request_analysis(CAST(:app_id AS integer), CAST(:request_id AS uuid), "
        + ":requested_by, CAST(:fallback_name AS text), CAST(:daily_cap AS integer), CAST(:monthly_cap AS integer), CAST(:stale_after AS interval), "
        + "CAST(:daily_spend_cap AS bigint), CAST(:monthly_spend_cap AS bigint))";

    internal const string MoveSql =
        "UPDATE jobs SET status = :status, detail = :detail, updated_at = now() "
        + "WHERE request_id = CAST(:request_id AS uuid) AND status = ANY(string_to_array(:from_states, ',')) "
        + "RETURNING CAST(EXTRACT(EPOCH FROM now() - created_at) * 1000 AS bigint) AS age_ms";

    public async Task<AnalysisRequestResult> RequestAnalysisAsync(
        uint appId, string requestId, Requester requester, string? fallbackName, RequestLimits limits, CancellationToken cancellationToken)
    {
        var result = await db.ExecuteAsync(RequestSql, new Dictionary<string, object?>
        {
            ["app_id"] = appId,
            ["request_id"] = requestId,
            ["requested_by"] = requester == Requester.Owner ? "owner" : "visitor",
            ["fallback_name"] = fallbackName,
            ["daily_cap"] = limits.Daily,
            ["monthly_cap"] = limits.Monthly,
            ["stale_after"] = ((long)limits.StaleAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture) + " seconds",
            ["daily_spend_cap"] = limits.DailySpendMicroUsd,
            ["monthly_spend_cap"] = limits.MonthlySpendMicroUsd,
        }, cancellationToken).ConfigureAwait(false);

        var row = result.Rows.Count == 1 ? result.Rows[0] : throw new InvalidDataException($"request_analysis returned {result.Rows.Count} rows.");
        var outcome = row.RequiredText("outcome") switch
        {
            "created" => RequestOutcome.Created,
            "existing" => RequestOutcome.Existing,
            "unknown-game" => RequestOutcome.UnknownGame,
            "daily-limit" => RequestOutcome.DailyLimit,
            "monthly-limit" => RequestOutcome.MonthlyLimit,
            "daily-spend-limit" => RequestOutcome.DailySpendLimit,
            "monthly-spend-limit" => RequestOutcome.MonthlySpendLimit,
            var other => throw new InvalidDataException($"Unknown request_analysis outcome '{other}'."),
        };
        var status = row.Text("status");
        return new AnalysisRequestResult(outcome, row.Text("request_id"), status is null ? null : JobStates.Parse(status), row.Text("game_name"));
    }

    public async Task<TimeSpan?> MoveAsync(string requestId, JobState target, string detail, CancellationToken cancellationToken)
    {
        var result = await db.ExecuteAsync(MoveSql, new Dictionary<string, object?>
        {
            ["status"] = JobStates.Name(target),
            ["detail"] = detail.Length > MaxDetailLength ? detail[..MaxDetailLength] : detail,
            ["request_id"] = requestId,
            ["from_states"] = string.Join(',', JobStates.AllowedFrom(target).Select(JobStates.Name)),
        }, cancellationToken).ConfigureAwait(false);
        // Rows, not the affected count: with RETURNING the count is not what the Data API documents.
        return result.Rows.Count == 1 ? TimeSpan.FromMilliseconds(result.Rows[0].RequiredLong("age_ms")) : null;
    }
}
