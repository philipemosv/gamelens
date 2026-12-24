namespace GameLens.Analysis;

/// <summary>Turns texts into unit-length vectors. Implemented by Cohere Embed and Amazon Titan on Bedrock (GameLens.Bedrock).</summary>
public interface IEmbeddingClient
{
    /// <summary>Model, dimensions and settings: part of every cache key, so changing any of them re-embeds.</summary>
    string ModelKey { get; }

    /// <summary>Most texts one call accepts (Cohere 96, Titan 1).</summary>
    int MaxBatchSize { get; }

    /// <summary>One vector per text, in the same order, each normalized to length 1 (k-means relies on it).</summary>
    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken);
}

/// <summary>
/// Shared store of paid embeddings, keyed by <see cref="AnalysisCache.Key"/> (model + text). The
/// functions use PostgreSQL with pgvector (GameLens.Database): concurrent analyses add rows, and
/// none can overwrite another's, which a shared file could (D-043).
/// </summary>
public interface IEmbeddingStore
{
    /// <returns>Only the keys found.</returns>
    Task<IReadOnlyDictionary<string, float[]>> GetAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken);

    /// <summary>Insert-only: a key already stored keeps its vector (same model and text give the same vector).</summary>
    Task AddAsync(IReadOnlyCollection<KeyValuePair<string, float[]>> embeddings, CancellationToken cancellationToken);
}

/// <summary>
/// Names clusters of reviews and groups names that describe the same complaint or praise.
/// Implemented by DeepSeek (GameLens.DeepSeek); swappable for Bedrock.
/// </summary>
public interface IThemeWriter
{
    /// <summary>Model and naming settings: part of the naming cache key.</summary>
    string ModelKey { get; }

    /// <summary>Model and grouping settings: part of the grouping cache key.</summary>
    string GroupingModelKey { get; }

    Task<ThemeDraft> DescribeAsync(ThemeRequest request, CancellationToken cancellationToken);

    Task<ThemeGrouping> GroupAsync(ThemeGroupingRequest request, CancellationToken cancellationToken);
}

public enum Polarity
{
    Negative,
    Positive,
}

/// <param name="Reviews">The reviews closest to the cluster centre: untrusted text, sent as data.</param>
public sealed record ThemeRequest(string GameName, Polarity Polarity, IReadOnlyList<string> Reviews);

/// <param name="Specific">False for generic clusters ("great game", memes): they are not published.</param>
/// <param name="Model">The model id the API reported back (aliases move between versions).</param>
public sealed record ThemeDraft(string Title, string Summary, bool Specific, string Model);

/// <param name="Reviews">Size of the cluster this name came from.</param>
/// <param name="Representatives">The reviews the name was written from: used only to check that merged text does not copy them.</param>
public sealed record CandidateTheme(string Title, string Summary, int Reviews, IReadOnlyList<string> Representatives);

/// <param name="Themes">Specific cluster names, largest first. A theme's index in this list is its id in the answer.</param>
public sealed record ThemeGroupingRequest(string GameName, Polarity Polarity, IReadOnlyList<CandidateTheme> Themes);

/// <param name="Members">Indexes into <see cref="ThemeGroupingRequest.Themes"/>.</param>
/// <param name="Specific">False drops the group from publication (generic praise, a meme); its reviews stay in the share denominator.</param>
/// <param name="Title">New text, required only when the group has two or more members; ignored otherwise.</param>
public sealed record ThemeGroup(IReadOnlyList<int> Members, bool Specific, string? Title, string? Summary);

/// <param name="Model">The model id the API reported back.</param>
public sealed record ThemeGrouping(IReadOnlyList<ThemeGroup> Groups, string Model);
