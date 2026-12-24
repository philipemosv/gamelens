using System.Text.Json;

using GameLens.Pipeline;

namespace GameLens.Database;

/// <summary>
/// Upserts the catalog in chunks: one statement per chunk, the rows passed as one JSON parameter
/// (the Data API has no array or table-valued parameters). Unchanged rows are not rewritten.
/// </summary>
public sealed class PostgresCatalogStore(IDataApi db) : ICatalogStore
{
    internal const int Chunk = 500;

    internal const string UpsertSql =
        "INSERT INTO games (app_id, name, last_modified) "
        + "SELECT (e->>0)::integer, e->>1, to_timestamp((e->>2)::bigint) FROM jsonb_array_elements(CAST(:items AS jsonb)) AS e "
        + "ON CONFLICT (app_id) DO UPDATE SET name = EXCLUDED.name, last_modified = EXCLUDED.last_modified, imported_at = now() "
        + "WHERE games.name IS DISTINCT FROM EXCLUDED.name OR games.last_modified IS DISTINCT FROM EXCLUDED.last_modified";

    public async Task<long> UpsertAsync(IReadOnlyCollection<CatalogGame> games, CancellationToken cancellationToken)
    {
        long changed = 0;
        foreach (var chunk in games.Chunk(Chunk))
        {
            var items = JsonSerializer.Serialize(chunk.Select(g => new object[] { g.AppId, g.Name, g.LastModified.ToUnixTimeSeconds() }));
            changed += (await db.ExecuteAsync(UpsertSql, new Dictionary<string, object?> { ["items"] = items }, cancellationToken).ConfigureAwait(false))
                .Affected;
        }

        return changed;
    }
}
