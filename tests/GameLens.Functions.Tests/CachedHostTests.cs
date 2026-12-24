using Microsoft.Extensions.Hosting;

namespace GameLens.Functions.Tests;

public sealed class CachedHostTests
{
    [Fact]
    public async Task Get_FirstBuildFails_TriesAgainNextTime()
    {
        var builds = 0;
        var built = Host.CreateEmptyApplicationBuilder(null).Build();
        using var host = new CachedHost(() => ++builds == 1 ? throw new InvalidOperationException("SSM throttled") : Task.FromResult(built));

        await Assert.ThrowsAsync<InvalidOperationException>(host.GetAsync);
        var first = await host.GetAsync();
        var second = await host.GetAsync();

        Assert.Same(built, first);
        Assert.Same(first, second);
        Assert.Equal(2, builds);
    }
}
