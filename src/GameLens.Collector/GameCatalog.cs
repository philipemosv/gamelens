using System.Text.Json;

using GameLens.Core.Games;
using GameLens.Core.Steam;

namespace GameLens.Collector;

/// <summary>The static list of supported games (games.json).</summary>
internal static class GameCatalog
{
    public static IReadOnlyList<Game> Load(string path)
    {
        using var stream = File.OpenRead(path);
        var entries = JsonSerializer.Deserialize(stream, CollectorJson.Context.ListGameEntry)
            ?? throw new InvalidDataException($"'{path}' is empty.");

        return [.. entries.Select(e => new Game(e.Name, new SteamAppId(e.AppId), e.ReviewsSince))];
    }
}

internal sealed record GameEntry(string Name, uint AppId, DateOnly ReviewsSince);
