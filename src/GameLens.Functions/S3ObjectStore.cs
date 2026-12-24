using System.Net;

using Amazon.S3;
using Amazon.S3.Model;

using GameLens.Pipeline;

namespace GameLens.Functions;

/// <summary>
/// One S3 bucket. A missing key is only reported as 404 when the role may list the bucket;
/// without s3:ListBucket S3 answers 403 and hides whether the key exists (D-037).
/// </summary>
internal sealed class S3ObjectStore(IAmazonS3 s3, string bucket) : IObjectStore
{
    public async Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await s3.GetObjectAsync(bucket, key, cancellationToken).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            await response.ResponseStream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            return new StoredObject(buffer.ToArray(), response.ETag);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task PutAsync(string key, byte[] content, ObjectHeaders headers, CancellationToken cancellationToken) =>
        s3.PutObjectAsync(Request(key, content, headers), cancellationToken);

    public async Task<bool> TryPutAsync(string key, byte[] content, ObjectHeaders headers, string? ifMatchETag, CancellationToken cancellationToken)
    {
        var request = Request(key, content, headers);
        if (ifMatchETag is null)
        {
            request.IfNoneMatch = "*";
        }
        else
        {
            request.IfMatch = ifMatchETag;
        }

        try
        {
            await s3.PutObjectAsync(request, cancellationToken).ConfigureAwait(false);
            return true;
        }
        // 412: the ETag no longer matches (or the key now exists). 409: a concurrent conditional
        // write to the same key is in progress. Both mean "someone else wrote first".
        catch (AmazonS3Exception ex) when (ex.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken)
    {
        var keys = new List<string>();
        var request = new ListObjectsV2Request { BucketName = bucket, Prefix = prefix };
        await foreach (var item in s3.Paginators.ListObjectsV2(request).S3Objects.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            keys.Add(item.Key);
        }

        return keys;
    }

    public async Task<bool> DownloadAsync(string key, string path, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await s3.GetObjectAsync(bucket, key, cancellationToken).ConfigureAwait(false);
            await using var file = File.Create(path);
            await response.ResponseStream.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public Task UploadAsync(string path, string key, ObjectHeaders headers, CancellationToken cancellationToken)
    {
        var request = new PutObjectRequest { BucketName = bucket, Key = key, FilePath = path, ContentType = headers.ContentType };
        request.Headers.CacheControl = headers.CacheControl;
        return s3.PutObjectAsync(request, cancellationToken);
    }

    /// <summary>DeleteObjects: up to 1,000 keys per call.</summary>
    public async Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        foreach (var chunk in keys.Chunk(1000))
        {
            var response = await s3.DeleteObjectsAsync(new DeleteObjectsRequest
            {
                BucketName = bucket,
                Objects = [.. chunk.Select(k => new KeyVersion { Key = k })],
                Quiet = true,
            }, cancellationToken).ConfigureAwait(false);
            if (response.DeleteErrors is { Count: > 0 } errors)
            {
                throw new IOException($"{errors.Count} objects not deleted, first: {errors[0].Key} ({errors[0].Code}).");
            }
        }
    }

    private PutObjectRequest Request(string key, byte[] content, ObjectHeaders headers)
    {
        var request = new PutObjectRequest
        {
            BucketName = bucket,
            Key = key,
            InputStream = new MemoryStream(content),
            ContentType = headers.ContentType,
        };
        request.Headers.CacheControl = headers.CacheControl;
        return request;
    }
}
