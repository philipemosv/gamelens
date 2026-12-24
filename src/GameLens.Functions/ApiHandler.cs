using System.Globalization;
using System.Text;
using System.Text.Json;

using Amazon.Lambda.APIGatewayEvents;

using GameLens.Pipeline;

using Microsoft.Extensions.Logging;

namespace GameLens.Functions;

/// <summary>
/// HTTP for <see cref="AnalysisRequests"/>: one route, a tiny JSON body {"appId": 504230}, a
/// JSON answer {"state": "...", "retryAfterSeconds": n}. Nothing a visitor sends is logged.
/// </summary>
internal static partial class ApiHandler
{
    public const string Route = "POST /api/analyses";
    public const int MaxBodyBytes = 256;

    public static async Task<APIGatewayHttpApiV2ProxyResponse> HandleAsync(
        APIGatewayHttpApiV2ProxyRequest request, AnalysisRequests requests, ILogger logger, CancellationToken cancellationToken)
    {
        if (request.RouteKey != Route)
        {
            return Reply(new RequestReply(404, "not-found"));
        }

        if (ReadAppId(request) is not { } appId)
        {
            return Reply(new RequestReply(400, "invalid"));
        }

        try
        {
            return Reply(await requests.RequestAsync(appId, cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            LogTimedOut(logger, appId);
            return Reply(new RequestReply(503, RequestReply.Unavailable, RetryAfterSeconds: 10));
        }
#pragma warning disable CA1031 // An unexpected failure is logged as an error (which raises the pipeline-errors alarm) and answered as 503, never as a bare 500.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex, appId);
            return Reply(new RequestReply(503, RequestReply.Unavailable, RetryAfterSeconds: 30));
        }
    }

    /// <summary>Steam app ids are stored as PostgreSQL integer.</summary>
    public const uint MaxAppId = int.MaxValue;

    /// <returns>Null unless the body is exactly an object with a positive integer "appId".</returns>
    internal static uint? ReadAppId(APIGatewayHttpApiV2ProxyRequest request)
    {
        if (string.IsNullOrEmpty(request.Body))
        {
            return null;
        }

        byte[] body;
        try
        {
            body = request.IsBase64Encoded ? Convert.FromBase64String(request.Body) : Encoding.UTF8.GetBytes(request.Body);
        }
        catch (FormatException)
        {
            return null;
        }

        if (body.Length > MaxBodyBytes)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("appId", out var id)
                && id.ValueKind == JsonValueKind.Number
                && id.TryGetUInt32(out var appId)
                && appId is > 0 and <= MaxAppId
                ? appId
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static APIGatewayHttpApiV2ProxyResponse Reply(RequestReply reply)
    {
        var headers = new Dictionary<string, string>
        {
            ["Content-Type"] = "application/json",
            ["Cache-Control"] = "no-store",
        };
        if (reply.RetryAfterSeconds is { } seconds)
        {
            headers["Retry-After"] = seconds.ToString(CultureInfo.InvariantCulture);
        }

        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("state", reply.State);
            if (reply.RetryAfterSeconds is { } retry)
            {
                json.WriteNumber("retryAfterSeconds", retry);
            }

            json.WriteEndObject();
        }

        return new APIGatewayHttpApiV2ProxyResponse { StatusCode = reply.HttpStatus, Headers = headers, Body = Encoding.UTF8.GetString(stream.ToArray()) };
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "App {AppId}: request failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, uint appId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "App {AppId}: request did not finish before the function's deadline")]
    private static partial void LogTimedOut(ILogger logger, uint appId);
}
