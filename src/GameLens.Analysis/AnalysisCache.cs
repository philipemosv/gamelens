using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GameLens.Analysis;

/// <summary>
/// Results already paid for, keyed by a hash of everything that affects them (model, settings,
/// exact input text). Editing a review, changing the length cap or switching model changes the
/// key, so a stale result is never reused; re-running with the same input costs nothing.
/// </summary>
public sealed class AnalysisCache
{
    private readonly string _embeddingsPath;
    private readonly string _themesDirectory;
    private readonly ConcurrentDictionary<string, float[]> _embeddings;
    private readonly ConcurrentDictionary<string, bool> _newEmbeddings = new(StringComparer.Ordinal);

    public AnalysisCache(string analysisDirectory)
    {
        _embeddingsPath = Path.Combine(analysisDirectory, "cache", "embeddings.jsonl");
        _themesDirectory = Path.Combine(analysisDirectory, "cache", "themes");
        _embeddings = new ConcurrentDictionary<string, float[]>(LoadEmbeddings(_embeddingsPath), StringComparer.Ordinal);
    }

    public static string Key(params string[] parts)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\u001f', parts)));
        return Convert.ToHexStringLower(bytes);
    }

    public bool TryGetEmbedding(string key, out float[] vector) => _embeddings.TryGetValue(key, out vector!);

    public void AddEmbedding(string key, float[] vector)
    {
        if (_embeddings.TryAdd(key, vector))
        {
            _newEmbeddings[key] = true;
        }
    }

    /// <summary>Appends only the new vectors. Called after each batch, so an interrupted run keeps what it paid for.</summary>
    public async Task FlushEmbeddingsAsync(CancellationToken cancellationToken)
    {
        if (_newEmbeddings.IsEmpty)
        {
            return;
        }

        var keys = _newEmbeddings.Keys.Order(StringComparer.Ordinal).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(_embeddingsPath)!);
        var lines = keys.Select(k => JsonSerializer.Serialize(new CachedEmbedding(k, _embeddings[k]), AnalysisJson.Context.CachedEmbedding));
        await File.AppendAllLinesAsync(_embeddingsPath, lines, cancellationToken).ConfigureAwait(false);
        foreach (var key in keys)
        {
            _newEmbeddings.TryRemove(key, out _);
        }
    }

    public ThemeDraft? GetTheme(string key)
    {
        var path = Path.Combine(_themesDirectory, key + ".json");
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize(stream, AnalysisJson.Context.ThemeDraft);
    }

    public async Task SaveThemeAsync(string key, ThemeDraft draft, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_themesDirectory);
        var path = Path.Combine(_themesDirectory, key + ".json");
        var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(draft, AnalysisJson.Context.ThemeDraft), cancellationToken)
            .ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
    }

    private static Dictionary<string, float[]> LoadEmbeddings(string path)
    {
        var result = new Dictionary<string, float[]>(StringComparer.Ordinal);
        if (!File.Exists(path))
        {
            return result;
        }

        foreach (var line in File.ReadLines(path))
        {
            // A line cut by a crash is skipped: that review is simply embedded again.
            try
            {
                var entry = JsonSerializer.Deserialize(line, AnalysisJson.Context.CachedEmbedding);
                if (entry is not null)
                {
                    result[entry.Key] = entry.Vector;
                }
            }
            catch (JsonException)
            {
            }
        }

        return result;
    }
}

public sealed record CachedEmbedding(string Key, float[] Vector);
