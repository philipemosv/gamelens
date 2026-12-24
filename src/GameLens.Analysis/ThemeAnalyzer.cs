using System.Globalization;
using System.Threading.RateLimiting;

using GameLens.Core.Analysis;

using Microsoft.Extensions.Logging;

namespace GameLens.Analysis;

public sealed class AnalyzerOptions
{
    public const string SectionName = "Analyzer";

    /// <summary>
    /// Whether warnings may quote review words (the copied words of a rejected merged text).
    /// False where logs are public: the evaluation in CI (D-052).
    /// </summary>
    public bool LogReviewExcerpts { get; set; } = true;

    /// <summary>Clusters per polarity. More than the 3 published themes, so generic clusters can be dropped.</summary>
    public int Clusters { get; set; } = 10;

    public int ThemesPerPolarity { get; set; } = 3;

    /// <summary>Specific groups (largest clusters first) the classifier chooses from; the 3 with the highest classified share are published.</summary>
    public int CandidatesPerPolarity { get; set; } = 5;

    /// <summary>Reviews per polarity labelled by the classifier to measure shares (about ±5 points at 95%).</summary>
    public int ClassifiedPerPolarity { get; set; } = 300;

    public int ClassifierReviewsPerCall { get; set; } = 20;

    /// <summary>Candidates with fewer classified reviews are noise and not published (about 3% of 300).</summary>
    public int MinClassifiedReviews { get; set; } = 10;

    /// <summary>
    /// Hard cap on new classifier calls, checked before each call. One call may take up to 3 rounds
    /// × DeepSeek:MaxAttempts requests; the estimate includes that.
    /// </summary>
    public int MaxClassifierCallsPerRun { get; set; } = 40;

    /// <summary>Reviews closest to the cluster centre sent to the theme writer.</summary>
    public int Representatives { get; set; } = 15;

    public int RepresentativeMaxChars { get; set; } = 600;

    public int EmbeddingConcurrency { get; set; } = 2;

    /// <summary>
    /// Pace of embedding calls (one call = one batch). Documented quotas did not hold on this Free
    /// plan account (Titan was throttled after ~67 calls in 10 s), so stay slow: with Cohere's 96
    /// texts per call, 1 call/s still embeds a whole sample in under a minute.
    /// </summary>
    public double EmbeddingRequestsPerSecond { get; set; } = 1;

    public int Seed { get; set; } = 20190322;

    public int StartMonths { get; set; } = 12;

    public int MinPerPolarity { get; set; } = 500;

    public int MaxPerPolarity { get; set; } = 2000;

    /// <summary>Hard cap: the run aborts before any call if new embeddings would exceed it.</summary>
    public long MaxEmbeddingTokensPerRun { get; set; } = 2_000_000;

    /// <summary>
    /// Hard cap on theme-writer calls not already cached, checked before each call. Each call may
    /// be retried by the writer (DeepSeek:MaxAttempts), which the cost estimate includes.
    /// </summary>
    public int MaxThemeCallsPerRun { get; set; } = 30;

    /// <summary>
    /// US$ per 1M tokens, for the estimate only. Default: Cohere Embed v4, the higher of the two
    /// prices in the public AWS price list for us-east-1 (0.10 / 0.12). Titan V2 is 0.02.
    /// </summary>
    public decimal EmbeddingPricePerMillionTokens { get; set; } = 0.12m;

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
    int MaxClassifierCalls,
    decimal EstimatedUsd);

/// <param name="Assignments">Classified review id → published theme id, or null (none, or a dropped candidate). Used by the evaluation.</param>
/// <param name="ThemeOrder">Published theme ids in discovery order (how the classifier numbered them).</param>
public sealed record AnalysisOutcome(AnalysisResult Result, IReadOnlyDictionary<string, string?> Assignments, IReadOnlyList<string> ThemeOrder);

public sealed class CostLimitExceededException(string message) : Exception(message);

public sealed class ThemeAnalysisException(string message) : Exception(message);

