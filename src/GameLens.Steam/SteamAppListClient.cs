using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

using GameLens.Core.Steam;

namespace GameLens.Steam;

/// <summary>
/// IStoreService/GetAppList with a Steam Web API key. The key travels in the query string (the
/// documented way), so this client is registered without HttpClient logging, and no exception
/// or log line here ever contains the URL.
/// </summary>
public sealed class SteamAppListClient(HttpClient http, string apiKey, TimeProvider time) : ISteamAppList
{
    public const int PageSize = 50_000;
    public const int MaxAttempts = 4;

    public async Task<AppListPage> GetPageAsync(uint lastAppId, CancellationToken cancellationToken)
    {
        var uri = new Uri(BuildRelativeUri(apiKey, lastAppId), UriKind.Relative);
        for (var attempt = 1; ; attempt++)
        {
            HttpStatusCode? status = null;
            try
            {
                using var response = await http.GetAsync(uri, cancellationToken).ConfigureAwait(false);
                status = response.StatusCode;
                if (response.IsSuccessStatusCode)
                {
                    await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    return Parse(await JsonSerializer.DeserializeAsync(body, AppListJsonContext.Default.AppListEnvelope, cancellationToken).ConfigureAwait(false));
                }

                if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    throw new SteamAppListException($"Steam refused the Web API key (HTTP {(int)status}).");
                }
            }
            catch (HttpRequestException) when (attempt < MaxAttempts)
            {
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested && attempt < MaxAttempts)
            {
                // HttpClient timeout.
            }

            if (attempt >= MaxAttempts)
            {
                throw new SteamAppListException($"GetAppList failed {attempt} times (last HTTP status {(status is null ? "none" : ((int)status).ToString(CultureInfo.InvariantCulture))}).");
            }

            await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), time, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static string BuildRelativeUri(string key, uint lastAppId) =>
        "IStoreService/GetAppList/v1/?key=" + Uri.EscapeDataString(key)
        + "&include_games=true&include_dlc=false&include_software=false&include_videos=false&include_hardware=false"
        + "&max_results=" + PageSize.ToString(CultureInfo.InvariantCulture)
        + "&last_appid=" + lastAppId.ToString(CultureInfo.InvariantCulture);

    internal static AppListPage Parse(AppListEnvelope? envelope)
    {
        var response = envelope?.Response ?? throw new InvalidDataException("GetAppList returned no response object.");
        return new AppListPage(
            [.. (response.Apps ?? []).Select(a => new SteamApp(a.AppId, a.Name ?? "", a.LastModified))],
            response.HaveMoreResults,
            response.LastAppId);
    }
}

public sealed class SteamAppListException(string message) : Exception(message);

internal sealed record AppListEnvelope([property: JsonPropertyName("response")] AppListResponse? Response);

internal sealed record AppListResponse(
    [property: JsonPropertyName("apps")] IReadOnlyList<AppListItem>? Apps,
    [property: JsonPropertyName("have_more_results")] bool HaveMoreResults,
    [property: JsonPropertyName("last_appid")] uint LastAppId);

internal sealed record AppListItem(
    [property: JsonPropertyName("appid")] uint AppId,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("last_modified")] long LastModified);

[JsonSerializable(typeof(AppListEnvelope))]
internal sealed partial class AppListJsonContext : JsonSerializerContext;
