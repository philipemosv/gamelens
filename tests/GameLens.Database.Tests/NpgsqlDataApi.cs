using System.Text.RegularExpressions;

using Npgsql;

namespace GameLens.Database.Tests;

/// <summary>
/// The Data API contract on a local PostgreSQL: same SQL, same ":name" parameters (rewritten to
/// Npgsql's "@name"), rows as the same plain values. It cannot check the Data API's own type
/// mapping; the owner's smoke test after deploy does (README).
/// </summary>
internal sealed class NpgsqlDataApi(NpgsqlDataSource source) : IDataApi
{
    public List<string> Statements { get; } = [];

    public async Task<SqlResult> ExecuteAsync(
        string sql, IReadOnlyDictionary<string, object?> parameters, CancellationToken cancellationToken, bool longRunning = false)
    {
        lock (Statements)
        {
            Statements.Add(sql);
        }

        var text = sql;
        foreach (var name in parameters.Keys)
        {
            // ":name" but not "::type" casts.
            text = Regex.Replace(text, $@"(?<![:\w]):{Regex.Escape(name)}\b", "@" + name);
        }

        await using var command = source.CreateCommand(text);
        foreach (var (name, value) in parameters)
        {
            // Like the Data API: every integer travels as a 64-bit longValue.
            command.Parameters.Add(new NpgsqlParameter(name, value switch
            {
                null => DBNull.Value,
                int i => (long)i,
                uint u => (long)u,
                _ => value,
            }));
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<Row>();
        do
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var values = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    values[reader.GetName(i)] = reader.IsDBNull(i) ? null : Plain(reader.GetValue(i));
                }

                rows.Add(new Row(values));
            }
        }
        while (await reader.NextResultAsync(cancellationToken));

        return new SqlResult(rows, Math.Max(0, reader.RecordsAffected));
    }

    private static object Plain(object value) => value switch
    {
        short or int or long => Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture),
        float or double or decimal => Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture),
        bool or string => value,
        Guid g => g.ToString("D"),
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!,
    };
}
