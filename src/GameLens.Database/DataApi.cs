using System.Globalization;
using System.Text.Json;

using Amazon.RDSDataService;
using Amazon.RDSDataService.Model;

using GameLens.Pipeline;

using Microsoft.Extensions.Logging;

namespace GameLens.Database;

/// <summary>One result row: column name → string, long, double, bool or null.</summary>
public sealed class Row(IReadOnlyDictionary<string, object?> values)
{
    public IReadOnlyDictionary<string, object?> Values { get; } = values;

    public string? Text(string column) => Values.GetValueOrDefault(column) switch
    {
        null => null,
        string s => s,
        var other => Convert.ToString(other, CultureInfo.InvariantCulture),
    };

    public string RequiredText(string column) => Text(column) ?? throw new InvalidDataException($"Column {column} is null.");

    /// <summary>A bigint column (cast numeric results such as SUM to bigint in the SQL: numeric comes back as text).</summary>
    public long RequiredLong(string column) => Values.GetValueOrDefault(column) switch
    {
        long l => l,
        var other => throw new InvalidDataException($"Column {column} is not a bigint ({other?.GetType().Name ?? "null"})."),
    };
}

public sealed record SqlResult(IReadOnlyList<Row> Rows, long Affected);

/// <summary>
/// One SQL statement per call, with named parameters (:name). Parameter values: string, int, uint,
/// long, double, bool or null. Types the Data API does not know (uuid, interval, vector, jsonb)
/// are sent as strings and cast in the SQL: <c>CAST(:id AS uuid)</c>. Tests run the same SQL on a
/// local PostgreSQL through Npgsql.
/// </summary>
public interface IDataApi
{
    /// <param name="longRunning">DDL and migrations: keep running after the call's timeout.</param>
    Task<SqlResult> ExecuteAsync(string sql, IReadOnlyDictionary<string, object?> parameters, CancellationToken cancellationToken, bool longRunning = false);
}

/// <summary>Which database: the cluster, the secret with its credentials, and the database name.</summary>
public sealed record DataApiTarget(string ClusterArn, string SecretArn, string Database);

/// <summary>
/// The RDS Data API: HTTPS calls signed with the caller's IAM role; the Data API reads the
/// password from Secrets Manager itself. While the cluster resumes from auto-pause it answers
/// DatabaseResumingException (HTTP 400, which the SDK does not retry): this class waits and tries
/// again within <paramref name="resumeBudget"/>, then throws <see cref="DatabaseStartingException"/>.
/// </summary>
public sealed partial class RdsDataApi(
    IAmazonRDSDataService client, DataApiTarget target, TimeSpan resumeBudget, TimeProvider time, ILogger<RdsDataApi> logger) : IDataApi
{
    private static readonly TimeSpan FirstPause = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxPause = TimeSpan.FromSeconds(5);

    public async Task<SqlResult> ExecuteAsync(
        string sql, IReadOnlyDictionary<string, object?> parameters, CancellationToken cancellationToken, bool longRunning = false)
    {
        var request = new ExecuteStatementRequest
        {
            ResourceArn = target.ClusterArn,
            SecretArn = target.SecretArn,
            Database = target.Database,
            Sql = sql,
            Parameters = [.. parameters.Select(p => new SqlParameter { Name = p.Key, Value = ToField(p.Value) })],
            FormatRecordsAs = RecordsFormatType.JSON,
            ContinueAfterTimeout = longRunning,
        };

        var giveUpAt = time.GetUtcNow() + resumeBudget;
        var pause = FirstPause;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var response = await client.ExecuteStatementAsync(request, cancellationToken).ConfigureAwait(false);
                return new SqlResult(ParseRecords(response.FormattedRecords), response.NumberOfRecordsUpdated ?? 0);
            }
            catch (Exception ex) when (ex is DatabaseResumingException or DatabaseUnavailableException)
            {
                if (time.GetUtcNow() + pause > giveUpAt)
                {
                    throw new DatabaseStartingException($"The database did not answer within {resumeBudget.TotalSeconds:0} s ({ex.GetType().Name}).", ex);
                }

                var type = ex.GetType().Name;
                LogResuming(attempt, type);
                await Task.Delay(pause, time, cancellationToken).ConfigureAwait(false);
                pause = TimeSpan.FromTicks(Math.Min(MaxPause.Ticks, (long)(pause.Ticks * 1.5)));
            }
        }
    }

    internal static Field ToField(object? value) => value switch
    {
        null => new Field { IsNull = true },
        string s => new Field { StringValue = s },
        bool b => new Field { BooleanValue = b },
        int i => new Field { LongValue = i },
        uint u => new Field { LongValue = u },
        long l => new Field { LongValue = l },
        double d => new Field { DoubleValue = d },
        _ => throw new ArgumentException($"Unsupported parameter type {value.GetType().Name}; send it as a string and cast it in the SQL.", nameof(value)),
    };

    /// <summary>formatRecordsAs JSON: an array of objects, one per row; empty for statements without rows.</summary>
    internal static List<Row> ParseRecords(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return [];
        }

        using var document = JsonDocument.Parse(json);
        return [.. document.RootElement.EnumerateArray().Select(row => new Row(
            row.EnumerateObject().ToDictionary(c => c.Name, c => ToValue(c.Value), StringComparer.Ordinal)))];
    }

    private static object? ToValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        // Boxed separately: "? l : GetDouble()" would make every integer a double.
        JsonValueKind.Number => value.TryGetInt64(out var l) ? (object)l : value.GetDouble(),
        _ => value.GetRawText(),
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Database resuming from pause (attempt {Attempt}, {Type}); waiting")]
    private partial void LogResuming(int attempt, string type);
}
