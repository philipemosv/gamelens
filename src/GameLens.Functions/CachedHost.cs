using Microsoft.Extensions.Hosting;

namespace GameLens.Functions;

/// <summary>
/// The services of one container, built on first use. Unlike <see cref="Lazy{T}"/>, a failed build
/// (SSM throttled once, a network blip) is not cached: the next invocation tries again instead of
/// failing every message the warm container receives.
/// </summary>
internal sealed class CachedHost(Func<Task<IHost>> build) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IHost? _host;

    public async Task<IHost> GetAsync()
    {
        if (Volatile.Read(ref _host) is { } ready)
        {
            return ready;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return _host ??= await build().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Containers live as long as the process; disposal exists for tests and analyzers.</summary>
    public void Dispose()
    {
        _gate.Dispose();
        _host?.Dispose();
    }
}
