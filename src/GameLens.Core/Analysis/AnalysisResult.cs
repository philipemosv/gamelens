namespace GameLens.Core.Analysis;

/// <summary>
/// What the analyzer found for one game: data/{appId}/analysis/themes.json. The Publisher copies
/// it into the public report; it never calls a network itself.
/// </summary>
/// <param name="From">First day of the review window the sample was drawn from.</param>
/// <param name="To">Date of the newest review in the window.</param>
/// <param name="ReviewsAnalyzed">Size of the sample (both polarities), not the game's total.</param>
/// <param name="EmbeddingModel">Model id used for embeddings, e.g. amazon.titan-embed-text-v2:0/512.</param>
/// <param name="ThemeModel">Model id(s) the theme API reported back, comma separated.</param>
public sealed record AnalysisResult(
    DateOnly From,
    DateOnly To,
    int ReviewsAnalyzed,
    int PositiveAnalyzed,
    int NegativeAnalyzed,
    string EmbeddingModel,
    string ThemeModel,
    IReadOnlyList<AnalysedTheme> Complaints,
    IReadOnlyList<AnalysedTheme> Praise);

/// <param name="Share">0..1: classified reviews whose main topic is this theme ÷ all classified reviews of the polarity (none included).</param>
/// <param name="Reviews">How many classified reviews (at most 300 per polarity, not the whole sample) have this theme as main topic.</param>
public sealed record AnalysedTheme(string Id, string Title, string Summary, double Share, int Reviews);
