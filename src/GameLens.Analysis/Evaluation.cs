using System.Globalization;
using System.Text;

using GameLens.Core.Analysis;

namespace GameLens.Analysis;

/// <summary>One theme as the judge sees it: number (1..n), title and summary. No share, no pipeline label.</summary>
public sealed record JudgeTheme(int Number, string Title, string Summary);

/// <param name="Reviews">Untrusted review texts, numbered 1..n in the prompt.</param>
public sealed record JudgeRequest(string GameName, Polarity Polarity, IReadOnlyList<JudgeTheme> Themes, IReadOnlyList<string> Reviews);

/// <param name="Main">Theme number that is the review's main topic, or 0 for none of them.</param>
/// <param name="Also">Other theme numbers the review also mentions.</param>
public sealed record JudgeLabel(int Main, IReadOnlyList<int> Also);

/// <param name="Labels">One per review, same order as the request.</param>
public sealed record JudgeAnswer(IReadOnlyList<JudgeLabel> Labels, string Model);

/// <param name="Reviews">Review numbers (1..n) that are mainly about this topic.</param>
public sealed record MissedTopic(string Title, string Summary, IReadOnlyList<int> Reviews);

public sealed record MissedTopicsAnswer(IReadOnlyList<MissedTopic> Topics, string Model);

/// <summary>A stronger model that labels reviews against the published themes. Implemented by DeepSeek with thinking.</summary>
public interface IThemeJudge
{
    /// <summary>Model and settings: part of the evaluation cache key.</summary>
    string ModelKey { get; }

    Task<JudgeAnswer> LabelAsync(JudgeRequest request, CancellationToken cancellationToken);

