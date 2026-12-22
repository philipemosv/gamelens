using System.Net;

using GameLens.Core.Reviews;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

using Polly;

namespace GameLens.Steam;

public static class SteamServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="ISteamReviewClient"/> with a resilience pipeline, outermost first:
    /// <list type="number">
    /// <item>Retry: exponential backoff with jitter, honors Retry-After, on 429/5xx/timeouts.</item>
    /// <item>Rate limiter: the shared token bucket. It sits inside the retry so every attempt,
    /// retries included, needs a token.</item>
    /// <item>Timeout: per attempt.</item>
    /// </list>
    /// The standard resilience handler is not used: its "rate limiter" limits concurrency, not
    /// rate, and its 30 s total timeout would cut off a long Retry-After.
    /// </summary>
    public static IHttpClientBuilder AddSteamReviewClient(
        this IServiceCollection services, Action<SteamOptions>? configure = null)
    {
        var options = services.AddOptions<SteamOptions>();
        if (configure is not null)
        {
            options.Configure(configure);
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<SteamMetrics>();
        services.TryAddSingleton(sp => new SteamRateLimiter(
            sp.GetRequiredService<IOptions<SteamOptions>>().Value));

        var builder = services.AddHttpClient<ISteamReviewClient, SteamReviewClient>((sp, client) =>
        {
            client.BaseAddress = sp.GetRequiredService<IOptions<SteamOptions>>().Value.BaseAddress;
            // The pipeline's per-attempt timeout applies instead; HttpClient's default 100 s
            // would also count the time spent waiting between retries.
            client.Timeout = Timeout.InfiniteTimeSpan;
        });

        builder.AddResilienceHandler("steam", static (pipeline, context) =>
        {
            var sp = context.ServiceProvider;
            var settings = sp.GetRequiredService<IOptions<SteamOptions>>().Value;
            var metrics = sp.GetRequiredService<SteamMetrics>();

            pipeline
                .AddRetry(new HttpRetryStrategyOptions
                {
                    MaxRetryAttempts = settings.MaxRetryAttempts,
                    BackoffType = DelayBackoffType.Exponential,
                    UseJitter = true,
                    Delay = settings.RetryBaseDelay,
                    ShouldRetryAfterHeader = true,
                    OnRetry = args =>
                    {
                        metrics.RetryScheduled(args.Outcome.Result?.StatusCode == HttpStatusCode.TooManyRequests);
                        return default;
                    },
                })
                .AddRateLimiter(sp.GetRequiredService<SteamRateLimiter>().Limiter)
                .AddTimeout(settings.AttemptTimeout);
        });

        return builder;
    }
}
