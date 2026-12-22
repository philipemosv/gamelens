using System.Text.Json;
using System.Text.Json.Serialization;

using GameLens.Core.Steam;

namespace GameLens.Core.Games;

/// <summary>The static list of supported games (games.json at the repository root).</summary>
public static class GameCatalog
{
    public const string FileName = "games.json";

    public static IReadOnlyList<Game> Load(string path)
    {
        using var stream = File.OpenRead(path);
        var entries = JsonSerializer.Deserialize(stream, GameCatalogJsonContext.Default.ListGameEntry)
            ?? throw new InvalidDataException($"'{path}' is empty.");

        return [.. entries.Select(e => new Game(e.Name, new SteamAppId(e.AppId), e.ReviewsSince, e.ReleaseDate))];
    }
}

internal sealed record GameEntry(string Name, uint AppId, DateOnly ReviewsSince, DateOnly ReleaseDate);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<GameEntry>))]
internal sealed partial class GameCatalogJsonContext : JsonSerializerContext;
