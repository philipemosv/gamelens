using System.Reflection;

using Microsoft.Extensions.Logging;

namespace GameLens.Database;

/// <param name="Version">Folder name, e.g. 0001_initial. Applied in ordinal order.</param>
/// <param name="Statements">One SQL statement per file (the Data API runs one per call), in file-name order.</param>
public sealed record Migration(string Version, IReadOnlyList<(string File, string Sql)> Statements);

/// <summary>
/// Versioned migrations (like EF Core migrations or a DACPAC, but plain SQL files): Migrations/
/// NNNN_name/NN_step.sql, embedded in this assembly. Applied by the owner after deploying the
/// database stack (README). Additive changes, except dropping what no deployed code calls any
/// more, in a migration applied after that deploy (0003, D-048): an older API may not run on the
/// current schema. Every statement is safe to run twice (IF NOT EXISTS, CREATE OR REPLACE,
/// DROP ... IF EXISTS): a run cut in the middle is simply run again.
/// </summary>
public sealed partial class Migrator(IDataApi db, ILogger<Migrator> logger)
{
    internal const string CreateHistorySql =
        "CREATE TABLE IF NOT EXISTS schema_migrations (version text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now())";

    internal const string AppliedSql = "SELECT version FROM schema_migrations";

    internal const string RecordSql = "INSERT INTO schema_migrations (version) VALUES (:version) ON CONFLICT (version) DO NOTHING";

    private const string Prefix = "migrations/";

    public static IReadOnlyList<Migration> Load()
    {
        var assembly = typeof(Migrator).Assembly;
        return [.. assembly.GetManifestResourceNames()
            .Select(name => (Name: name, Path: name.Replace('\\', '/')))
            .Where(r => r.Path.StartsWith(Prefix, StringComparison.Ordinal) && r.Path.EndsWith(".sql", StringComparison.Ordinal))
            .Select(r => (r.Name, Parts: r.Path[Prefix.Length..].Split('/')))
            .Where(r => r.Parts.Length == 2)
            .GroupBy(r => r.Parts[0], StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new Migration(g.Key, [.. g
                .OrderBy(r => r.Parts[1], StringComparer.Ordinal)
                .Select(r => (r.Parts[1], Statement(Read(assembly, r.Name))))]))];
    }

    /// <returns>Versions applied by this run.</returns>
    public async Task<IReadOnlyList<string>> ApplyAsync(CancellationToken cancellationToken)
    {
        var none = new Dictionary<string, object?>();
        await db.ExecuteAsync(CreateHistorySql, none, cancellationToken, longRunning: true).ConfigureAwait(false);
        var applied = (await db.ExecuteAsync(AppliedSql, none, cancellationToken).ConfigureAwait(false)).Rows
            .Select(r => r.RequiredText("version")).ToHashSet(StringComparer.Ordinal);

        var done = new List<string>();
        foreach (var migration in Load().Where(m => !applied.Contains(m.Version)))
        {
            foreach (var (file, sql) in migration.Statements)
            {
                LogStatement(migration.Version, file);
                await db.ExecuteAsync(sql, none, cancellationToken, longRunning: true).ConfigureAwait(false);
            }

            await db.ExecuteAsync(RecordSql, new Dictionary<string, object?> { ["version"] = migration.Version }, cancellationToken).ConfigureAwait(false);
            done.Add(migration.Version);
        }

        return done;
    }

    /// <summary>The file without a final semicolon: one statement, as the Data API expects.</summary>
    internal static string Statement(string text) => text.TrimEnd().TrimEnd(';').TrimEnd();

    private static string Read(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"Missing resource {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Migration {Version}: {File}")]
    private partial void LogStatement(string version, string file);
}
