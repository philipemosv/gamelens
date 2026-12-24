using GameLens.Publishing;

namespace GameLens.Pipeline;

public sealed record StoredObject(byte[] Content, string ETag);

/// <param name="CacheControl">Sent to browsers and CloudFront. Without it CloudFront keeps a file for 24 hours (default TTL of CachingOptimized).</param>
public sealed record ObjectHeaders(string ContentType, string? CacheControl = null);

/// <summary>An S3 bucket, or an in-memory one in tests. Keys use '/' separators.</summary>
public interface IObjectStore
{
    /// <returns>Null when the key does not exist.</returns>
    Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken);

    Task PutAsync(string key, byte[] content, ObjectHeaders headers, CancellationToken cancellationToken);

    /// <summary>
    /// Conditional write (optimistic concurrency, like a SQL rowversion check): succeeds only if the
    /// object still has <paramref name="ifMatchETag"/>, or, when it is null, does not exist yet.
    /// </summary>
    /// <returns>False when someone else wrote first; nothing was written.</returns>
    Task<bool> TryPutAsync(string key, byte[] content, ObjectHeaders headers, string? ifMatchETag, CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken);

    /// <returns>False when the key does not exist.</returns>
    Task<bool> DownloadAsync(string key, string path, CancellationToken cancellationToken);

    Task UploadAsync(string path, string key, ObjectHeaders headers, CancellationToken cancellationToken);

    /// <summary>Keys that do not exist are ignored.</summary>
    Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken);
}

public interface IAnalyzeSender
{
    Task SendAsync(AnalyzeRequest request, CancellationToken cancellationToken);
}

/// <summary>Where everything lives. Deterministic keys are what make a repeated message harmless.</summary>
public static class StorageKeys
{
    public static readonly ObjectHeaders Json = new("application/json");
    public static readonly ObjectHeaders JsonLines = new("application/x-ndjson");

    /// <summary>Same cache as the reports CI used to upload: CloudFront and browsers keep them at most a minute.</summary>
    public static readonly ObjectHeaders PublicJson = new("application/json", "public, max-age=60");

    /// <summary>Polled every few seconds by open pages: a stale answer must not last long.</summary>
    public static readonly ObjectHeaders StatusJson = new("application/json", "public, max-age=5");

    public static string Snapshot(uint appId, string requestId) => $"snapshots/{appId}/{requestId}/";

    public static string Manifest(uint appId, string requestId) => Snapshot(appId, requestId) + "manifest.json";

    public static string Reviews(uint appId, string requestId) => Snapshot(appId, requestId) + "reviews.jsonl";

    public static string Monthly(uint appId, string requestId) => Snapshot(appId, requestId) + "monthly.json";

    public static string Themes(uint appId, string requestId) => $"analysis/{appId}/{requestId}/themes.json";

    public static string Assignments(uint appId, string requestId) => $"analysis/{appId}/{requestId}/assignments.json";

    /// <summary>Paid results (embeddings, LLM answers) of one game, shared by all its requests.</summary>
    public static string Cache(uint appId) => $"cache/{appId}/";

    public static string Status(string requestId, string stage) => $"status/{requestId}/{stage}.json";

    public static string SiteReport(uint appId) => "data/" + ReportBuilder.ReportPath(appId);

    public const string SiteIndex = "data/games.json";

    public static string SiteStatus(uint appId) => $"data/status/{appId}.json";
}
