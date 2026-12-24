using Amazon;
using Amazon.RDSDataService;
using Amazon.RDSDataService.Model;
using Amazon.Runtime;

using GameLens.Pipeline;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace GameLens.Database.Tests;

/// <summary>Unit tests: no network, no Docker.</summary>
public sealed class DataApiTests
{
    private static readonly DataApiTarget Target = new("arn:aws:rds:us-east-2:111122223333:cluster:gamelens", "arn:secret", "gamelens");

    /// <summary>Answers "resuming" a number of times, then a JSON result, like a paused cluster waking up.</summary>
    private sealed class ResumingClient(int resumingAnswers, FakeTimeProvider time)
        : AmazonRDSDataServiceClient(new AnonymousAWSCredentials(), RegionEndpoint.USEast2)
    {
        public List<ExecuteStatementRequest> Requests { get; } = [];

        public override Task<ExecuteStatementResponse> ExecuteStatementAsync(ExecuteStatementRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (Requests.Count <= resumingAnswers)
            {
                return Task.FromException<ExecuteStatementResponse>(new DatabaseResumingException("resuming"));
            }

            return Task.FromResult(new ExecuteStatementResponse { FormattedRecords = "[{\"n\":1,\"s\":\"x\",\"b\":true,\"z\":null}]", NumberOfRecordsUpdated = 0 });
        }

        public FakeTimeProvider Time => time;
    }

    private static async Task<SqlResult> RunAsync(ResumingClient client, TimeSpan budget)
    {
        var api = new RdsDataApi(client, Target, budget, client.Time, NullLogger<RdsDataApi>.Instance);
        var call = api.ExecuteAsync("SELECT 1", new Dictionary<string, object?> { ["id"] = 7u }, TestContext.Current.CancellationToken);
        while (!call.IsCompleted)
        {
            await Task.Delay(1, TestContext.Current.CancellationToken);
            client.Time.Advance(TimeSpan.FromSeconds(1));
        }

        return await call;
    }

    [Fact]
    public async Task Execute_DatabaseResuming_WaitsAndTriesAgain()
    {
        using var client = new ResumingClient(resumingAnswers: 3, new FakeTimeProvider());

        var result = await RunAsync(client, TimeSpan.FromSeconds(20));

        Assert.Equal(4, client.Requests.Count);
        var row = Assert.Single(result.Rows);
        Assert.Equal((1L, "x", true, null), ((long)row.Values["n"]!, row.Text("s"), (bool)row.Values["b"]!, row.Values["z"]));
        Assert.Equal(7L, client.Requests[0].Parameters[0].Value.LongValue);
        Assert.Equal(RecordsFormatType.JSON, client.Requests[0].FormatRecordsAs);
    }

    [Fact]
    public async Task Execute_StillResumingAfterTheBudget_ThrowsDatabaseStarting()
    {
        using var client = new ResumingClient(resumingAnswers: 1000, new FakeTimeProvider());

        await Assert.ThrowsAsync<DatabaseStartingException>(() => RunAsync(client, TimeSpan.FromSeconds(10)));
        Assert.InRange(client.Requests.Count, 2, 6);
    }

    [Fact]
    public void ToField_RejectsTypesTheDataApiDoesNotKnow()
    {
        Assert.Throws<ArgumentException>(() => RdsDataApi.ToField(Guid.NewGuid()));
    }

    [Fact]
    public void Vector_TextFormat_RoundTripsExactly()
    {
        float[] vector = [1f, -0.5f, 0.1f, float.Epsilon, 3.4028235E+38f];

        var text = PostgresEmbeddingStore.FormatVector(vector);

        Assert.Equal(vector, PostgresEmbeddingStore.ParseVector(text));
        Assert.StartsWith("[1,-0.5,0.1,", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Migrations_AreOrdered_OneStatementPerFile_WithoutTrailingSemicolons()
    {
        var migrations = Migrator.Load();

        Assert.Equal("0001_initial", migrations[0].Version);
        Assert.Equal(migrations[0].Statements.Select(s => s.File).Order(StringComparer.Ordinal), migrations[0].Statements.Select(s => s.File));
        Assert.All(migrations.SelectMany(m => m.Statements), s => Assert.False(s.Sql.EndsWith(';'), s.File));
        Assert.Contains(migrations[0].Statements, s => s.File == "04_jobs_one_active_per_game.sql");
    }
}
