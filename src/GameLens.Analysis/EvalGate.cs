using System.Globalization;
using System.Text;

using GameLens.Core.Analysis;

namespace GameLens.Analysis;

/// <summary>One kappa per run and polarity, from a cold calibration run (D-052).</summary>
public sealed record EvalCalibration(DateOnly Date, double NegativeKappa, double PositiveKappa);

/// <param name="Fixture">SHA-256 of each fixture file.</param>
/// <param name="MinKappa">Per polarity; null or missing: report only (not calibrated yet).</param>
public sealed record EvalGameThresholds(
    uint AppId,
    string Name,
    IReadOnlyDictionary<string, string> Fixture,
    IReadOnlyDictionary<Polarity, double?> MinKappa,
    IReadOnlyList<EvalCalibration> Calibration);

/// <param name="MaxUsdPerGame">Measured DeepSeek spend at which a game's run stops (inconclusive).</param>
/// <param name="MaxEstimateUsdPerGame">Worst-case analysis estimate above which the run is refused before any call.</param>
/// <param name="MinThemesPerPolarity">Fewer published themes is a failure: the analysis broke, whatever the kappa.</param>
public sealed record EvalThresholds(decimal MaxUsdPerGame, decimal MaxEstimateUsdPerGame, int MinThemesPerPolarity, IReadOnlyList<EvalGameThresholds> Games)
{
    public EvalGameThresholds? For(uint appId) => Games.FirstOrDefault(g => g.AppId == appId);
}

public enum GateOutcome
{
    Pass,
    Below,
    ReportOnly,
}

public sealed record GateCheck(Polarity Polarity, int Themes, double Kappa, double Agreement, double? MinKappa, GateOutcome Outcome);

/// <summary>
/// Decides whether a CI evaluation passes (D-052). Only kappa gates: raw agreement is inflated when
/// one label dominates (D-035), so it is shown, not enforced. Thresholds come from calibration runs;
/// a polarity without one only reports.
/// </summary>
public static class EvalGate
{
    public const int ExitPass = 0;
    public const int ExitBelow = 1;
    public const int ExitConfiguration = 2;

    /// <summary>Nothing was measured: DeepSeek down, an answer rejected, a cap hit. Red, but not a quality verdict.</summary>
    public const int ExitInconclusive = 3;

    public static IReadOnlyList<GateCheck> Check(EvalResult result, EvalGameThresholds game, int minThemesPerPolarity)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(game);
        return [.. result.Polarities.Select(p =>
        {
            var min = game.MinKappa.TryGetValue(p.Polarity, out var value) ? value : null;
            var outcome = p.Themes.Count < minThemesPerPolarity || (min is not null && p.Metrics.Kappa < min)
                ? GateOutcome.Below
                : min is null ? GateOutcome.ReportOnly : GateOutcome.Pass;
            return new GateCheck(p.Polarity, p.Themes.Count, p.Metrics.Kappa, p.Metrics.Agreement, min, outcome);
        })];
    }

    public static int ExitCode(IReadOnlyList<GateCheck> checks) => checks.Any(c => c.Outcome == GateOutcome.Below) ? ExitBelow : ExitPass;

    /// <summary>The head of the job summary: verdict, the gate per polarity, cost and inputs. Numbers and titles only.</summary>
    public static string Summary(EvalResult result, IReadOnlyList<GateCheck> checks, decimal usd, long rejectedAnswers, string fixtureSha)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(checks);
        var verdict = ExitCode(checks) == ExitBelow ? "FAILED" : checks.All(c => c.Outcome == GateOutcome.Pass) ? "passed" : "report only (not calibrated)";
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"## AI evaluation: {result.GameName}: {verdict}");
        text.AppendLine();
        text.AppendLine("| Polarity | Themes | Kappa | Minimum | Agreement (info) | Result |");
        text.AppendLine("|---|---|---|---|---|---|");
        foreach (var c in checks)
        {
            var min = c.MinKappa is { } m ? m.ToString("F2", CultureInfo.InvariantCulture) : "not set";
            text.AppendLine(CultureInfo.InvariantCulture, $"| {c.Polarity} | {c.Themes} | {c.Kappa:F2} | {min} | {c.Agreement:P0} | {c.Outcome} |");
        }

        text.AppendLine();
        text.AppendLine(CultureInfo.InvariantCulture, $"- DeepSeek spend of this run: US$ {usd:F4} (cold: no cached AI answers).");
        text.AppendLine(CultureInfo.InvariantCulture, $"- AI answers rejected and asked again: {rejectedAnswers}. Judge model: {result.JudgeModel}; analysis model: {result.Analysis.ThemeModel}; embeddings: {result.Analysis.EmbeddingModel}.");
        text.AppendLine(CultureInfo.InvariantCulture, $"- Fixture sample SHA-256: `{fixtureSha}`.");
        text.AppendLine("- What this measures: the classifier against a thinking judge with the same labelling prompt, so **consistency, not validity**: a change to that shared prompt can move both together (D-035, D-036).");
        text.AppendLine("- About 60 reviews per polarity: kappa moves by roughly ±0.1 between identical runs.");
        text.AppendLine();
        return text.ToString();
    }

    public static string Inconclusive(string gameName, string reason, decimal usd) =>
        string.Create(CultureInfo.InvariantCulture, $"## AI evaluation: {gameName}: INCONCLUSIVE\n\nNothing was measured: {reason}\n\n- DeepSeek spend before it stopped: US$ {usd:F4}.\n");
}
