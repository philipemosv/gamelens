using Npgsql;

using Testcontainers.PostgreSql;

namespace GameLens.Database.Tests;

/// <summary>
/// One PostgreSQL 17 + pgvector container for the test run (Aurora PostgreSQL 17 in production).
/// Each test gets its own empty database with the migrations applied.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string Variable = "GAMELENS_DB_TESTS";

    private PostgreSqlContainer? _container;
    private int _databases;

    public static bool Enabled => Environment.GetEnvironmentVariable(Variable) == "1";

    public async ValueTask InitializeAsync()
    {
        if (!Enabled)
        {
            return;
        }

        _container = new PostgreSqlBuilder("pgvector/pgvector:pg17").Build();
        await _container.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    internal async Task<(NpgsqlDataApi Db, NpgsqlDataSource Source)> NewDatabaseAsync()
    {
        Assert.SkipUnless(Enabled, $"Integration test: set {Variable}=1 (needs Docker).");
        var name = "test_" + Interlocked.Increment(ref _databases);
        await using (var admin = NpgsqlDataSource.Create(_container!.GetConnectionString()))
        {
            await using var create = admin.CreateCommand($"CREATE DATABASE {name}");
            await create.ExecuteNonQueryAsync();
        }

        var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = name }.ConnectionString);
        var db = new NpgsqlDataApi(source);
        await new Migrator(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<Migrator>.Instance).ApplyAsync(TestContext.Current.CancellationToken);
        return (db, source);
    }
}
