using System.Globalization;
using System.Threading.RateLimiting;

using GameLens.Core.Analysis;

using Microsoft.Extensions.Logging;

namespace GameLens.Analysis;

public sealed class AnalyzerOptions
{
    public const string SectionName = "Analyzer";

    /// <summary>Clusters per polarity. More than the 3 published themes, so generic clusters can be dropped.</summary>
    public int Clusters { get; set; } = 10;

    public int ThemesPerPolarity { get; set; } = 3;

    /// <summary>Reviews closest to the cluster centre sent to the theme writer.</summary>
    public int Representatives { get; set; } = 15;

    public int RepresentativeMaxChars { get; set; } = 600;

    public int EmbeddingConcurrency { get; set; } = 2;

    /// <summary>
    /// Pace of embedding calls. The documented Titan quota is 6,000/min, but new and Free plan
    /// accounts get far less (the first real run was throttled after ~67 calls in 10 s).
    /// </summary>
    public double EmbeddingRequestsPerSecond { get; set; } = 1;

    public int Seed { get; set; } = 20190322;

    public int StartMonths { get; set; } = 12;

    public int MinPerPolarity { get; set; } = 500;

    public int MaxPerPolarity { get; set; } = 2000;

    /// <summary>Hard cap: the run aborts before any call if new embeddings would exceed it.</summary>
    public long MaxEmbeddingTokensPerRun { get; set; } = 2_000_000;

    /// <summary>Hard cap on theme-writer calls not already cached.</summary>
    public int MaxThemeCallsPerRun { get; set; } = 30;

    /// <summary>US$ per 1M tokens, for the estimate only (Titan V2, us-east-1, on-demand).</summary>
    public decimal EmbeddingPricePerMillionTokens { get; set; } = 0.02m;

    /// <summary>Worst case (peak) prices of the theme model, for the estimate only.</summary>
    public decimal ThemeInputPricePerMillionTokens { get; set; } = 0.30m;

    public decimal ThemeOutputPricePerMillionTokens { get; set; } = 1.20m;

    public SampleOptions Sample => new(StartMonths, MinPerPolarity, MaxPerPolarity, Seed);
}

/// <summary>What a run would do and cost. Computed before any paid call.</summary>
public sealed record AnalysisPlan(
    ReviewSample Sample,
    int ReviewsToEmbed,
    long EmbeddingTokens,
    int MaxThemeCalls,
    decimal EstimatedUsd);

public sealed class CostLimitExceededException(string message) : Exception(message);

public sealed class ThemeAnalysisException(string message) : Exception(message);

