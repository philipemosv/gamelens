using System.Net;

using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

using GameLens.Pipeline;

namespace GameLens.Functions.Tests;

/// <summary>The games.json race depends on these headers and status codes, so they are checked without the network.</summary>
public sealed class S3ObjectStoreTests
{
    /// <summary>Records each PutObject and answers with a chosen status, like S3 would.</summary>
    private sealed class RecordingS3(HttpStatusCode? failWith) : AmazonS3Client(new AnonymousAWSCredentials(), RegionEndpoint.USEast2)
    {
        public List<PutObjectRequest> Puts { get; } = [];

        public override Task<PutObjectResponse> PutObjectAsync(PutObjectRequest request, CancellationToken cancellationToken = default)
        {
            Puts.Add(request);
            return failWith is { } status
                ? throw new AmazonS3Exception("precondition", ErrorType.Sender, "PreconditionFailed", "id", status)
                : Task.FromResult(new PutObjectResponse());
        }
    }

    [Fact]
    public async Task TryPut_WithETag_SendsIfMatchAndCacheControl()
    {
        using var s3 = new RecordingS3(null);

        var written = await new S3ObjectStore(s3, "site").TryPutAsync("data/games.json", [1], StorageKeys.PublicJson, "\"abc\"", TestContext.Current.CancellationToken);

        Assert.True(written);
        Assert.Equal("\"abc\"", s3.Puts[0].IfMatch);
        Assert.Null(s3.Puts[0].IfNoneMatch);
        Assert.Equal("public, max-age=60", s3.Puts[0].Headers.CacheControl);
    }

    [Fact]
    public async Task TryPut_NewFile_SendsIfNoneMatchStar()
    {
        using var s3 = new RecordingS3(null);

        await new S3ObjectStore(s3, "site").TryPutAsync("data/games.json", [1], StorageKeys.PublicJson, null, TestContext.Current.CancellationToken);

        Assert.Equal("*", s3.Puts[0].IfNoneMatch);
        Assert.Null(s3.Puts[0].IfMatch);
    }

    [Theory]
    [InlineData(HttpStatusCode.PreconditionFailed)]
    [InlineData(HttpStatusCode.Conflict)]
    public async Task TryPut_SomeoneWroteFirst_ReturnsFalse(HttpStatusCode status)
    {
        using var s3 = new RecordingS3(status);

        Assert.False(await new S3ObjectStore(s3, "site").TryPutAsync("data/games.json", [1], StorageKeys.PublicJson, "\"abc\"", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TryPut_AccessDenied_Throws()
    {
        using var s3 = new RecordingS3(HttpStatusCode.Forbidden);

        await Assert.ThrowsAsync<AmazonS3Exception>(() =>
            new S3ObjectStore(s3, "site").TryPutAsync("data/games.json", [1], StorageKeys.PublicJson, "\"abc\"", TestContext.Current.CancellationToken));
    }
}
