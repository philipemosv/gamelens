using GameLens.Core.Games;
using GameLens.Core.Reviews;
using GameLens.Core.Steam;

namespace GameLens.Pipeline;

/// <summary>
/// Name and dates of the game to analyse. Catalog games (games.json) keep their curated values;
/// for any other game the name comes from the request and the first review day is found by
/// asking Steam for review counts (about 13 requests, binary search over days).
/// </summary>
public sealed class GameResolver(ISteamReviewClient steam, IReadOnlyList<Game> catalog, PipelineOptions options)
{
    public async Task<(Game Game, int SteamCalls)> ResolveAsync(uint appId, string name, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var known = catalog.FirstOrDefault(g => g.AppId.Value == appId);
        if (known is not null)
        {
            return (known, 0);
        }

        var id = new SteamAppId(appId);
        var start = new DateTimeOffset(options.EarliestReviewDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var calls = 0;

        async Task<bool> AnyBefore(DateTimeOffset end)
        {
            calls++;
            var page = await steam.GetPageAsync(id, new DateRange(start, end), ISteamReviewClient.FirstPageCursor, cancellationToken, pageSize: 1)
                .ConfigureAwait(false);
            return (page.Summary ?? throw new InvalidDataException("First page has no summary.")).TotalReviews > 0;
        }

        // Smallest day d with reviews in [start, d + 1 day): reviews exist before the end of day d.
        var low = 0;
        var high = (int)(now.UtcDateTime.Date - start.UtcDateTime).TotalDays;
        if (!await AnyBefore(now).ConfigureAwait(false))
        {
            throw new TerminalPipelineException($"App {appId} has no English reviews on Steam.");
        }

        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (await AnyBefore(start.AddDays(middle + 1)).ConfigureAwait(false))
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        var firstDay = DateOnly.FromDateTime(start.AddDays(low).UtcDateTime);

        // Release date is unknown without the (undocumented) store API; equal dates hide the
        // early access note in the page instead of showing a wrong one.
        return (new Game(name.Trim(), id, firstDay, firstDay), calls);
    }
}