/// <summary>
/// Sample → embeddings → clusters per polarity → a name per cluster → names grouped by the
/// complaint or praise they describe. Share = reviews of the grouped clusters ÷ analysed reviews of that polarity ("main topic of"), with generic
/// clusters kept in the denominator so shares are never inflated.
/// </summary>
public sealed partial class ThemeAnalyzer(
    IEmbeddingClient embeddings,
    IThemeWriter writer,
    IThemeClassifier classifier,
    AnalyzerOptions options,
    ILogger<ThemeAnalyzer> logger)
{
    /// <summary>Longest wait for the last embedding flush (D-043).</summary>
    public static readonly TimeSpan FinalFlushTimeout = TimeSpan.FromSeconds(15);

    private const string PromptVersion = "theme-v1";
    private const string GroupingPromptVersion = "consolidate-v1";
    private const string ClassifyPromptVersion = "classify-v1";

    // One classifier call: 20 reviews of ≤1,000 chars plus 5 themes in, 20 short labels out.
    private const int EstimatedClassifierInputTokens = 6_000;
    private const int EstimatedClassifierOutputTokens = 600;
    private const int ClassifierReviewMaxChars = 1_000;

    // Rough size of one theme call: ~15 reviews of ≤600 chars plus instructions, and a short answer.
    private const int EstimatedThemeInputTokens = 3_000;
    private const int EstimatedThemeOutputTokens = 200;

    // One grouping call per polarity: ~10 short names in, groups with a few merged texts out.
    private const int EstimatedGroupingInputTokens = 1_500;
    private const int EstimatedGroupingOutputTokens = 1_000;

    /// <summary>Cache keys of every review of the sample, to preload from a shared store before <see cref="Plan"/>.</summary>
    public IReadOnlyList<string> EmbeddingKeys(ReviewSample sample) => [.. All(sample).Select(EmbeddingKey).Distinct(StringComparer.Ordinal)];

    /// <param name="attemptsPerCall">Most requests the writer may send per call (its retries), for a true worst case.</param>
    /// <param name="labelRounds">Most rounds a classifier call may take (skipped reviews asked again).</param>
    public AnalysisPlan Plan(ReviewSample sample, AnalysisCache cache, int attemptsPerCall = 1, int labelRounds = 3)
    {
        var missing = All(sample).Where(r => !cache.TryGetEmbedding(EmbeddingKey(r), out _)).ToList();
        var tokens = missing.Sum(r => (long)EstimateTokens(r.Text));
        var namingCalls = options.Clusters * 2;
        const int groupingCalls = 2;
        var themeCalls = namingCalls + groupingCalls;

        var classifierCalls = new[] { sample.Positive.Count, sample.Negative.Count }
            .Sum(n => (Math.Min(n, options.ClassifiedPerPolarity) + options.ClassifierReviewsPerCall - 1) / options.ClassifierReviewsPerCall);

        var usd = tokens / 1_000_000m * options.EmbeddingPricePerMillionTokens
            + attemptsPerCall * labelRounds * classifierCalls * (EstimatedClassifierInputTokens / 1_000_000m * options.ThemeInputPricePerMillionTokens
                + EstimatedClassifierOutputTokens / 1_000_000m * options.ThemeOutputPricePerMillionTokens)
            + attemptsPerCall * namingCalls * (EstimatedThemeInputTokens / 1_000_000m * options.ThemeInputPricePerMillionTokens
                + EstimatedThemeOutputTokens / 1_000_000m * options.ThemeOutputPricePerMillionTokens)
            + attemptsPerCall * groupingCalls * (EstimatedGroupingInputTokens / 1_000_000m * options.ThemeInputPricePerMillionTokens
                + EstimatedGroupingOutputTokens / 1_000_000m * options.ThemeOutputPricePerMillionTokens);
        return new AnalysisPlan(sample, missing.Count, tokens, themeCalls, classifierCalls, decimal.Round(usd, 4));
    }

    public Task<AnalysisOutcome> RunAsync(string gameName, AnalysisPlan plan, AnalysisCache cache, CancellationToken cancellationToken) =>
        RunAsync(gameName, plan, cache, afterPhase: null, cancellationToken);

    /// <param name="afterPhase">Called after the embeddings and after each polarity: the functions record what was spent so far (D-048).</param>
    public async Task<AnalysisOutcome> RunAsync(
        string gameName, AnalysisPlan plan, AnalysisCache cache, Func<CancellationToken, Task>? afterPhase, CancellationToken cancellationToken)
    {
        async Task PhaseDone()
        {
            if (afterPhase is not null)
            {
                await afterPhase(cancellationToken).ConfigureAwait(false);
            }
        }

        // Guards first: nothing is called if the run would go over budget.
        if (plan.EmbeddingTokens > options.MaxEmbeddingTokensPerRun)
        {
            throw new CostLimitExceededException(string.Create(CultureInfo.InvariantCulture,
                $"{plan.EmbeddingTokens:N0} embedding tokens exceed Analyzer:MaxEmbeddingTokensPerRun ({options.MaxEmbeddingTokensPerRun:N0})."));
        }

        await EmbedMissingAsync(plan.Sample, cache, cancellationToken).ConfigureAwait(false);
        await PhaseDone().ConfigureAwait(false);

        var budget = new CallBudget(options.MaxThemeCallsPerRun, "Analyzer:MaxThemeCallsPerRun");
        var classifierBudget = new CallBudget(options.MaxClassifierCallsPerRun, "Analyzer:MaxClassifierCallsPerRun");
        var themeOrder = new List<string>();
        var themeCalls = 0;
        var models = new SortedSet<string>(StringComparer.Ordinal);
        var assignments = new Dictionary<string, string?>(StringComparer.Ordinal);
        async Task<List<AnalysedTheme>> ThemesFor(Polarity polarity, IReadOnlyList<SampledReview> reviews)
        {
            var (themes, calls) = await FindThemesAsync(gameName, polarity, reviews, cache, models, budget, classifierBudget, assignments, themeOrder, cancellationToken).ConfigureAwait(false);
            themeCalls += calls;
            return themes;
        }

        var complaints = await ThemesFor(Polarity.Negative, plan.Sample.Negative).ConfigureAwait(false);
        await PhaseDone().ConfigureAwait(false);
        var praise = await ThemesFor(Polarity.Positive, plan.Sample.Positive).ConfigureAwait(false);
        await PhaseDone().ConfigureAwait(false);
        LogDone(complaints.Count, praise.Count, themeCalls, classifierBudget.Used);

        return new AnalysisOutcome(new AnalysisResult(
            plan.Sample.From,
            plan.Sample.To,
            plan.Sample.Positive.Count + plan.Sample.Negative.Count,
            plan.Sample.Positive.Count,
            plan.Sample.Negative.Count,
            embeddings.ModelKey,
            string.Join(",", models),
            complaints,
            praise), assignments, themeOrder);
    }

    /// <summary>Embeds the reviews of the sample that the cache lacks (paid): used to build an evaluation fixture.</summary>
    public Task EmbedAsync(AnalysisPlan plan, AnalysisCache cache, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.EmbeddingTokens > options.MaxEmbeddingTokensPerRun
            ? throw new CostLimitExceededException(string.Create(CultureInfo.InvariantCulture,
                $"{plan.EmbeddingTokens:N0} embedding tokens exceed Analyzer:MaxEmbeddingTokensPerRun ({options.MaxEmbeddingTokensPerRun:N0})."))
            : EmbedMissingAsync(plan.Sample, cache, cancellationToken);
    }

    /// <summary>The cached vector of every review of the sample, keyed like the cache; throws if one is missing.</summary>
    public IReadOnlyList<KeyValuePair<string, float[]>> SampleEmbeddings(ReviewSample sample, AnalysisCache cache) =>
        [.. All(sample).Select(EmbeddingKey).Distinct(StringComparer.Ordinal).Select(key => cache.TryGetEmbedding(key, out var vector)
            ? KeyValuePair.Create(key, vector)
            : throw new InvalidDataException("A review of the sample has no embedding; embed first."))];

    /// <summary>Model and settings of the embeddings: part of every embedding key.</summary>
    public string EmbeddingModelKey => embeddings.ModelKey;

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
            var batches = missing.Chunk(Math.Max(1, embeddings.MaxBatchSize));
            await Parallel.ForEachAsync(batches, parallel, async (batch, ct) =>
            {
                using var lease = await limiter.AcquireAsync(1, ct).ConfigureAwait(false);
                var vectors = await embeddings.EmbedAsync([.. batch.Select(r => r.Text)], ct).ConfigureAwait(false);
                if (vectors.Count != batch.Length)
                {
                    throw new InvalidDataException($"Embedding client returned {vectors.Count} vectors for {batch.Length} texts.");
                }

                for (var i = 0; i < batch.Length; i++)
                {
                    cache.AddEmbedding(EmbeddingKey(batch[i]), vectors[i]);
                }

                var after = Interlocked.Add(ref done, batch.Length);
                var before = after - batch.Length;
                if (after / 100 != before / 100)
                {
                    // A kill or power cut loses at most about 100 paid vectors.
                    await cache.FlushEmbeddingsAsync(ct).ConfigureAwait(false);
                }

                if (after / 250 != before / 250)
                {
                    LogEmbeddingProgress(after, missing.Count);
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            // Keep whatever was paid for, even if the run fails or is cancelled. Bounded: a database
            // still resuming must not eat the deadline margin; on failure the vectors go to the file.
            using var bounded = new CancellationTokenSource(FinalFlushTimeout);
            await cache.FlushEmbeddingsAsync(bounded.Token).ConfigureAwait(false);
        }
    }

    private async Task<(List<AnalysedTheme> Themes, int Calls)> FindThemesAsync(
        string gameName,
        Polarity polarity,
        IReadOnlyList<SampledReview> reviews,
        AnalysisCache cache,
        SortedSet<string> models,
        CallBudget budget,
        CallBudget classifierBudget,
        Dictionary<string, string?> assignments,
        List<string> themeOrder,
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

        // 1. Every cluster gets a name (cached per cluster).
        var candidates = new List<CandidateTheme>();

        var calls = 0;
        foreach (var (index, members) in clusters)
        {
            var representatives = members
                .OrderBy(i => KMeans.SquaredDistance(vectors[i], clustering.Centroids[index]))
                .ThenBy(i => reviews[i].Id, StringComparer.Ordinal)
                .Take(options.Representatives)
                .Select(i => Truncate(reviews[i].Text, options.RepresentativeMaxChars))
                .ToList();
            var request = new ThemeRequest(gameName, polarity, representatives);

            var key = AnalysisCache.Key([PromptVersion, writer.ModelKey, gameName, polarity.ToString(), .. representatives]);
            // Cached text is checked again: validation rules may have become stricter since it was saved.
            var draft = cache.GetTheme(key);
            if (draft is not null && ThemeValidator.Validate(draft, representatives).Count > 0)
            {
                draft = null;
            }

            if (draft is null)
            {
                calls++;
                budget.Take();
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
            if (draft.Specific)
            {
                candidates.Add(new CandidateTheme(draft.Title.Trim(), draft.Summary.Trim(), members.Count, representatives));
            }
        }

        if (candidates.Count == 0)
        {
            throw new ThemeAnalysisException($"No specific {polarity} theme among {clusters.Count} clusters.");
        }

        // 2. Names that describe the same complaint or praise are grouped (one call, cached).
        var (grouping, called) = await GroupAsync(new ThemeGroupingRequest(gameName, polarity, candidates), cache, budget, cancellationToken).ConfigureAwait(false);
        calls += called;
        if (grouping.Groups.Count > 0 && candidates.Count > 1)
        {
            models.Add(grouping.Model);
        }

        // 3. Candidates: the largest specific groups, in discovery order (cluster total, ties by first member).
        var groups = grouping.Groups
            .Select(g => (Group: g, Reviews: g.Members.Sum(m => candidates[m].Reviews), First: g.Members.Min()))
            .ToList();
        foreach (var (group, size, _) in groups)
        {
            var names = string.Join(" + ", group.Members.Select(m => $"\"{candidates[m].Title}\""));
            if (!group.Specific)
            {
                LogDropped(polarity, names, size);
            }
            else if (group.Members.Count > 1)
            {
                LogMerged(polarity, names, group.Title!, size);
            }
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var picked = new List<(string Id, string Title, string Summary)>();
        foreach (var (group, _, _) in groups.Where(g => g.Group.Specific).OrderByDescending(g => g.Reviews).ThenBy(g => g.First).Take(options.CandidatesPerPolarity))
        {
            var single = group.Members.Count == 1 ? candidates[group.Members[0]] : null;
            var title = single?.Title ?? group.Title!.Trim();
            var summary = single?.Summary ?? group.Summary!.Trim();
            var id = Slug.From(title);
            for (var n = 2; !ids.Add(id); n++)
            {
                id = $"{Slug.From(title)}-{n}";
            }

            picked.Add((id, title, summary));
        }

        if (picked.Count == 0)
        {
            throw new ThemeAnalysisException($"Every {polarity} theme was judged generic when grouped.");
        }

        // 4. Shares from classification (D-036): a uniform sample of the polarity, every review labelled
        //    with its main candidate or none. Cluster sizes overstated shares: every review had a cluster.
        var classified = SampleForClassification(reviews, polarity);
        var judgeThemes = picked.Select((t, i) => new JudgeTheme(i + 1, t.Title, t.Summary)).ToList();
        var labels = new List<JudgeLabel>();
        foreach (var batch in classified.Chunk(options.ClassifierReviewsPerCall))
        {
            var request = new JudgeRequest(gameName, polarity, judgeThemes, [.. batch.Select(r => Truncate(r.Text, ClassifierReviewMaxChars))]);
            var answer = await ClassifyAsync(request, cache, classifierBudget, cancellationToken).ConfigureAwait(false);
            models.Add(answer.Model);
            labels.AddRange(answer.Labels);
        }

        var selected = ClassifiedShares.Select(picked.Count, labels, options.MinClassifiedReviews, options.ThemesPerPolarity);
        if (selected.Count == 0)
        {
            throw new ThemeAnalysisException(
                $"No {polarity} candidate is the main topic of at least {options.MinClassifiedReviews} of {labels.Count} classified reviews.");
        }

        var themes = selected.Select(c => new AnalysedTheme(picked[c.Index].Id, picked[c.Index].Title, picked[c.Index].Summary, c.Share, c.Reviews)).ToList();
        themeOrder.AddRange(selected.OrderBy(c => c.Index).Select(c => picked[c.Index].Id));
        var published = selected.Select(c => c.Index + 1).ToHashSet();
        for (var i = 0; i < classified.Count; i++)
        {
            assignments[classified[i].Id] = published.Contains(labels[i].Main) ? picked[labels[i].Main - 1].Id : null;
        }

        var none = labels.Count(l => l.Main == 0);
        LogClassified(polarity, labels.Count, none, picked.Count - selected.Count);
        return (themes, calls);
    }

    /// <summary>Seeded uniform sample of the whole polarity (generic and dropped clusters included), in id order.</summary>
    private List<SampledReview> SampleForClassification(IReadOnlyList<SampledReview> reviews, Polarity polarity)
    {
        var random = new Random(options.Seed + 1000 + (int)polarity);
        return [.. reviews.OrderBy(r => r.Id, StringComparer.Ordinal).OrderBy(_ => random.Next())
            .Take(options.ClassifiedPerPolarity).OrderBy(r => r.Id, StringComparer.Ordinal)];
    }

    private async Task<JudgeAnswer> ClassifyAsync(JudgeRequest request, AnalysisCache cache, CallBudget budget, CancellationToken cancellationToken)
    {
        var key = AnalysisCache.Key(
        [
            ClassifyPromptVersion, classifier.ModelKey, request.GameName, request.Polarity.ToString(),
            .. request.Themes.SelectMany(t => new[] { t.Title, t.Summary }), "\u001e", .. request.Reviews,
        ]);
        var answer = cache.GetEval(key, AnalysisJson.Context.JudgeAnswer);
        if (answer is not null && JudgeValidator.Validate(answer, request).Count == 0)
        {
            return answer;
        }

        budget.Take();
        answer = await classifier.LabelAsync(request, cancellationToken).ConfigureAwait(false);
        var errors = JudgeValidator.Validate(answer, request);
        if (errors.Count > 0)
        {
            throw new ThemeAnalysisException($"Classifier answer rejected ({request.Polarity}): {string.Join("; ", errors)}.");
        }

        await cache.SaveEvalAsync(key, answer, AnalysisJson.Context.JudgeAnswer, cancellationToken).ConfigureAwait(false);
        return answer;
    }

    private async Task<(ThemeGrouping Grouping, int Calls)> GroupAsync(ThemeGroupingRequest request, AnalysisCache cache, CallBudget budget, CancellationToken cancellationToken)
    {
        if (request.Themes.Count == 1)
        {
            return (new ThemeGrouping([new ThemeGroup([0], true, null, null)], ""), 0);
        }

        var key = AnalysisCache.Key(
        [
            GroupingPromptVersion, writer.GroupingModelKey, request.GameName, request.Polarity.ToString(),
            .. request.Themes.SelectMany(t => new[] { t.Title, t.Summary, t.Reviews.ToString(CultureInfo.InvariantCulture) }),
        ]);
        var grouping = cache.GetGrouping(key);
        var calls = 0;
        if (grouping is null)
        {
            calls = 1;
            budget.Take();
            grouping = await writer.GroupAsync(request, cancellationToken).ConfigureAwait(false);
        }

        // The answer is cached as given; the repair is deterministic, so it is applied again on every read (D-050).
        if (calls > 0)
        {
            await cache.SaveGroupingAsync(key, grouping, cancellationToken).ConfigureAwait(false);
        }

        var (repaired, repairs) = ThemeGroupingValidator.Repair(grouping, request);
        if (repairs.Count > 0)
        {
            LogGroupingRepaired(request.Polarity, string.Join("; ", repairs));
        }

        var (spread, moves) = ThemeGroupingValidator.Spread(repaired, request, options.ThemesPerPolarity);
        if (moves.Count > 0)
        {
            LogGroupingSpread(request.Polarity, options.ThemesPerPolarity, string.Join("; ", moves));
        }

        grouping = spread;
        var (settled, replaced) = ThemeGroupingValidator.Settle(grouping, request, options.LogReviewExcerpts);
        foreach (var problem in replaced)
        {
            LogGroupTextReplaced(request.Polarity, problem);
        }

        return (settled, calls);
    }

    /// <summary>New (uncached) theme calls allowed in one run. Per run, not per analyzer, so the analyzer stays reusable.</summary>
    private sealed class CallBudget(int max, string setting)
    {
        public int Used { get; private set; }

        public void Take()
        {
            if (++Used > max)
            {
                throw new CostLimitExceededException(string.Create(CultureInfo.InvariantCulture,
                    $"More than {setting} ({max}) new calls; stopped before the next one."));
            }
        }
    }

    private string EmbeddingKey(SampledReview review) => AnalysisCache.Key(embeddings.ModelKey, review.Text);

    private static IEnumerable<SampledReview> All(ReviewSample sample) => sample.Positive.Concat(sample.Negative);

    /// <summary>About 4 characters per token for English text: an estimate, not the model's tokenizer.</summary>
    internal static int EstimateTokens(string text) => (text.Length + 3) / 4;

    /// <summary>Cuts at <paramref name="max"/> chars without splitting a surrogate pair (emoji).</summary>
    internal static string Truncate(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        return char.IsHighSurrogate(text[max - 1]) ? text[..(max - 1)] : text[..max];
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Embedding {Missing} reviews ({Cached} already cached)")]
    private partial void LogEmbedding(int missing, int cached);

    [LoggerMessage(Level = LogLevel.Information, Message = "Embedded {Done}/{Total}")]
    private partial void LogEmbeddingProgress(int done, int total);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Polarity} cluster of {Size}: specific={Specific} \"{Title}\"")]
    private partial void LogCluster(Polarity polarity, int size, bool specific, string title);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Polarity} merged {Names} into \"{Title}\" ({Size} reviews)")]
    private partial void LogMerged(Polarity polarity, string names, string title, int size);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Polarity} grouping repaired (each theme kept once, missing ones on their own): {Problems}")]
    private partial void LogGroupingRepaired(Polarity polarity, string problems);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Polarity} grouping split to reach {Minimum} specific groups: {Moves}")]
    private partial void LogGroupingSpread(Polarity polarity, int minimum, string moves);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Polarity} merged text rejected, the largest theme's text is used instead: {Problem}")]
    private partial void LogGroupTextReplaced(Polarity polarity, string problem);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Polarity} dropped as generic when grouped: {Names} ({Size} reviews)")]
    private partial void LogDropped(Polarity polarity, string names, int size);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Polarity} classified {Count} reviews: {None} about none of the candidates; {Dropped} candidates dropped")]
    private partial void LogClassified(Polarity polarity, int count, int none, int dropped);

    [LoggerMessage(Level = LogLevel.Information, Message = "Themes: {Complaints} complaints, {Praise} praise; {Calls} new naming/grouping calls, {ClassifierCalls} new classifier calls")]
    private partial void LogDone(int complaints, int praise, int calls, int classifierCalls);
}
