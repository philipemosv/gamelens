using GameLens.Analysis;
using GameLens.Pipeline;

namespace GameLens.Database;

/// <summary>The spend ledger (migration 0002, D-048). Amounts are bigint micro-dollars end to end.</summary>
public sealed class PostgresSpendLedger(IDataApi db) : ISpendLedger
{
    internal const string RecordSql =
        "INSERT INTO spend (entry_id, request_id, chat_cache_hit, chat_cache_miss, chat_output, embedding_estimated, micro_usd) "
        + "VALUES (CAST(:entry_id AS uuid), CAST(:request_id AS uuid), :hit, :miss, :output, :embedding, :micro_usd) "
        + "ON CONFLICT (entry_id) DO NOTHING";

    internal const string TotalsSql =
        "SELECT CAST(COALESCE(SUM(micro_usd) FILTER (WHERE day = (now() AT TIME ZONE 'UTC')::date), 0) AS bigint) AS today, "
        + "CAST(COALESCE(SUM(micro_usd), 0) AS bigint) AS month, "
        + "EXISTS (SELECT 1 FROM jobs j WHERE j.request_id = CAST(:request_id AS uuid) AND j.requested_by = 'owner') AS owner "
        + "FROM spend WHERE day >= date_trunc('month', now() AT TIME ZONE 'UTC')::date";

    public async Task RecordAsync(string entryId, string requestId, SpendEntry entry, CancellationToken cancellationToken) =>
        await db.ExecuteAsync(RecordSql, new Dictionary<string, object?>
        {
            ["entry_id"] = entryId,
            ["request_id"] = requestId,
            ["hit"] = entry.ChatCacheHitTokens,
            ["miss"] = entry.ChatCacheMissTokens,
            ["output"] = entry.ChatOutputTokens,
            ["embedding"] = entry.EmbeddingTokens,
            ["micro_usd"] = entry.MicroUsd,
        }, cancellationToken).ConfigureAwait(false);

    public async Task<SpendTotals> TotalsAsync(string requestId, CancellationToken cancellationToken)
    {
        var result = await db.ExecuteAsync(TotalsSql, new Dictionary<string, object?> { ["request_id"] = requestId }, cancellationToken)
            .ConfigureAwait(false);
        var row = result.Rows.Count == 1 ? result.Rows[0] : throw new InvalidDataException($"Spend totals returned {result.Rows.Count} rows.");
        return new SpendTotals(row.RequiredLong("today"), row.RequiredLong("month"), row.Values.GetValueOrDefault("owner") is true);
    }
}
