using System.Text.Json;

using GameLens.Core.Analysis;

namespace GameLens.Analysis.Tests;

public sealed class EvalGateTests : IDisposable
{
    private static readonly float[] Vector = [0.5f];
    private static readonly string[] Pace = ["EmbeddingRequestsPerSecond", "EmbeddingConcurrency"];
    private static readonly string[] Sections = ["Analyzer", "DeepSeek"];

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gamelens-evalgate-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static EvalGameThresholds Game(double? negative, double? positive) => new(814380, "Sekiro", new Dictionary<string, string>(),
        new Dictionary<Polarity, double?> { [Polarity.Negative] = negative, [Polarity.Positive] = positive }, []);

    private static PolarityEval Eval(Polarity polarity, double kappa, int themes = 3) => new(polarity,
        [.. Enumerable.Range(1, themes).Select(i => new AnalysedTheme($"t{i}", $"Theme {i}", "Summary.", 0.2, 10))],
        new PolarityMetrics([], [], 60, 0.75, 0.8, kappa, [], []), []);

    private static EvalResult Result(params PolarityEval[] polarities) =>
        new("Sekiro", new DateOnly(2026, 12, 24), new AnalysisResult(new DateOnly(2025, 6, 1), new DateOnly(2026, 12, 22), 0, 0, 0, "e", "t", [], []), "judge", polarities);

    [Fact]
    public void Check_KappaUnderTheMinimum_Fails_AndAgreementIsNotGated()
    {
        var checks = EvalGate.Check(Result(Eval(Polarity.Negative, 0.40), Eval(Polarity.Positive, 0.60)), Game(0.45, 0.45), 2);

        Assert.Equal([GateOutcome.Below, GateOutcome.Pass], checks.Select(c => c.Outcome));
        Assert.Equal(EvalGate.ExitBelow, EvalGate.ExitCode(checks));
    }

    [Fact]
    public void Check_WithoutACalibratedMinimum_OnlyReports()
    {
        var checks = EvalGate.Check(Result(Eval(Polarity.Negative, 0.10)), Game(null, null), 2);

        Assert.Equal(GateOutcome.ReportOnly, Assert.Single(checks).Outcome);
        Assert.Equal(EvalGate.ExitPass, EvalGate.ExitCode(checks));
    }

    [Fact]
    public void Check_TooFewThemes_FailsEvenUncalibrated()
    {
        var checks = EvalGate.Check(Result(Eval(Polarity.Negative, 0.9, themes: 1)), Game(null, null), 2);

        Assert.Equal(GateOutcome.Below, Assert.Single(checks).Outcome);
    }

    [Fact]
    public void Summary_SaysWhatItMeasures_WithNumbersOnly()
    {
        var result = Result(Eval(Polarity.Negative, 0.66));
        var summary = EvalGate.Summary(result, EvalGate.Check(result, Game(0.45, null), 2), 0.1234m, 0, "abc");

        Assert.Contains("passed", summary, StringComparison.Ordinal);
        Assert.Contains("consistency, not validity", summary, StringComparison.Ordinal);
        Assert.Contains("US$ 0.1234", summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fixture_RoundTrips_AndVerifyCatchesAReplacedFile()
    {
        var sample = new ReviewSample(new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31), 12, 1, 1,
            [new SampledReview("1", true, DateTimeOffset.UnixEpoch, "Great parry system.")], [new SampledReview("2", false, DateTimeOffset.UnixEpoch, "Crashes.")]);
        var info = new EvalFixtureInfo(EvalFixture.Version, 814380, "Sekiro", "model/512", "data/814380/raw", new DateOnly(2026, 12, 24), sample);
        await EvalFixture.WriteAsync(_dir, info, [KeyValuePair.Create("k", Vector)], TestContext.Current.CancellationToken);
        var pinned = EvalFixture.Files.ToDictionary(f => f, f => EvalFixture.Sha256(Path.Combine(_dir, f)));

        Assert.Equal(info with { Sample = sample }, EvalFixture.ReadInfo(_dir) with { Sample = sample });
        Assert.Equal(sample.Positive, EvalFixture.ReadInfo(_dir).Sample.Positive);
        Assert.Empty(EvalFixture.Verify(_dir, pinned));

        await File.AppendAllTextAsync(Path.Combine(_dir, EvalFixture.EmbeddingsFile), "\n", TestContext.Current.CancellationToken);
        Assert.Equal(["embeddings.jsonl: SHA-256 differs from the pinned one"], EvalFixture.Verify(_dir, pinned));
    }

    [Fact]
    public void CheckFreshWorkDirectory_RefusesCachedAiAnswers()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "cache", "groupings"));

        Assert.Contains("cache/groupings exists: cached AI answers would be reused", EvalFixture.CheckFreshWorkDirectory(_dir));
    }

    [Fact]
    public async Task FixtureEmbeddingClient_NeverPays()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => new FixtureEmbeddingClient("model").EmbedAsync(["text"], TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Thresholds_TheCommittedFile_Reads()
    {
        var thresholds = AnalysisJsonPublic.ReadThresholds(Path.Combine(RepositoryRoot(), "eval", "thresholds.json"));

        Assert.True(thresholds.MaxUsdPerGame > 0 && thresholds.MaxEstimateUsdPerGame >= thresholds.MaxUsdPerGame);
        Assert.All(thresholds.Games, g => Assert.Equal(EvalFixture.Files.Order(StringComparer.Ordinal), g.Fixture.Keys.Order(StringComparer.Ordinal)));
        Assert.All(thresholds.Games, g => Assert.Equal([Polarity.Negative, Polarity.Positive], g.MinKappa.Keys.Order()));   // names parse as polarities
        Assert.All(thresholds.Games, g => Assert.All(g.MinKappa.Values, v => Assert.InRange(v ?? -1, 0.0, 1.0)));   // calibrated: no silent report-only
    }

    /// <summary>The CI evaluation runs the local analyzer's settings: they must be production's, or CI tests a configuration nobody runs.</summary>
    [Fact]
    public void AnalyzerSettings_MatchTheFunctions_ApartFromTheEmbeddingPace()
    {
        static JsonElement Section(string project, string name) =>
            JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "src", project, "appsettings.json"))).RootElement.GetProperty(name);
        foreach (var name in Sections)
        {
            var local = Section("GameLens.Analyzer", name).EnumerateObject().Where(p => !Pace.Contains(p.Name)).ToDictionary(p => p.Name, p => p.Value.GetRawText());
            var functions = Section("GameLens.Functions", name).EnumerateObject().Where(p => !Pace.Contains(p.Name)).ToDictionary(p => p.Name, p => p.Value.GetRawText());
            Assert.Equal(functions, local);
        }
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "global.json")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
