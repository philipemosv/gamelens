using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameLens.Publishing;

/// <summary>One game of the Steam catalog: what a suggestion needs.</summary>
public sealed record CatalogEntry(uint AppId, string Name);

/// <summary>data/catalog/current.json: which catalog version the site reads. Cached 5 minutes.</summary>
public sealed record CatalogPointer(int SchemaVersion, string Version, int Games, DateTimeOffset ImportedAt);

/// <summary>
/// Name search over the whole Steam catalog without a server (D-043): static shards in S3, one
/// per 3-character word prefix. Typing "eld" downloads data/catalog/{version}/eld.json (a few KB
/// to ~60 KB compressed) and filters it in the browser; the database is never asked. The rules
/// here are mirrored in web/src/app/data/catalog.ts: change both together.
/// </summary>
public static class CatalogIndex
{
    public const int SchemaVersion = 1;
    public const int KeyLength = 3;

    /// <summary>Words too common to choose a shard ("The Witcher" is found under "wit").</summary>
    public static readonly IReadOnlySet<string> StopWords = new HashSet<string>(StringComparer.Ordinal)
    {
        "the", "and", "for", "with",
    };

    public const string PointerPath = "catalog/current.json";

    public static string ShardPath(string version, string key) => $"catalog/{version}/{key}.json";

    /// <summary>Games per id shard, for name lookup by app id (D-046). Mirrored in web/src/app/data/catalog.ts: change both together.</summary>
    public const uint IdShardSize = 10_000;

    public static uint IdShard(uint appId) => appId / IdShardSize;

    public static string IdShardPath(string version, uint shard) => $"catalog/{version}/ids/{shard}.json";

    /// <summary>Id shards: every game, including names with no search key (non-Latin scripts), sorted by id.</summary>
    public static IReadOnlyDictionary<uint, IReadOnlyList<CatalogEntry>> BuildIdShards(IEnumerable<CatalogEntry> games) =>
        games.GroupBy(g => IdShard(g.AppId))
            .ToDictionary(g => g.Key, g => (IReadOnlyList<CatalogEntry>)[.. g.OrderBy(e => e.AppId)]);

    /// <summary>Lower case, accents removed, every run of other characters a single space: "Pokémon: Red" → ["pokemon", "red"].</summary>
    public static IReadOnlyList<string> Words(string name)
    {
        var text = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var lower = char.ToLowerInvariant(c);
            text.Append(lower is >= 'a' and <= 'z' or >= '0' and <= '9' ? lower : ' ');
        }

        return text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>
    /// The shards a name goes into: the first 3 characters of each word of 3+ characters that is
    /// not a stop word; failing that, its first word ("Ys" → "ys"). Names without a Latin letter or
    /// digit get no key and cannot be found by name (a documented limit).
    /// </summary>
    public static IReadOnlySet<string> Keys(string name)
    {
        var words = Words(name);
        var keys = words.Where(w => w.Length >= KeyLength && !StopWords.Contains(w)).Select(w => w[..KeyLength]).ToHashSet(StringComparer.Ordinal);
        if (keys.Count == 0 && words.Count > 0)
        {
            keys.Add(words[0].Length > KeyLength ? words[0][..KeyLength] : words[0]);
        }

        return keys;
    }

    /// <summary>Shard contents, each sorted by name length then name: short, exact titles first.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<CatalogEntry>> Build(IEnumerable<CatalogEntry> games)
    {
        var shards = new Dictionary<string, List<CatalogEntry>>(StringComparer.Ordinal);
        foreach (var game in games)
        {
            foreach (var key in Keys(game.Name))
            {
                if (!shards.TryGetValue(key, out var list))
                {
                    shards[key] = list = [];
                }

                list.Add(game);
            }
        }

        return shards.ToDictionary(
            s => s.Key,
            s => (IReadOnlyList<CatalogEntry>)[.. s.Value.OrderBy(g => g.Name.Length).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.AppId)],
            StringComparer.Ordinal);
    }

    /// <summary>{"schemaVersion":1,"games":[[504230,"Celeste"],...]}: compact, it is the bulk of the download.</summary>
    public static byte[] SerializeShard(IReadOnlyList<CatalogEntry> games)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            json.WriteNumber("schemaVersion", SchemaVersion);
            json.WriteStartArray("games");
            foreach (var game in games)
            {
                json.WriteStartArray();
                json.WriteNumberValue(game.AppId);
                json.WriteStringValue(game.Name);
                json.WriteEndArray();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return stream.ToArray();
    }

    public static byte[] Serialize(CatalogPointer current) => JsonSerializer.SerializeToUtf8Bytes(current, CatalogJsonContext.Default.CatalogPointer);

    public static CatalogPointer ReadPointer(byte[] content) =>
        JsonSerializer.Deserialize(content, CatalogJsonContext.Default.CatalogPointer) ?? throw new InvalidDataException("current.json is empty.");
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(CatalogPointer))]
internal sealed partial class CatalogJsonContext : JsonSerializerContext;
