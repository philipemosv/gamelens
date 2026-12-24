using System.Text.Json;

namespace GameLens.Pipeline;

/// <summary>Body of a message on the collect queue: "analyse this game".</summary>
/// <param name="RequestId">GUID chosen by the sender. Names the snapshot, so a duplicate delivery finds the work already done.</param>
/// <param name="Name">Display name. Ignored for games in the static catalog, which keeps its own.</param>
public sealed record CollectRequest(int Schema, string RequestId, uint AppId, string Name, DateTimeOffset RequestedAt);

/// <summary>Body of a message on the analyze queue: "the snapshot of this request is complete".</summary>
public sealed record AnalyzeRequest(int Schema, string RequestId, uint AppId);

/// <summary>
/// A message that can never succeed (bad JSON, unknown schema, invalid fields). It is not
/// acknowledged, so after the queue's maxReceiveCount it moves to the dead-letter queue for a human.
/// </summary>
public sealed class InvalidMessageException(string message) : Exception(message);

public static class Messages
{
    public const int Schema = 1;
    public const int MaxNameLength = 100;

    public static CollectRequest ReadCollect(string body)
    {
        var request = Read(body, PipelineJson.Context.CollectRequest);
        CheckCommon(request.Schema, request.RequestId, request.AppId);
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > MaxNameLength || request.Name.Any(char.IsControl))
        {
            throw new InvalidMessageException($"Name must be 1 to {MaxNameLength} printable characters.");
        }

        return request;
    }

    public static AnalyzeRequest ReadAnalyze(string body)
    {
        var request = Read(body, PipelineJson.Context.AnalyzeRequest);
        CheckCommon(request.Schema, request.RequestId, request.AppId);
        return request;
    }

    public static string Write(CollectRequest request) => JsonSerializer.Serialize(request, PipelineJson.Context.CollectRequest);

    public static string Write(AnalyzeRequest request) => JsonSerializer.Serialize(request, PipelineJson.Context.AnalyzeRequest);

    private static T Read<T>(string body, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        try
        {
            return JsonSerializer.Deserialize(body, type) ?? throw new InvalidMessageException("Empty message.");
        }
        catch (JsonException ex)
        {
            // Only the position: JsonException's own message quotes the offending text, and the
            // body may be anything a sender put there (it would end up in the logs).
            throw new InvalidMessageException(
                $"Message is not valid JSON for {typeof(T).Name} (line {ex.LineNumber}, byte {ex.BytePositionInLine}).");
        }
    }

    private static void CheckCommon(int schema, string? requestId, uint appId)
    {
        if (schema != Schema)
        {
            throw new InvalidMessageException($"Unknown schema {schema}; expected {Schema}.");
        }

        // The id becomes part of S3 keys: only the canonical GUID form is accepted.
        if (requestId is null || !Guid.TryParseExact(requestId, "D", out var parsed) || parsed.ToString("D") != requestId)
        {
            throw new InvalidMessageException("RequestId must be a lower-case GUID (format D).");
        }

        if (appId == 0)
        {
            throw new InvalidMessageException("AppId must be positive.");
        }
    }
}