/// <summary>
/// Sample → embeddings → clusters per polarity → a name for the largest specific clusters.
/// Share = cluster size ÷ analysed reviews of that polarity ("main topic of"), with generic
/// clusters kept in the denominator so shares are never inflated.
/// </summary>
public sealed partial class ThemeAnalyzer(
    IEmbeddingClient embeddings,
    IThemeWriter writer,
    AnalyzerOptions options,
    ILogger<ThemeAnalyzer> logger)
{
    private const string PromptVersion = "theme-v1";

    // Rough size of one theme call: ~15 reviews of ≤600 chars plus instructions, and a short answer.
    private const int EstimatedThemeInputTokens = 3_000;
    private const int EstimatedThemeOutputTokens = 200;

    public AnalysisPlan Plan(ReviewSample sample, AnalysisCache cache)
    {
        var missing = All(sample).Where(r => !cache.TryGetEmbedding(EmbeddingKey(r), out _)).ToList();
        var tokens = missing.Sum(r => (long)EstimateTokens(r.Text));
        var themeCalls = options.Clusters * 2;

        var usd = tokens / 1_000_000m * options.EmbeddingPricePerMillionTokens
            + themeCalls * (EstimatedThemeInputTokens / 1_000_000m * options.ThemeInputPricePerMillionTokens
                + EstimatedThemeOutputTokens / 1_000_000m * options.ThemeOutputPricePerMillionTokens);
        return new AnalysisPlan(sample, missing.Count, tokens, themeCalls, decimal.Round(usd, 4));
    }

    public async Task<AnalysisResult> RunAsync(string gameName, AnalysisPlan plan, AnalysisCache cache, CancellationToken cancellationToken)
    {
        // Guards first: nothing is called if the run would go over budget.
        if (plan.EmbeddingTokens > options.MaxEmbeddingTokensPerRun)
        {
            throw new CostLimitExceededException(string.Create(CultureInfo.InvariantCulture,
                $"{plan.EmbeddingTokens:N0} embedding tokens exceed Analyzer:MaxEmbeddingTokensPerRun ({options.MaxEmbeddingTokensPerRun:N0})."));
        }

        if (plan.MaxThemeCalls > options.MaxThemeCallsPerRun)
        {
            throw new CostLimitExceededException(string.Create(CultureInfo.InvariantCulture,
                $"Up to {plan.MaxThemeCalls} theme calls exceed Analyzer:MaxThemeCallsPerRun ({options.MaxThemeCallsPerRun})."));
        }

        await EmbedMissingAsync(plan.Sample, cache, cancellationToken).ConfigureAwait(false);

        var themeCalls = 0;
        var models = new SortedSet<string>(StringComparer.Ordinal);
        async Task<List<AnalysedTheme>> ThemesFor(Polarity polarity, IReadOnlyList<SampledReview> reviews)
        {
            var (themes, calls) = await FindThemesAsync(gameName, polarity, reviews, cache, models, cancellationToken).ConfigureAwait(false);
            themeCalls += calls;
            return themes;
        }

        var complaints = await ThemesFor(Polarity.Negative, plan.Sample.Negative).ConfigureAwait(false);
        var praise = await ThemesFor(Polarity.Positive, plan.Sample.Positive).ConfigureAwait(false);
        LogDone(complaints.Count, praise.Count, themeCalls);

        return new AnalysisResult(
            plan.Sample.From,
            plan.Sample.To,
            plan.Sample.Positive.Count + plan.Sample.Negative.Count,
            plan.Sample.Positive.Count,
            plan.Sample.Negative.Count,
            embeddings.ModelKey,
            string.Join(",", models),
            complaints,
            praise);
    }

    private async Task EmbedMissingAsync(ReviewSample sample, AnalysisCache cache, CancellationToken cancellationToken)
    {
        var missing = All(sample).Where(r => !cache.TryGetEmbedding(EmbeddingKey(r), out _)).ToList();
        LogEmbedding(missing.Count, sample.Positive.Count + sample.Negative.Count - missing.Count);
        var done = 0;
        try
        {
            // The AWS SDK retries throttling itself (adaptive mode); this only sets the pace.
            using var limiter = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
            {
                TokenLimit = Math.Max(1, (int)Math.Ceiling(options.EmbeddingRequestsPerSecond)),
                TokensPerPeriod = Math.Max(1, (int)Math.Ceiling(options.EmbeddingRequestsPerSecond)),
                ReplenishmentPeriod = TimeSpan.FromSeconds(Math.Ceiling(options.EmbeddingRequestsPerSecond) / options.EmbeddingRequestsPerSecond),
                QueueLimit = int.MaxValue,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                AutoReplenishment = true,
            });
            var parallel = new ParallelOptions { MaxDegreeOfParallelism = options.EmbeddingConcurrency, CancellationToken = cancellationToken };
            await Parallel.ForEachAsync(missing, parallel, async (review, ct) =>
            {
                using var lease = await limiter.AcquireAsync(1, ct).ConfigureAwait(false);
                var embedding = await embeddings.EmbedAsync(review.Text, ct).ConfigureAwait(false);
                cache.AddEmbedding(EmbeddingKey(review), embedding.Vector);
                if (Interlocked.Increment(ref done) % 250 == 0)
                {
                    LogEmbeddingProgress(done, missing.Count);
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            // Keep whatever was paid for, even if the run fails or is cancelled.
            await cache.FlushEmbeddingsAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task<(List<AnalysedTheme> Themes, int Calls)> FindThemesAsync(
        string gameName,
        Polarity polarity,
        IReadOnlyList<SampledReview> reviews,
        AnalysisCache cache,
        SortedSet<string> models,
        CancellationToken cancellationToken)
    {
        var vectors = reviews.Select(r => cache.TryGetEmbedding(EmbeddingKey(r), out var v)
            ? v
            : throw new InvalidOperationException($"Missing embedding for review {r.Id}.")).ToList();
        var clustering = KMeans.Cluster(vectors, options.Clusters, options.Seed + (int)polarity);

        // Largest clusters first; ties broken by cluster index for determinism.
        var clusters = Enumerable.Range(0, options.Clusters)
            .Select(c => (Index: c, Members: Enumerable.Range(0, reviews.Count).Where(i => clustering.Assignments[i] == c).ToList()))
            .Where(c => c.Members.Count > 0)
            .OrderByDescending(c => c.Members.Count)
            .ThenBy(c => c.Index)
            .ToList();

        var themes = new List<AnalysedTheme>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var calls = 0;
        foreach (var (index, members) in clusters)
        {
            if (themes.Count == options.ThemesPerPolarity)
            {
                break;
            }

            var representatives = members
                .OrderBy(i => KMeans.SquaredDistance(vectors[i], clustering.Centroids[index]))
                .ThenBy(i => reviews[i].Id, StringComparer.Ordinal)
                .Take(options.Representatives)
                .Select(i => Truncate(reviews[i].Text, options.RepresentativeMaxChars))
                .ToList();
            var request = new ThemeRequest(gameName, polarity, representatives);

            var key = AnalysisCache.Key([PromptVersion, writer.ModelKey, gameName, polarity.ToString(), .. representatives]);
            var draft = cache.GetTheme(key);
            if (draft is null)
            {
                calls++;
                draft = await writer.DescribeAsync(request, cancellationToken).ConfigureAwait(false);
                var errors = ThemeValidator.Validate(draft, representatives);
                if (errors.Count > 0)
                {
                    throw new ThemeAnalysisException($"Theme writer output rejected ({polarity}): {string.Join("; ", errors)}.");
                }

                await cache.SaveThemeAsync(key, draft, cancellationToken).ConfigureAwait(false);
            }

            models.Add(draft.Model);
            LogCluster(polarity, members.Count, draft.Specific, draft.Title);
            if (!draft.Specific)
            {
                continue;
            }

            var id = Slug.From(draft.Title);
            for (var n = 2; !ids.Add(id); n++)
            {
                id = $"{Slug.From(draft.Title)}-{n}";
            }

            var share = Math.Round((double)members.Count / reviews.Count, 3, MidpointRounding.AwayFromZero);
            themes.Add(new AnalysedTheme(id, draft.Title.Trim(), draft.Summary.Trim(), share, members.Count));
        }

        if (themes.Count == 0)
        {
            throw new ThemeAnalysisException($"No specific {polarity} theme among {clusters.Count} clusters.");
        }

        return (themes, calls);
    }

    private string EmbeddingKey(SampledReview review) => AnalysisCache.Key(embeddings.ModelKey, review.Text);

    private static IEnumerable<SampledReview> All(ReviewSample sample) => sample.Positive.Concat(sample.Negative);

    /// <summary>About 4 characters per token for English text: an estimate, not the model's tokenizer.</summary>
    internal static int EstimateTokens(string text) => (text.Length + 3) / 4;

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];

    [LoggerMessage(Level = LogLevel.Information, Message = "Embedding {Missing} reviews ({Cached} already cached)")]
    private partial void LogEmbedding(int missing, int cached);

    [LoggerMessage(Level = LogLevel.Information, Message = "Embedded {Done}/{Total}")]
    private partial void LogEmbeddingProgress(int done, int total);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Polarity} cluster of {Size}: specific={Specific} \"{Title}\"")]
    private partial void LogCluster(Polarity polarity, int size, bool specific, string title);

    [LoggerMessage(Level = LogLevel.Information, Message = "Themes: {Complaints} complaints, {Praise} praise; {Calls} new theme calls")]
    private partial void LogDone(int complaints, int praise, int calls);
}
