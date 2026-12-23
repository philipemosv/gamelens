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
    private readonly string _groupingsDirectory;
    private readonly ConcurrentDictionary<string, float[]> _embeddings;
    private readonly ConcurrentDictionary<string, bool> _newEmbeddings = new(StringComparer.Ordinal);

    public AnalysisCache(string analysisDirectory)
    {
        _embeddingsPath = Path.Combine(analysisDirectory, "cache", "embeddings.jsonl");
        _themesDirectory = Path.Combine(analysisDirectory, "cache", "themes");
        _groupingsDirectory = Path.Combine(analysisDirectory, "cache", "groupings");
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

    public ThemeDraft? GetTheme(string key) => Read(_themesDirectory, key, AnalysisJson.Context.ThemeDraft);

    public Task SaveThemeAsync(string key, ThemeDraft draft, CancellationToken cancellationToken) =>
        WriteAsync(_themesDirectory, key, JsonSerializer.SerializeToUtf8Bytes(draft, AnalysisJson.Context.ThemeDraft), cancellationToken);

    public ThemeGrouping? GetGrouping(string key) => Read(_groupingsDirectory, key, AnalysisJson.Context.ThemeGrouping);

    public Task SaveGroupingAsync(string key, ThemeGrouping grouping, CancellationToken cancellationToken) =>
        WriteAsync(_groupingsDirectory, key, JsonSerializer.SerializeToUtf8Bytes(grouping, AnalysisJson.Context.ThemeGrouping), cancellationToken);

    private static T? Read<T>(string directory, string key, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        var path = Path.Combine(directory, key + ".json");
        if (!File.Exists(path))
        {
            return default;
        }

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize(stream, type);
    }

    private static async Task WriteAsync(string directory, string key, byte[] bytes, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, key + ".json");
        var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, bytes, cancellationToken).ConfigureAwait(false);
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
