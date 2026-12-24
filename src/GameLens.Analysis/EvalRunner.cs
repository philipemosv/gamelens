using System.Globalization;

using Microsoft.Extensions.Logging;

namespace GameLens.Analysis;

/// <param name="ExpectedAppId">The game the CI job is for: a fixture of another game in its folder is refused.</param>
/// <param name="ConfiguredModelKey">The embedding model the analysis uses in production; the fixture must match it.</param>
/// <param name="Attempts">DeepSeek attempts per call, for the worst-case estimate.</param>
public sealed record EvalRunRequest(uint ExpectedAppId, string FixtureDirectory, string ThresholdsPath, string OutDirectory, string ConfiguredModelKey, int Attempts);

/// <summary>
/// The AI evaluation as a regression check in CI (D-052): the analysis and the judge on a frozen
/// sample, from an empty answer cache, with no embedding call, under a spend cap. Writes
/// <c>{appId}.md</c> (numbers and titles only, also on failure) and returns an <see cref="EvalGate"/> exit code.
/// </summary>
public sealed class EvalRunner(
    IThemeWriter writer,
    IThemeClassifier classifier,
    ThemeEvaluator evaluator,
    EvalOptions evalOptions,
    SpendMeter spend,
    AnalyzerOptions options,
    ILoggerFactory loggers)
{
    public async Task<int> RunAsync(EvalRunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Directory.CreateDirectory(request.OutDirectory);
        var name = request.ExpectedAppId.ToString(CultureInfo.InvariantCulture);
        EvalThresholds thresholds;
        EvalFixtureInfo info;
        try
        {
            thresholds = AnalysisJsonPublic.ReadThresholds(request.ThresholdsPath);
            info = EvalFixture.ReadInfo(request.FixtureDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            return await WriteAsync(request, EvalGate.ExitConfiguration, Configuration(name, [$"{ex.GetType().Name}: {ex.Message}"]), cancellationToken).ConfigureAwait(false);
        }

        var game = thresholds.For(info.AppId);
        var problems = new List<string>();
        if (info.AppId != request.ExpectedAppId)
        {
            problems.Add($"the fixture is app {info.AppId} ({info.Name}), the job is for app {request.ExpectedAppId}");
        }

        if (game is null)
        {
            problems.Add($"app {info.AppId} is not in {request.ThresholdsPath}");
        }
        else
        {
            problems.AddRange(EvalFixture.Verify(request.FixtureDirectory, game.Fixture));
        }

        if (info.EmbeddingModelKey != request.ConfiguredModelKey)
        {
            problems.Add($"fixture embeddings are {info.EmbeddingModelKey}, the analysis uses {request.ConfiguredModelKey}: rebuild the fixture");
        }

        var work = Path.Combine(request.OutDirectory, $"work-{info.AppId}");
        if (Directory.Exists(work))
        {
            problems.Add($"{work} already exists: the run must start from an empty answer cache");
        }

        if (problems.Count > 0 || game is null)
        {
            return await WriteAsync(request, EvalGate.ExitConfiguration, Configuration(info.Name, problems), cancellationToken).ConfigureAwait(false);
        }

        var start = spend.Tally();
        decimal Usd() => (spend.Tally() - start).MicroUsd / 1_000_000m;
        try
        {
            // Only the vectors come from the fixture; every AI answer is asked again (D-052).
            Directory.CreateDirectory(Path.Combine(work, "cache"));
            File.Copy(Path.Combine(request.FixtureDirectory, EvalFixture.EmbeddingsFile), Path.Combine(work, "cache", "embeddings.jsonl"));
            var fresh = EvalFixture.CheckFreshWorkDirectory(work);

            options.LogReviewExcerpts = false;   // CI logs of a public repository are public (D-038)
            var analyzer = new ThemeAnalyzer(new FixtureEmbeddingClient(info.EmbeddingModelKey), writer, classifier, options, loggers.CreateLogger<ThemeAnalyzer>());
            using var cache = new AnalysisCache(work);
            var plan = analyzer.Plan(info.Sample, cache, request.Attempts);
            var judgeUsd = evalOptions.EstimateUsd(request.Attempts, options.ThemeInputPricePerMillionTokens, options.ThemeOutputPricePerMillionTokens);
            var worst = plan.EstimatedUsd + judgeUsd;
            var refused = fresh.Count > 0 ? string.Join("; ", fresh)
                : plan.ReviewsToEmbed > 0 ? $"{plan.ReviewsToEmbed} reviews have no embedding in the fixture: rebuild it"
                : worst > thresholds.MaxEstimateUsdPerGame ? string.Create(CultureInfo.InvariantCulture,
                    $"worst-case estimate US$ {worst:F2} (analysis {plan.EstimatedUsd:F2} + judge {judgeUsd:F2}) is over US$ {thresholds.MaxEstimateUsdPerGame}")
                : null;
            if (refused is not null)
            {
                return await WriteAsync(request, EvalGate.ExitConfiguration, Configuration(info.Name, [refused]), cancellationToken).ConfigureAwait(false);
            }

            Task CheckSpend(CancellationToken _) => Usd() > thresholds.MaxUsdPerGame
                ? throw new CostLimitExceededException(string.Create(CultureInfo.InvariantCulture, $"spent US$ {Usd():F4}, over the cap of US$ {thresholds.MaxUsdPerGame} per game"))
                : Task.CompletedTask;

            var outcome = await analyzer.RunAsync(info.Name, plan, cache, CheckSpend, cancellationToken).ConfigureAwait(false);
            await CheckSpend(cancellationToken).ConfigureAwait(false);
            var result = await evaluator.RunAsync(info.Name, outcome.Result, info.Sample, outcome.Assignments, outcome.ThemeOrder, cache,
                DateOnly.FromDateTime(DateTime.UtcNow), cancellationToken).ConfigureAwait(false);

            // The judge has its own call cap but no spend hook: an overrun is caught here, and the run is not trusted.
            await CheckSpend(cancellationToken).ConfigureAwait(false);
            var checks = EvalGate.Check(result, game, thresholds.MinThemesPerPolarity);
            var summary = EvalGate.Summary(result, checks, Usd(), (spend.Tally() - start).RejectedAnswers, game.Fixture.GetValueOrDefault(EvalFixture.SampleFile, "?"))
                + EvalReport.ToMarkdown(result);
            return await WriteAsync(request, EvalGate.ExitCode(checks), summary, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Any failure during the run means nothing was measured: inconclusive, with a summary, never a crash.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            // Exception messages carry no review text (D-052): validators name review numbers, never words.
            return await WriteAsync(request, EvalGate.ExitInconclusive, EvalGate.Inconclusive(info.Name, $"{ex.GetType().Name}: {ex.Message}", Usd()), CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    private static string Configuration(string name, IEnumerable<string> problems) =>
        $"## AI evaluation: {name}: CONFIGURATION ERROR\n\n- {string.Join("\n- ", problems)}\n";

    private static async Task<int> WriteAsync(EvalRunRequest request, int exit, string markdown, CancellationToken cancellationToken)
    {
        var path = Path.Combine(request.OutDirectory, $"{request.ExpectedAppId.ToString(CultureInfo.InvariantCulture)}.md");
        await File.WriteAllTextAsync(path, markdown, cancellationToken).ConfigureAwait(false);
        Console.WriteLine(markdown);
        return exit;
    }
}
