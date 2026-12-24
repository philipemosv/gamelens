using System.Security.Cryptography;
using System.Text.Json;

namespace GameLens.Analysis;

/// <summary>
/// What an evaluation fixture holds besides the vectors (D-052): the review sample already drawn,
/// so the fixture stays the same when the sampler changes, and the embedding model it was made with.
/// </summary>
/// <param name="Source">Where the reviews came from (a local collection or a pipeline snapshot), for the record.</param>
public sealed record EvalFixtureInfo(int FixtureVersion, uint AppId, string Name, string EmbeddingModelKey, string Source, DateOnly CreatedAt, ReviewSample Sample);

/// <summary>
/// A frozen input for the AI evaluation in CI: <see cref="SampleFile"/> and <see cref="EmbeddingsFile"/>
/// (the cache's own format). Kept in the private data bucket, never in the repository: it holds review text.
/// </summary>
public static class EvalFixture
{
    public const int Version = 1;
    public const string SampleFile = "sample.json";
    public const string EmbeddingsFile = "embeddings.jsonl";

    public static readonly IReadOnlyList<string> Files = [SampleFile, EmbeddingsFile];

    private static readonly string[] AnswerCaches = ["themes", "groupings", "eval"];

    public static async Task WriteAsync(string directory, EvalFixtureInfo info, IReadOnlyList<KeyValuePair<string, float[]>> embeddings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(embeddings);
        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(Path.Combine(directory, SampleFile), JsonSerializer.SerializeToUtf8Bytes(info, AnalysisJson.Context.EvalFixtureInfo), cancellationToken)
            .ConfigureAwait(false);
        await File.WriteAllLinesAsync(Path.Combine(directory, EmbeddingsFile),
            embeddings.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => JsonSerializer.Serialize(new CachedEmbedding(e.Key, e.Value), AnalysisJson.Context.CachedEmbedding)),
            cancellationToken).ConfigureAwait(false);
    }

    public static EvalFixtureInfo ReadInfo(string directory)
    {
        var info = JsonSerializer.Deserialize(File.ReadAllBytes(Path.Combine(directory, SampleFile)), AnalysisJson.Context.EvalFixtureInfo)
            ?? throw new InvalidDataException($"{SampleFile} is empty.");
        return info.FixtureVersion == Version ? info : throw new InvalidDataException($"Fixture version {info.FixtureVersion}, expected {Version}.");
    }

    public static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>Each file against the SHA-256 pinned in the repository: a fixture replaced in the bucket must not shift results silently.</summary>
    public static IReadOnlyList<string> Verify(string directory, IReadOnlyDictionary<string, string> expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var errors = new List<string>();
        foreach (var file in Files)
        {
            var path = Path.Combine(directory, file);
            if (!expected.TryGetValue(file, out var sha))
            {
                errors.Add($"{file}: no SHA-256 pinned");
            }
            else if (!File.Exists(path))
            {
                errors.Add($"{file}: missing");
            }
            else if (!string.Equals(Sha256(path), sha, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"{file}: SHA-256 differs from the pinned one");
            }
        }

        return errors;
    }

    /// <summary>
    /// The evaluation must measure fresh answers: a work directory may hold only the fixture's
    /// embeddings, never cached theme names, groupings, labels or judge answers.
    /// </summary>
    public static IReadOnlyList<string> CheckFreshWorkDirectory(string analysisDirectory)
    {
        var cache = Path.Combine(analysisDirectory, "cache");
        return [.. AnswerCaches.Where(d => Directory.Exists(Path.Combine(cache, d))).Select(d => $"cache/{d} exists: cached AI answers would be reused")];
    }
}

/// <summary>
/// The embeddings of a fixture are all there is: a call means the fixture no longer matches the
/// sample or the model, which is a configuration error, never a reason to pay for Bedrock in CI.
/// </summary>
public sealed class FixtureEmbeddingClient(string modelKey) : IEmbeddingClient
{
    public string ModelKey => modelKey;

    public int MaxBatchSize => 96;

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The fixture lacks embeddings for this sample: rebuild it with --make-fixture.");
}
