using System.Globalization;
using System.Text;

using GameLens.Core.Steam;
using GameLens.Publishing;

using Microsoft.Extensions.Logging;

namespace GameLens.Pipeline;

/// <param name="LastModified">When Steam last changed the app's store data.</param>
public sealed record CatalogGame(uint AppId, string Name, DateTimeOffset LastModified);

/// <summary>The games table: the API's authority for "this app exists, and this is its name".</summary>
public interface ICatalogStore
{
    /// <returns>Rows inserted or changed.</returns>
    Task<long> UpsertAsync(IReadOnlyCollection<CatalogGame> games, CancellationToken cancellationToken);
}

/// <summary>
/// Weekly (EventBridge Scheduler): the whole Steam catalog into the database and into the search
/// shards of the site. Shards go to a new version folder and current.json is switched last, so a
/// visitor never mixes two versions; folders older than the previous version are deleted.
/// </summary>
public sealed partial class CatalogImportJob(
    ISteamAppList steam,
    ICatalogStore store,
    IObjectStore site,
    TimeProvider time,
    ILogger<CatalogImportJob> logger)
{
    /// <summary>A loop guard: 5 pages today.</summary>
    public const int MaxPages = 20;

    /// <summary>Parallel uploads to S3 (about 6,000 small files).</summary>
    public const int UploadParallelism = 16;

    /// <summary>Immutable: a version folder is never rewritten.</summary>
    public static readonly ObjectHeaders ShardHeaders = new("application/json", "public, max-age=31536000, immutable");

    public static readonly ObjectHeaders PointerHeaders = new("application/json", "public, max-age=300");

    /// <summary>A new list smaller than this share of the current one is treated as a broken answer.</summary>
    public const double MinShareOfPrevious = 0.8;

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var games = await DownloadAsync(cancellationToken).ConfigureAwait(false);
        var previous = await site.GetAsync("data/" + CatalogIndex.PointerPath, cancellationToken).ConfigureAwait(false);
        var previousCount = previous is null ? 0 : CatalogIndex.ReadPointer(previous.Content).Games;
        if (games.Count == 0 || games.Count < previousCount * MinShareOfPrevious)
        {
            // An empty or cut answer from Steam must not replace a good catalog (the failure raises the import alarm).
            throw new InvalidDataException($"Steam listed {games.Count} games, the current catalog has {previousCount}: nothing was replaced.");
        }

        var changed = await store.UpsertAsync(games, cancellationToken).ConfigureAwait(false);
        LogStored(games.Count, changed);

        var now = time.GetUtcNow();
        var version = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var entries = games.Select(g => new CatalogEntry(g.AppId, g.Name)).ToList();
        var shards = CatalogIndex.Build(entries);
        var files = shards.Select(s => (Key: CatalogIndex.ShardPath(version, s.Key), Games: s.Value))
            .Concat(CatalogIndex.BuildIdShards(entries).Select(s => (Key: CatalogIndex.IdShardPath(version, s.Key), Games: s.Value)));
        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = UploadParallelism, CancellationToken = cancellationToken },
            async (file, ct) => await site.PutAsync("data/" + file.Key, CatalogIndex.SerializeShard(file.Games), ShardHeaders, ct)
                .ConfigureAwait(false)).ConfigureAwait(false);

        await site.PutAsync("data/" + CatalogIndex.PointerPath,
            CatalogIndex.Serialize(new CatalogPointer(CatalogIndex.SchemaVersion, version, games.Count, now)), PointerHeaders, cancellationToken)
            .ConfigureAwait(false);
        LogPublished(version, shards.Count);

        // Keep the previous version for pages that read the old current.json (cached 5 minutes).
        var keep = new HashSet<string>(StringComparer.Ordinal) { version };
        if (previous is not null)
        {
            keep.Add(CatalogIndex.ReadPointer(previous.Content).Version);
        }

        // Any depth under an old version folder (name shards and ids/); never current.json or a folder that is not a version.
        var stale = (await site.ListAsync("data/catalog/", cancellationToken).ConfigureAwait(false))
            .Where(k => k.Split('/') is ["data", "catalog", var folder, _, ..] && VersionFolder().IsMatch(folder) && !keep.Contains(folder))
            .ToList();
        if (stale.Count > 0)
        {
            await site.DeleteAsync(stale, cancellationToken).ConfigureAwait(false);
            LogDeleted(stale.Count);
        }

        return games.Count;
    }

    private async Task<List<CatalogGame>> DownloadAsync(CancellationToken cancellationToken)
    {
        var games = new Dictionary<uint, CatalogGame>();
        var skipped = 0;
        var last = 0u;
        for (var page = 1; ; page++)
        {
            if (page > MaxPages)
            {
                throw new InvalidDataException($"The Steam catalog has more than {MaxPages} pages; raise CatalogImportJob.MaxPages after checking why.");
            }

            var result = await steam.GetPageAsync(last, cancellationToken).ConfigureAwait(false);
            foreach (var app in result.Apps)
            {
                if (app.AppId == 0 || CleanName(app.Name) is not { } name)
                {
                    skipped++;
                    continue;
                }

                games[app.AppId] = new CatalogGame(app.AppId, name, DateTimeOffset.FromUnixTimeSeconds(app.LastModified));
            }

            if (!result.HaveMore || result.Apps.Count == 0)
            {
                break;
            }

            last = result.LastAppId;
        }

        LogDownloaded(games.Count, skipped);
        return [.. games.Values];
    }

    /// <summary>
    /// Fits <see cref="Messages.ReadCollect"/> (and the database check): control characters and
    /// repeated spaces collapse, the name is cut at 100 characters without splitting a character.
    /// </summary>
    /// <returns>Null when nothing printable is left.</returns>
    public static string? CleanName(string? name)
    {
        if (name is null)
        {
            return null;
        }

        var text = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            var space = char.IsWhiteSpace(c) || char.IsControl(c);
            if (space)
            {
                if (text.Length > 0 && text[^1] != ' ')
                {
                    text.Append(' ');
                }
            }
            else
            {
                text.Append(c);
            }
        }

        var clean = text.ToString().Trim();
        if (clean.Length > Messages.MaxNameLength)
        {
            var cut = Messages.MaxNameLength;
            if (char.IsHighSurrogate(clean[cut - 1]))
            {
                cut--;
            }

            clean = clean[..cut].TrimEnd();
        }

        return clean.Length == 0 ? null : clean;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Steam catalog: {Games} games downloaded, {Skipped} skipped (no id or no printable name)")]
    private partial void LogDownloaded(int games, int skipped);

    [LoggerMessage(Level = LogLevel.Information, Message = "Catalog: {Games} games in the database, {Changed} inserted or changed")]
    private partial void LogStored(int games, long changed);

    [LoggerMessage(Level = LogLevel.Information, Message = "Catalog version {Version}: {Shards} shards published")]
    private partial void LogPublished(string version, int shards);

    [LoggerMessage(Level = LogLevel.Information, Message = "Catalog: {Files} files of older versions deleted")]
    private partial void LogDeleted(int files);

    [System.Text.RegularExpressions.GeneratedRegex(@"^\d{8}T\d{6}Z$")]
    private static partial System.Text.RegularExpressions.Regex VersionFolder();
}
