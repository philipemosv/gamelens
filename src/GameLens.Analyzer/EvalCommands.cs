using System.Globalization;

using Amazon.BedrockRuntime;

using GameLens.Analysis;
using GameLens.DeepSeek;

using Microsoft.Extensions.DependencyInjection;

namespace GameLens.Analyzer;

/// <summary>
/// The AI evaluation as a regression check (D-052).
/// <c>--make-fixture</c> (owner, local, pays for missing embeddings) freezes a review sample and its vectors;
/// <c>--eval-ci</c> (GitHub Actions) runs <see cref="EvalRunner"/> on it.
/// </summary>
internal static class EvalCommands
{
    public static async Task<int> MakeFixtureAsync(IServiceProvider services, uint appId, string name, string rawDirectory, string cacheDirectory,
        string outDirectory, bool dryRun, CancellationToken cancellationToken)
    {
        var options = services.GetRequiredService<AnalyzerOptions>();
        var analyzer = services.GetRequiredService<ThemeAnalyzer>();
        try
        {
            var sample = ReviewSampler.Draw(AnalysisJson.ReadReviews(rawDirectory), options.Sample);
            using var cache = new AnalysisCache(cacheDirectory);
            var plan = analyzer.Plan(sample, cache, services.GetRequiredService<DeepSeekOptions>().MaxAttempts);
            var embeddingUsd = plan.EmbeddingTokens / 1_000_000m * options.EmbeddingPricePerMillionTokens;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"""
                {name}: fixture of {sample.Positive.Count:N0} positive and {sample.Negative.Count:N0} negative reviews
                  to embed: {plan.ReviewsToEmbed:N0} reviews, ~{plan.EmbeddingTokens:N0} tokens, ~US$ {embeddingUsd:F4} (rest cached in {cacheDirectory})
                """));
            if (dryRun)
            {
                Console.WriteLine("Dry run: no call made.");
                return 0;
            }

            await analyzer.EmbedAsync(plan, cache, cancellationToken);
            await cache.FlushEmbeddingsAsync(cancellationToken);
            var info = new EvalFixtureInfo(EvalFixture.Version, appId, name, analyzer.EmbeddingModelKey, Path.GetFileName(Path.GetFullPath(rawDirectory)),
                DateOnly.FromDateTime(DateTime.UtcNow), sample);
            await EvalFixture.WriteAsync(outDirectory, info, analyzer.SampleEmbeddings(sample, cache), cancellationToken);
        }
        catch (Exception ex) when (ex is InsufficientReviewsException or CostLimitExceededException or AmazonBedrockRuntimeException
            or Amazon.Runtime.AmazonClientException or InvalidDataException or System.Text.Json.JsonException or IOException)
        {
            await Console.Error.WriteLineAsync($"Failed: {ex.Message} Embeddings done so far are cached.");
            return 1;
        }

        Console.WriteLine($"Written {outDirectory}. It holds review text: never commit it (eval/ ignores everything but thresholds.json).");
        Console.WriteLine($"Pin these in eval/thresholds.json, then upload both files to s3://<data bucket>/eval/{appId}/:");
        foreach (var file in EvalFixture.Files)
        {
            Console.WriteLine($"  \"{file}\": \"{EvalFixture.Sha256(Path.Combine(outDirectory, file))}\"");
        }

        return 0;
    }

    public static async Task<int> EvaluateFixtureAsync(IServiceProvider services, uint appId, string fixtureDirectory, string thresholdsPath, string outDirectory,
        CancellationToken cancellationToken)
    {
        var deepSeek = services.GetRequiredService<DeepSeekOptions>();
        if (string.IsNullOrWhiteSpace(deepSeek.ApiKey))
        {
            // An empty environment secret is a setup error, not a DeepSeek outage.
            await Console.Error.WriteLineAsync("DeepSeek:ApiKey is empty: set DEEPSEEK_API_KEY_CI in the eval environment.");
            return EvalGate.ExitConfiguration;
        }

        var runner = ActivatorUtilities.CreateInstance<EvalRunner>(services);
        return await runner.RunAsync(new EvalRunRequest(appId, fixtureDirectory, thresholdsPath, outDirectory,
            services.GetRequiredService<IEmbeddingClient>().ModelKey, deepSeek.MaxAttempts), cancellationToken);
    }
}
