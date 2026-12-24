using System.Net;
using System.Text;

using GameLens.Steam;

using Microsoft.Extensions.Time.Testing;

namespace GameLens.Steam.Tests;

public sealed class SteamAppListClientTests
{
    private const string Key = "0123456789ABCDEF0123456789ABCDEF";

    private sealed class Answering(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static SteamAppListClient Client(Answering handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://api.steampowered.com/") }, Key, new FakeTimeProvider());

    [Fact]
    public async Task GetPage_ReadsAppsWithNamesAndTheNextCursor()
    {
        var handler = new Answering(HttpStatusCode.OK,
            "{\"response\":{\"apps\":[{\"appid\":10,\"name\":\"Counter-Strike\",\"last_modified\":1745368572,\"price_change_number\":1}],\"have_more_results\":true,\"last_appid\":10}}");

        var page = await Client(handler).GetPageAsync(0, TestContext.Current.CancellationToken);

        Assert.Equal((10u, "Counter-Strike", 1745368572L), (page.Apps[0].AppId, page.Apps[0].Name, page.Apps[0].LastModified));
        Assert.Equal((true, 10u), (page.HaveMore, page.LastAppId));
        Assert.Contains("include_games=true", handler.Requests[0].Query, StringComparison.Ordinal);
        Assert.Contains("max_results=50000", handler.Requests[0].Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetPage_KeyRefused_FailsAtOnce_WithoutTheKeyInTheMessage()
    {
        var handler = new Answering(HttpStatusCode.Forbidden, "");

        var error = await Assert.ThrowsAsync<SteamAppListException>(() => Client(handler).GetPageAsync(0, TestContext.Current.CancellationToken));

        Assert.Single(handler.Requests);
        Assert.DoesNotContain(Key, error.Message, StringComparison.Ordinal);
    }
}