    /// <summary>Up to 3 frequent topics in the reviews that none of the themes covers.</summary>
    Task<MissedTopicsAnswer> FindMissedAsync(JudgeRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Labels each review with its main theme or none, to measure shares (D-036). Same contract as the
/// judge's labelling, but a cheaper mode: DeepSeek without thinking.
/// </summary>
public interface IThemeClassifier
{
    /// <summary>Model and settings: part of the classification cache key.</summary>
    string ModelKey { get; }

    Task<JudgeAnswer> LabelAsync(JudgeRequest request, CancellationToken cancellationToken);
}

/// <summary>A candidate theme picked by share: its index in discovery order, how many classified reviews have it as main topic, and the share.</summary>
public sealed record ClassifiedTheme(int Index, int Reviews, double Share);

public static class ClassifiedShares
{
    /// <summary>
    /// Share = reviews whose main theme is T ÷ all classified reviews, so reviews about none of the
    /// candidates, or about a dropped one, stay in the denominator. Themes under
    /// <paramref name="minReviews"/> are noise and dropped; the rest ordered by count (ties: discovery order).
    /// </summary>
    public static IReadOnlyList<ClassifiedTheme> Select(int candidates, IReadOnlyList<JudgeLabel> labels, int minReviews, int take)
    {
        if (labels.Count == 0)
        {
            return [];
        }

        return [.. Enumerable.Range(0, candidates)
            .Select(i => (Index: i, Count: labels.Count(l => l.Main == i + 1)))
            .Where(c => c.Count >= minReviews)
            .OrderByDescending(c => c.Count)
            .ThenBy(c => c.Index)
            .Take(take)
            .Select(c => new ClassifiedTheme(c.Index, c.Count, Math.Round((double)c.Count / labels.Count, 3, MidpointRounding.AwayFromZero)))];
    }
}

public static class JudgeValidator
{
    public const int MaxMissedTopics = 3;

    public static IReadOnlyList<string> Validate(JudgeAnswer answer, JudgeRequest request)
    {
        var errors = new List<string>();
        if (answer.Labels.Count != request.Reviews.Count)
        {
            errors.Add($"{answer.Labels.Count} labels for {request.Reviews.Count} reviews");
        }

        foreach (var (label, i) in answer.Labels.Select((l, i) => (l, i + 1)))
        {
            if (label.Main < 0 || label.Main > request.Themes.Count)
            {
                errors.Add($"review {i}: unknown theme {label.Main}");
            }

            if (label.Also.Any(a => a < 1 || a > request.Themes.Count))
            {
                errors.Add($"review {i}: unknown theme in also");
            }
        }

        return errors;
    }

    /// <summary>Missed topics end up in a committed document, so their text gets the same checks as a theme (D-027).</summary>
    public static IReadOnlyList<string> Validate(MissedTopicsAnswer answer, JudgeRequest request)
    {
        var errors = new List<string>();
        if (answer.Topics.Count > MaxMissedTopics)
        {
            errors.Add($"{answer.Topics.Count} topics (max {MaxMissedTopics})");
        }

        foreach (var (topic, index) in answer.Topics.Select((t, i) => (t, i + 1)))
        {
            errors.AddRange(ThemeValidator.Validate(new ThemeDraft(topic.Title, topic.Summary, true, answer.Model), request.Reviews)
                .Select(e => $"missed topic: {e}"));
            if (topic.Reviews.Count == 0 || topic.Reviews.Any(r => r < 1 || r > request.Reviews.Count) || topic.Reviews.Distinct().Count() != topic.Reviews.Count)
            {
                errors.Add($"missed topic {index}: invalid review numbers");   // never the title: it may copy a review (D-052)
            }
        }

        return errors;
    }
}

/// <summary>A review in the evaluation sample, with the theme the pipeline gave it (null = none).</summary>
public sealed record EvalItem(string Id, string Text, string? PipelineTheme);

public static class EvalSampler
{
    /// <summary>Seeded uniform pick of up to <paramref name="count"/> reviews, kept in id order: same input, same sample.</summary>
    public static IReadOnlyList<EvalItem> Draw(IReadOnlyList<SampledReview> reviews, IReadOnlyDictionary<string, string?> assignments, int count, int seed)
    {
        var known = reviews.Where(r => assignments.ContainsKey(r.Id)).OrderBy(r => r.Id, StringComparer.Ordinal).ToList();
        var random = new Random(seed);
        return [.. known.OrderBy(_ => random.Next()).Take(count).OrderBy(r => r.Id, StringComparer.Ordinal)
            .Select(r => new EvalItem(r.Id, r.Text, assignments[r.Id]))];
    }
}

/// <param name="Labels">Theme ids in published order, then <see cref="EvalMetrics.None"/>.</param>
/// <param name="Confusion">[pipeline][judge] counts, indexed like <paramref name="Labels"/>.</param>
/// <param name="LenientAgreement">Pipeline label equals the judge's main topic or is among the other topics it mentions.</param>
public sealed record PolarityMetrics(
    IReadOnlyList<string> Labels,
    int[][] Confusion,
    int Count,
    double Agreement,
    double LenientAgreement,
    double Kappa,
    IReadOnlyList<double?> Precision,
    IReadOnlyList<double?> Recall);

public static class EvalMetrics
{
    public const string None = "none";

    /// <param name="pairs">Pipeline label, judge's main label, and judge's other labels, for each review.</param>
    public static PolarityMetrics Compute(IReadOnlyList<string> themeIds, IReadOnlyList<(string Pipeline, string Judge, IReadOnlyList<string> Also)> pairs)
    {
        var labels = themeIds.Append(None).ToList();
        var index = labels.Select((l, i) => (l, i)).ToDictionary(x => x.l, x => x.i, StringComparer.Ordinal);
        var k = labels.Count;
        var confusion = Enumerable.Range(0, k).Select(_ => new int[k]).ToArray();
        var lenient = 0;
        foreach (var (pipeline, judge, also) in pairs)
        {
            confusion[index[pipeline]][index[judge]]++;
            if (pipeline == judge || also.Contains(pipeline, StringComparer.Ordinal))
            {
                lenient++;
            }
        }

        var n = pairs.Count;
        var agreed = Enumerable.Range(0, k).Sum(i => confusion[i][i]);
        var precision = new double?[k];
        var recall = new double?[k];
        for (var i = 0; i < k; i++)
        {
            var judged = Enumerable.Range(0, k).Sum(r => confusion[r][i]);
            var assigned = confusion[i].Sum();
            precision[i] = assigned == 0 ? null : (double)confusion[i][i] / assigned;
            recall[i] = judged == 0 ? null : (double)confusion[i][i] / judged;
        }

        return new PolarityMetrics(labels, confusion, n,
            n == 0 ? 0 : (double)agreed / n,
            n == 0 ? 0 : (double)lenient / n,
            Kappa(confusion), precision, recall);
    }

    /// <summary>
    /// Cohen's kappa: agreement corrected for chance. Raw agreement looks high when one label
    /// dominates (76% of praise was one theme); kappa does not.
    /// </summary>
    public static double Kappa(int[][] confusion)
    {
        var n = confusion.Sum(r => r.Sum());
        if (n == 0)
        {
            return 0;
        }

        var k = confusion.Length;
        var observed = Enumerable.Range(0, k).Sum(i => confusion[i][i]) / (double)n;
        var expected = Enumerable.Range(0, k).Sum(i => confusion[i].Sum() / (double)n * Enumerable.Range(0, k).Sum(r => confusion[r][i]) / n);
        return expected >= 1 ? 1 : (observed - expected) / (1 - expected);
    }
}

public sealed record PolarityEval(Polarity Polarity, IReadOnlyList<AnalysedTheme> Themes, PolarityMetrics Metrics, IReadOnlyList<MissedTopic> Missed);

public sealed record EvalResult(string GameName, DateOnly Date, AnalysisResult Analysis, string JudgeModel, IReadOnlyList<PolarityEval> Polarities);

public static class EvalReport
{
    /// <summary>
    /// Markdown for docs/eval: numbers, theme titles and the judge's missed-topic text only. Never
    /// review text (Steam terms on excerpts are unchecked).
    /// </summary>
    public static string ToMarkdown(EvalResult result)
    {
        var c = CultureInfo.InvariantCulture;
        var md = new StringBuilder();
        md.Append(c, $"# Theme evaluation: {result.GameName}\n\n");
        md.Append(c, $"- Date: {result.Date:yyyy-MM-dd}\n");
        md.Append(c, $"- Analysis: {result.Analysis.ReviewsAnalyzed:N0} reviews from {result.Analysis.From:yyyy-MM-dd} to {result.Analysis.To:yyyy-MM-dd}; embeddings `{result.Analysis.EmbeddingModel}`, themes `{result.Analysis.ThemeModel}`\n");
        md.Append(c, $"- Judge: `{result.JudgeModel}` with thinking labels a seeded sample of classified reviews with the main published theme, or none (method: DECISIONS D-035, D-036)\n");
        md.Append("- What this measures: **classifier vs thinking judge, same vendor and labelling prompt** (the classifier chose among up to 5 candidates, the judge sees only the published themes). It shows consistency, not validity: both share the prompt's blind spots. A judge from another vendor is the real check (follow-up).\n");
        md.Append("- With about 60 reviews per polarity, percentages carry roughly ±12 points.\n");

        foreach (var p in result.Polarities)
        {
            var m = p.Metrics;
            var name = p.Polarity == Polarity.Negative ? "Complaints" : "Praise";
            md.Append(c, $"\n## {name} ({m.Count} reviews)\n\n");
            md.Append(c, $"| Metric | Value |\n|---|---|\n");
            md.Append(c, $"| Agreement (same main theme, or both none) | {m.Agreement:P0} |\n");
            md.Append(c, $"| Lenient agreement (pipeline theme among those the judge sees) | {m.LenientAgreement:P0} |\n");
            md.Append(c, $"| Cohen's kappa (agreement beyond chance; 0 = chance, 1 = perfect) | {m.Kappa:F2} |\n");

            var titles = m.Labels.Select(l => l == EvalMetrics.None ? "none" : p.Themes.First(t => t.Id == l).Title).ToList();
            md.Append("\nPublished share vs judge's share in this sample (the number users see):\n\n");
            md.Append("| Theme | Published | Judge |\n|---|---|---|\n");
            for (var i = 0; i < m.Labels.Count; i++)
            {
                var published = m.Labels[i] == EvalMetrics.None
                    ? 1 - p.Themes.Sum(t => t.Share)
                    : p.Themes.First(t => t.Id == m.Labels[i]).Share;
                var judged = m.Count == 0 ? 0 : (double)m.Confusion.Sum(r => r[i]) / m.Count;
                md.Append(c, $"| {titles[i]} | {published:P0} | {judged:P0} |\n");
            }

            md.Append("\nPer theme (precision: of the reviews the pipeline put here, share the judge agrees with; recall: of the reviews the judge puts here, share the pipeline also did):\n\n");
            md.Append("| Theme | Pipeline | Judge | Precision | Recall |\n|---|---|---|---|---|\n");
            for (var i = 0; i < m.Labels.Count; i++)
            {
                var judged = m.Confusion.Sum(r => r[i]);
                md.Append(c, $"| {titles[i]} | {m.Confusion[i].Sum()} | {judged} | {Percent(m.Precision[i])} | {Percent(m.Recall[i])} |\n");
            }

            md.Append("\nConfusion matrix (rows: pipeline, columns: judge):\n\n");
            md.Append("| | ").Append(string.Join(" | ", titles)).Append(" |\n|---|").Append(string.Concat(titles.Select(_ => "---|"))).Append('\n');
            for (var i = 0; i < m.Labels.Count; i++)
            {
                md.Append(c, $"| {titles[i]} | ").Append(string.Join(" | ", m.Confusion[i])).Append(" |\n");
            }

            md.Append("\nFrequent topics no published theme covers (judge):\n\n");
            if (p.Missed.Count == 0)
            {
                md.Append("- None reported.\n");
            }

            foreach (var topic in p.Missed)
            {
                md.Append(c, $"- **{topic.Title}** ({topic.Reviews.Count} of {m.Count}): {topic.Summary}\n");
            }
        }

        return md.ToString();
    }

    private static string Percent(double? value) => value is { } v ? v.ToString("P0", CultureInfo.InvariantCulture) : "n/a";
}

public sealed class EvalOptions
{
    public const string SectionName = "Evaluation";

    public int ReviewsPerPolarity { get; set; } = 60;

    public int ReviewsPerCall { get; set; } = 20;

    /// <summary>Reviews are cut to this length for the judge: enough to see the topic, fewer tokens.</summary>
    public int ReviewMaxChars { get; set; } = 1000;

    public int Seed { get; set; } = 20190322;

    /// <summary>Hard cap on new judge calls (each may be retried by the judge).</summary>
    public int MaxCallsPerRun { get; set; } = 12;

    /// <summary>Worst case per label call (20 reviews), for the estimate: thinking tokens are billed as output.</summary>
    public int EstimatedInputTokensPerCall { get; set; } = 8_000;

    public int EstimatedOutputTokensPerCall { get; set; } = 8_000;

    /// <summary>The missed-topics call sends the whole polarity sample (60 reviews of ≤1,000 chars).</summary>
    public int EstimatedMissedInputTokensPerCall { get; set; } = 20_000;

    /// <summary>Minimum reviews for a missed topic to be reported as frequent; smaller ones are dropped.</summary>
    public int MinMissedTopicReviews { get; set; } = 3;

    /// <summary>
    /// Worst-case US$: every label call can take 3 rounds (skipped reviews asked again) × the
    /// writer's attempts; the missed-topics call is sized separately.
    /// </summary>
    public decimal EstimateUsd(int attempts, decimal inputPrice, decimal outputPrice, int labelRounds = 3)
    {
        var labelCalls = 2 * ((ReviewsPerPolarity + ReviewsPerCall - 1) / ReviewsPerCall);
        var perLabel = EstimatedInputTokensPerCall / 1_000_000m * inputPrice + EstimatedOutputTokensPerCall / 1_000_000m * outputPrice;
        var perMissed = EstimatedMissedInputTokensPerCall / 1_000_000m * inputPrice + EstimatedOutputTokensPerCall / 1_000_000m * outputPrice;
        return decimal.Round(attempts * ((labelCalls * labelRounds * perLabel) + (2 * perMissed)), 4);
    }
}

/// <summary>
/// assignments.json: which published theme each analysed review got, plus the SHA-256 of the
/// themes.json it belongs to. Theme ids are not stable across runs, so the evaluation refuses
/// assignments from another run.
/// </summary>
public static class EvalInputs
{
    /// <summary>
    /// assignments.json is only valid for the themes.json it was written with: theme ids and
    /// numbering change between runs, so evaluating a mismatch would score the wrong themes.
    /// </summary>
    public static bool Matches(byte[] themesJson, AssignmentsFile assignments) =>
        string.Equals(AnalysisJson.Sha256(themesJson), assignments.ThemesSha256, StringComparison.Ordinal);
}

/// <param name="Assignments">Classified review id → published theme id, or null (none, or a dropped candidate).</param>
/// <param name="ThemeOrder">Published theme ids in discovery order: the judge numbers themes the same way the classifier did.</param>
public sealed record AssignmentsFile(string ThemesSha256, IReadOnlyDictionary<string, string?> Assignments, IReadOnlyList<string> ThemeOrder);

/// <summary>Seeded sample → judge labels in batches → metrics and missed topics per polarity. Every judge answer is validated and cached.</summary>
public sealed class ThemeEvaluator(IThemeJudge judge, EvalOptions options)
{
    private const string PromptVersion = "eval-v1";

    /// <summary>Label calls for every batch, plus one missed-topics call, per polarity.</summary>
    public int PlannedCalls => 2 * ((options.ReviewsPerPolarity + options.ReviewsPerCall - 1) / options.ReviewsPerCall + 1);

    public async Task<EvalResult> RunAsync(
        string gameName,
        AnalysisResult analysis,
        ReviewSample sample,
        IReadOnlyDictionary<string, string?> assignments,
        IReadOnlyList<string> themeOrder,
        AnalysisCache cache,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var calls = 0;
        var models = new SortedSet<string>(StringComparer.Ordinal);
        var polarities = new List<PolarityEval>();
        foreach (var (polarity, reviews, themes) in new[]
        {
            (Polarity.Negative, sample.Negative, analysis.Complaints),
            (Polarity.Positive, sample.Positive, analysis.Praise),
        })
        {
            // Same numbering as the classifier (discovery order), not the published share order.
            var order = themeOrder.ToList();
            var ordered = themes.OrderBy(t => order.IndexOf(t.Id) is var i and >= 0 ? i : int.MaxValue).ToList();
            var items = EvalSampler.Draw(reviews, assignments, options.ReviewsPerPolarity, options.Seed + (int)polarity);
            if (items.Count < Math.Min(10, options.ReviewsPerPolarity))
            {
                // The raw data changed since the analysis (re-collected): do not pay for a meaningless evaluation.
                throw new ThemeAnalysisException($"Only {items.Count} {polarity} reviews match assignments.json. Run the analysis again.");
            }

            var judgeThemes = ordered.Select((t, i) => new JudgeTheme(i + 1, t.Title, t.Summary)).ToList();
            string IdOf(int number) => number == 0 ? EvalMetrics.None : ordered[number - 1].Id;

            var pairs = new List<(string, string, IReadOnlyList<string>)>();
            foreach (var batch in items.Chunk(options.ReviewsPerCall))
            {
                var request = Request(gameName, polarity, judgeThemes, batch);
                var answer = await CachedAsync("label", request, cache, AnalysisJson.Context.JudgeAnswer,
                    () => judge.LabelAsync(request, cancellationToken), a => JudgeValidator.Validate(a, request), () => calls++, cancellationToken).ConfigureAwait(false);
                models.Add(answer.Model);
                pairs.AddRange(batch.Zip(answer.Labels, (item, label) =>
                    (item.PipelineTheme ?? EvalMetrics.None, IdOf(label.Main), (IReadOnlyList<string>)[.. label.Also.Select(IdOf)])));
            }

            var all = Request(gameName, polarity, judgeThemes, items);
            var missed = await CachedAsync("missed", all, cache, AnalysisJson.Context.MissedTopicsAnswer,
                () => judge.FindMissedAsync(all, cancellationToken), a => JudgeValidator.Validate(a, all), () => calls++, cancellationToken).ConfigureAwait(false);
            models.Add(missed.Model);

            var frequent = missed.Topics.Where(t => t.Reviews.Count >= options.MinMissedTopicReviews).ToList();
            polarities.Add(new PolarityEval(polarity, themes, EvalMetrics.Compute([.. themes.Select(t => t.Id)], pairs), frequent));
        }

        return new EvalResult(gameName, date, analysis, string.Join(",", models), polarities);

        Task<T> CachedAsync<T>(
            string kind,
            JudgeRequest request,
            AnalysisCache store,
            System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type,
            Func<Task<T>> call,
            Func<T, IReadOnlyList<string>> validate,
            Action counted,
            CancellationToken ct)
            where T : class =>
            CachedCallAsync(kind, request, store, type, call, validate, () =>
            {
                counted();
                if (calls > options.MaxCallsPerRun)
                {
                    throw new CostLimitExceededException(string.Create(CultureInfo.InvariantCulture,
                        $"More than Evaluation:MaxCallsPerRun ({options.MaxCallsPerRun}) new judge calls; stopped before the next one."));
                }
            }, ct);
    }

    private JudgeRequest Request(string gameName, Polarity polarity, IReadOnlyList<JudgeTheme> themes, IEnumerable<EvalItem> items) =>
        new(gameName, polarity, themes, [.. items.Select(i => ThemeAnalyzer.Truncate(i.Text, options.ReviewMaxChars))]);

    private async Task<T> CachedCallAsync<T>(
        string kind,
        JudgeRequest request,
        AnalysisCache cache,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type,
        Func<Task<T>> call,
        Func<T, IReadOnlyList<string>> validate,
        Action beforeCall,
        CancellationToken cancellationToken)
        where T : class
    {
        var key = AnalysisCache.Key(
        [
            PromptVersion, kind, judge.ModelKey, request.GameName, request.Polarity.ToString(),
            .. request.Themes.SelectMany(t => new[] { t.Title, t.Summary }), "\u001e", .. request.Reviews,
        ]);
        var answer = cache.GetEval(key, type);
        if (answer is not null && validate(answer).Count == 0)
        {
            return answer;
        }

        beforeCall();
        answer = await call().ConfigureAwait(false);
        var errors = validate(answer);
        if (errors.Count > 0)
        {
            throw new ThemeAnalysisException($"Judge answer rejected ({request.Polarity}, {kind}): {string.Join("; ", errors)}.");
        }

        await cache.SaveEvalAsync(key, answer, type, cancellationToken).ConfigureAwait(false);
        return answer;
    }
}
