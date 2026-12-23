namespace GameLens.Analysis;

/// <summary>Turns text into a vector. Implemented by Amazon Titan (GameLens.Bedrock).</summary>
public interface IEmbeddingClient
{
    /// <summary>Model, dimensions and settings: part of every cache key, so changing any of them re-embeds.</summary>
    string ModelKey { get; }

    Task<Embedding> EmbedAsync(string text, CancellationToken cancellationToken);
}

public sealed record Embedding(float[] Vector, int InputTokens);

/// <summary>Names one cluster of reviews. Implemented by DeepSeek (GameLens.DeepSeek); swappable for Bedrock.</summary>
public interface IThemeWriter
{
    /// <summary>Model and prompt settings: part of the cache key.</summary>
    string ModelKey { get; }

    Task<ThemeDraft> DescribeAsync(ThemeRequest request, CancellationToken cancellationToken);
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
