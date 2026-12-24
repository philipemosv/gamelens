using GameLens.Core.Games;
using GameLens.Core.Reviews;
using GameLens.Core.Steam;
using GameLens.Publishing;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace GameLens.Pipeline.Tests;

public sealed class PublishAndRunTests
{
    private static readonly MonthlySeries Series = new(CollectTests.Now, [new MonthlyScore("2026-12", 10, 2, Partial: true)]);
    private static readonly Game Hades = new("Hades", new SteamAppId(1145360), new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1));
    private static readonly Game Celeste = new("Celeste", new SteamAppId(504230), new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1));
    private static readonly Game Sekiro = new("Sekiro", new SteamAppId(814380), new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1));

    private readonly InMemoryObjectStore _site = new();
    private readonly PipelineOptions _options = new();

    private ReportPublisher Publisher() => new(_site, _options, NullLogger<ReportPublisher>.Instance);

    private static byte[] Index(params Game[] games) => ContractJson.Serialize(ReportBuilder.BuildIndex(games.Select(g => ReportBuilder.Build(g, Series))));

    private List<string> IndexNames() => [.. ContractJson.ReadIndex(new MemoryStream(_site.Read(StorageKeys.SiteIndex))).Games.Select(g => g.Name)];

    [Fact]
    public async Task Publish_AnotherAnalysisWritesTheIndexFirst_RetriesAndKeepsBothGames()
    {
        await _site.PutAsync(StorageKeys.SiteIndex, Index(Hades), StorageKeys.PublicJson, TestContext.Current.CancellationToken);
        var raced = false;
        _site.BeforeConditionalPut = key =>
        {
            if (!raced)
            {
                raced = true;
                _site.Objects[key] = (Index(Hades, Celeste), "\"other-writer\"", StorageKeys.PublicJson);
            }
        };

        await Publisher().PublishAsync(Sekiro, Series, null, TestContext.Current.CancellationToken);

        Assert.Equal(["Celeste", "Hades", "Sekiro"], IndexNames());
    }

    [Fact]
    public async Task Publish_NoIndexYet_CreatesIt()
    {
        await Publisher().PublishAsync(Sekiro, Series, null, TestContext.Current.CancellationToken);

        Assert.Equal(["Sekiro"], IndexNames());
        Assert.True(_site.Objects.ContainsKey(StorageKeys.SiteReport(814380)));
    }

    [Fact]
    public async Task Publish_IndexKeepsChanging_FailsAsTransient()
    {
        _options.IndexWriteAttempts = 2;
        await _site.PutAsync(StorageKeys.SiteIndex, Index(Hades), StorageKeys.PublicJson, TestContext.Current.CancellationToken);
        _site.BeforeConditionalPut = key => _site.Objects[key] = (Index(Hades), "\"" + Guid.NewGuid() + "\"", StorageKeys.PublicJson);

        await Assert.ThrowsAsync<IOException>(() => Publisher().PublishAsync(Sekiro, Series, null, TestContext.Current.CancellationToken));
        Assert.Equal(["Hades"], IndexNames());
    }

    private static StageRunner Runner(InMemoryObjectStore data) =>
        new(data, StageRunner.IsKnownTerminal, new FakeTimeProvider(CollectTests.Now), NullLogger<StageRunner>.Instance);

    private static StageStatus Status(InMemoryObjectStore data) =>
        System.Text.Json.JsonSerializer.Deserialize(data.Read(StorageKeys.Status(CollectTests.RequestId, "collect")), PipelineJson.Context.StageStatus)!;

    [Fact]
    public async Task Run_Success_WritesCompletedStatus()
    {
        var data = new InMemoryObjectStore();

        await Runner(data).RunAsync("collect", CollectTests.RequestId, 42, _ => Task.CompletedTask, TestContext.Current.CancellationToken);

        Assert.Equal(StageRunner.Completed, Status(data).Outcome);
    }

    [Fact]
    public async Task Run_TerminalFailure_AcknowledgesAndWritesTheReason()
    {
        var data = new InMemoryObjectStore();

        await Runner(data).RunAsync("collect", CollectTests.RequestId, 42,
            _ => throw new TerminalPipelineException("No English reviews."), TestContext.Current.CancellationToken);

        Assert.Equal((StageRunner.Rejected, "No English reviews."), (Status(data).Outcome, Status(data).Detail));
    }

    [Fact]
    public async Task Run_TransientFailure_ThrowsSoTheQueueRetries()
    {
        var data = new InMemoryObjectStore();

        await Assert.ThrowsAsync<HttpRequestException>(() => Runner(data).RunAsync("collect", CollectTests.RequestId, 42,
            _ => throw new HttpRequestException("Steam is down"), TestContext.Current.CancellationToken));
        Assert.Empty(data.Objects);
    }
}
