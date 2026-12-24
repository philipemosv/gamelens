using System.Text;

using GameLens.Core.Steam;
using GameLens.Publishing;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace GameLens.Pipeline.Tests;

public sealed class CatalogTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 28, 6, 0, 0, TimeSpan.Zero));
    private readonly InMemoryObjectStore _site = new();
    private readonly FakeCatalogStore _store = new();

    private static AppListPage Page(bool more, params SteamApp[] apps) => new(apps, more, apps.Length == 0 ? 0 : apps[^1].AppId);

    private CatalogImportJob Job(ISteamAppList steam) => new(steam, _store, _site, _time, NullLogger<CatalogImportJob>.Instance);

    [Theory]
    [InlineData("  Celeste  ", "Celeste")]
    [InlineData("Half-Life:\tSource\n", "Half-Life: Source")]
    [InlineData("   ", null)]
    [InlineData("\u0007", null)]
    public void CleanName_CollapsesSpacesAndControlCharacters(string raw, string? expected)
    {
        Assert.Equal(expected, CatalogImportJob.CleanName(raw));
    }

    [Fact]
    public void CleanName_LongName_IsCutAt100WithoutSplittingACharacter()
    {
        var name = new string('a', 99) + "😀" + "tail";

        var clean = CatalogImportJob.CleanName(name)!;

        Assert.Equal(new string('a', 99), clean);
        Assert.Null(Record.Exception(() => Messages.ReadCollect(Messages.Write(new CollectRequest(1, CollectTests.RequestId, 1, clean, _time.GetUtcNow())))));
    }

    [Fact]
    public async Task Import_FollowsPages_StoresCleanGames_AndPublishesShardsThenThePointer()
    {
        var steam = new FakeAppList(
            Page(true, new SteamApp(10, "Counter-Strike", 1), new SteamApp(20, "   ", 1)),
            Page(false, new SteamApp(504230, "Celeste", 1_700_000_000)));

        var games = await Job(steam).RunAsync(Token);

        Assert.Equal(2, games);
        Assert.Equal([0u, 20u], steam.Calls);
        Assert.Equal([10u, 504230u], _store.Games.Select(g => g.AppId));
        var pointer = CatalogIndex.ReadPointer(_site.Read("data/" + CatalogIndex.PointerPath));
        Assert.Equal(("20261228T060000Z", 2), (pointer.Version, pointer.Games));
        Assert.Equal("public, max-age=300", _site.Objects["data/" + CatalogIndex.PointerPath].Headers.CacheControl);
        var shard = _site.Objects["data/" + CatalogIndex.ShardPath(pointer.Version, "cel")];
        Assert.Equal("public, max-age=31536000, immutable", shard.Headers.CacheControl);
        Assert.Equal("{\"schemaVersion\":1,\"games\":[[504230,\"Celeste\"]]}", Encoding.UTF8.GetString(shard.Content));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 2)]
    public async Task Import_EmptyOrCutList_ReplacesNothing(int listed, int current)
    {
        if (current > 0)
        {
            _site.Objects["data/" + CatalogIndex.PointerPath] =
                (CatalogIndex.Serialize(new CatalogPointer(1, "20261221T060000Z", current, _time.GetUtcNow().AddDays(-7))), "\"3\"", StorageKeys.Json);
        }

        var apps = Enumerable.Range(1, listed).Select(i => new SteamApp((uint)i, $"Game {i}", 1)).ToArray();
        var before = _site.Objects.Keys.ToList();

        await Assert.ThrowsAsync<InvalidDataException>(() => Job(new FakeAppList(Page(false, apps))).RunAsync(Token));

        Assert.Equal(before, _site.Objects.Keys.ToList());
        Assert.Empty(_store.Games);
    }

    [Fact]
    public async Task Import_WritesIdShards_ForEveryGame_IncludingNamesWithoutASearchKey()
    {
        await Job(new FakeAppList(Page(false, new SteamApp(570, "Dota 2", 1), new SteamApp(12345, "東方", 1)))).RunAsync(Token);

        var shard = System.Text.Encoding.UTF8.GetString(_site.Read("data/catalog/20261228T060000Z/ids/0.json"));
        Assert.Contains("[570,\"Dota 2\"]", shard, StringComparison.Ordinal);
        Assert.True(_site.Objects.ContainsKey("data/catalog/20261228T060000Z/ids/1.json"));
    }

    [Fact]
    public async Task Import_CleanupDeletesOldIdShards_ButNeverFoldersThatAreNotVersions()
    {
        _site.Objects["data/catalog/20261214T060000Z/ids/0.json"] = ([], "\"1\"", StorageKeys.Json);
        _site.Objects["data/catalog/20261221T060000Z/ids/0.json"] = ([], "\"2\"", StorageKeys.Json);
        _site.Objects["data/catalog/manual/notes.json"] = ([], "\"4\"", StorageKeys.Json);
        _site.Objects["data/" + CatalogIndex.PointerPath] =
            (CatalogIndex.Serialize(new CatalogPointer(1, "20261221T060000Z", 1, _time.GetUtcNow().AddDays(-7))), "\"3\"", StorageKeys.Json);

        await Job(new FakeAppList(Page(false, new SteamApp(504230, "Celeste", 1)))).RunAsync(Token);

        Assert.False(_site.Objects.ContainsKey("data/catalog/20261214T060000Z/ids/0.json"));
        Assert.True(_site.Objects.ContainsKey("data/catalog/20261221T060000Z/ids/0.json"));
        Assert.True(_site.Objects.ContainsKey("data/catalog/manual/notes.json"));
        Assert.True(_site.Objects.ContainsKey("data/" + CatalogIndex.PointerPath));
    }

    [Fact]
    public async Task Import_KeepsThePreviousVersion_AndDeletesOlderOnes()
    {
        _site.Objects["data/catalog/20261214T060000Z/cel.json"] = ([], "\"1\"", StorageKeys.Json);
        _site.Objects["data/catalog/20261221T060000Z/cel.json"] = ([], "\"2\"", StorageKeys.Json);
        _site.Objects["data/" + CatalogIndex.PointerPath] =
            (CatalogIndex.Serialize(new CatalogPointer(1, "20261221T060000Z", 1, _time.GetUtcNow().AddDays(-7))), "\"3\"", StorageKeys.Json);

        await Job(new FakeAppList(Page(false, new SteamApp(504230, "Celeste", 1)))).RunAsync(Token);

        var folders = _site.Objects.Keys.Where(k => k.StartsWith("data/catalog/2", StringComparison.Ordinal)).Select(k => k.Split('/')[2]).Distinct().Order();
        Assert.Equal(["20261221T060000Z", "20261228T060000Z"], folders);
    }
}
