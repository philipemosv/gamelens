using System.Globalization;
using System.Text;
using System.Text.Json;

using GameLens.Analysis;

namespace GameLens.Database;

/// <summary>
/// Embeddings in a pgvector column. The Data API has no vector type: vectors travel as text
/// ("[0.1,-0.2,...]") and are cast in SQL. Read in chunks because a response is capped at 1 MiB
/// (a 512-dimension vector is about 6 KB of text).
/// </summary>
public sealed class PostgresEmbeddingStore(IDataApi db) : IEmbeddingStore
{
    internal const int ReadChunk = 80;
    internal const int WriteChunk = 40;

    internal const string GetSql = "SELECT key, embedding::text AS embedding FROM embeddings WHERE key = ANY(string_to_array(:keys, ','))";

    // Insert-only: ON CONFLICT DO NOTHING keeps the first vector; two analyses can never overwrite each other.
    internal const string AddSql =
        "INSERT INTO embeddings (key, embedding) SELECT e->>'k', CAST(e->>'v' AS vector) "
        + "FROM jsonb_array_elements(CAST(:items AS jsonb)) AS e ON CONFLICT (key) DO NOTHING";

    public async Task<IReadOnlyDictionary<string, float[]>> GetAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, float[]>(StringComparer.Ordinal);
        foreach (var chunk in keys.Where(IsKey).Distinct(StringComparer.Ordinal).Chunk(ReadChunk))
        {
            var result = await db.ExecuteAsync(GetSql, new Dictionary<string, object?> { ["keys"] = string.Join(',', chunk) }, cancellationToken)
                .ConfigureAwait(false);
            foreach (var row in result.Rows)
            {
                found[row.RequiredText("key")] = ParseVector(row.RequiredText("embedding"));
            }
        }

        return found;
    }

    public async Task AddAsync(IReadOnlyCollection<KeyValuePair<string, float[]>> embeddings, CancellationToken cancellationToken)
    {
        foreach (var chunk in embeddings.Chunk(WriteChunk))
        {
            var items = JsonSerializer.Serialize(chunk.Select(e => new Dictionary<string, string>
            {
                ["k"] = IsKey(e.Key) ? e.Key : throw new ArgumentException($"Not a cache key: {e.Key}", nameof(embeddings)),
                ["v"] = FormatVector(e.Value),
            }));
            await db.ExecuteAsync(AddSql, new Dictionary<string, object?> { ["items"] = items }, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>pgvector's text form: [1,-0.5,0.25]. Shortest round-trip floats, invariant culture.</summary>
    internal static string FormatVector(float[] vector)
    {
        var text = new StringBuilder(vector.Length * 12).Append('[');
        for (var i = 0; i < vector.Length; i++)
        {
            if (i > 0)
            {
                text.Append(',');
            }

            text.Append(vector[i].ToString(CultureInfo.InvariantCulture));
        }

        return text.Append(']').ToString();
    }

    internal static float[] ParseVector(string text)
    {
        var inner = text.AsSpan().Trim();
        if (inner.Length < 2 || inner[0] != '[' || inner[^1] != ']')
        {
            throw new InvalidDataException("Not a pgvector value.");
        }

        inner = inner[1..^1];
        var values = new List<float>(512);
        foreach (var range in inner.Split(','))
        {
            values.Add(float.Parse(inner[range], NumberStyles.Float, CultureInfo.InvariantCulture));
        }

        return [.. values];
    }

    /// <summary>A SHA-256 in lower-case hex (<see cref="AnalysisCache.Key"/>): safe inside the comma-separated list.</summary>
    private static bool IsKey(string key) => key.Length == 64 && key.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
