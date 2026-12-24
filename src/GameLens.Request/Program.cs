using System.Globalization;
using System.Net;
using System.Text;

using Amazon.CloudFormation;
using Amazon.CloudFormation.Model;
using Amazon.RDSDataService;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SQS;

using GameLens.Core.Games;
using GameLens.Database;
using GameLens.Pipeline;

using Microsoft.Extensions.Logging.Abstractions;

// Usage (from the repository root, with the owner's short-lived login; README "Pipeline"):
//   AWS_PROFILE=gamelens-admin AWS_REGION=us-east-2 dotnet run --project src/GameLens.Request -- --app 1145360
//   ... -- --app 504230 --name "Celeste"        any game; the name is needed when it is not in games.json
//   ... -- --status <requestId>                 what each stage did
// Only the owner can send: the queue accepts messages from principals of this account with
// sqs:SendMessage (admin). Like a visitor's request, it goes through the database (one active job
// per game, counted), but it is never capped and it re-analyses even a fresh report (D-043).

const string CollectQueue = "gamelens-collect";
const string PipelineStackName = "GameLensPipeline";
const string DataStackName = "GameLensData";
const string SiteStackName = "GameLensSite";

string? Option(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

if (Option("--status") is { } statusId)
{
    return await StatusAsync(statusId, cancellation.Token);
}

if (!uint.TryParse(Option("--app"), NumberStyles.None, CultureInfo.InvariantCulture, out var appId) || appId == 0)
{
    await Console.Error.WriteLineAsync("Usage: --app <steam app id> [--name <game name>] | --status <request id>");
    return 2;
}

var catalog = GameCatalog.Load(Path.Combine(AppContext.BaseDirectory, GameCatalog.FileName));
var name = Option("--name") ?? catalog.FirstOrDefault(g => g.AppId.Value == appId)?.Name;

using var cloudFormation = new AmazonCloudFormationClient();
var data = await OutputsAsync(cloudFormation, DataStackName, cancellation.Token);
var siteBucket = (await OutputsAsync(cloudFormation, SiteStackName, cancellation.Token))["BucketName"];
using var rdsData = new AmazonRDSDataServiceClient();
var db = new RdsDataApi(rdsData, new DataApiTarget(data["ClusterArn"], data["SecretArn"], data["DatabaseName"]),
    TimeSpan.FromSeconds(90), TimeProvider.System, NullLogger<RdsDataApi>.Instance);
var jobs = new PostgresJobStore(db);

Console.WriteLine("Asking the database (up to ~30 s if it is paused)...");
var requestId = Guid.NewGuid().ToString("D");
var result = await jobs.RequestAnalysisAsync(appId, requestId, Requester.Owner, name,
    new RequestLimits(Daily: null, Monthly: null, StaleAfter: new RequestOptions().StaleAfter), cancellation.Token);
switch (result.Outcome)
{
    case RequestOutcome.UnknownGame:
        await Console.Error.WriteLineAsync($"App {appId} is not in the imported Steam catalog: pass its name with --name \"...\".");
        return 2;
    case RequestOutcome.Existing:
        Console.WriteLine($"{result.Name} ({appId}) already has an active job: {result.RequestId} ({JobStates.Name(result.State!.Value)}).");
        return 0;
    case RequestOutcome.Created:
        break;
    default:
        await Console.Error.WriteLineAsync($"Unexpected outcome {result.Outcome} for an owner request.");
        return 1;
}

var request = new CollectRequest(Messages.Schema, requestId, appId, result.Name!, DateTimeOffset.UtcNow);
var body = Messages.Write(request);
using var s3 = new AmazonS3Client();
var progress = new JobProgress(jobs, new StatusFileStore(s3, siteBucket), TimeProvider.System, NullLogger<JobProgress>.Instance);
try
{
    // Same validation as the function: a message the collector would reject never leaves this machine.
    _ = Messages.ReadCollect(body);
    await progress.PublishAsync(appId, JobState.Queued, cancellation.Token);
    using var sqs = new AmazonSQSClient();
    var queueUrl = (await sqs.GetQueueUrlAsync(CollectQueue, cancellation.Token)).QueueUrl;
    await sqs.SendMessageAsync(queueUrl, body, cancellation.Token);
}
catch (Exception ex)
{
    // Ctrl+C included: a job nobody will run would block the game until it expires.
    await progress.MoveAsync(requestId, appId, JobState.Failed, "Could not be queued by the owner CLI.", CancellationToken.None);
    await Console.Error.WriteLineAsync($"Not queued ({ex.GetType().Name}: {ex.Message}); the job was closed as failed.");
    return 1;
}

Console.WriteLine($"""
    Queued {result.Name} ({appId}). Request id: {request.RequestId}
    Follow it:
      aws logs tail /aws/lambda/gamelens-collect --follow --since 5m
      aws logs tail /aws/lambda/gamelens-analyze --follow --since 5m
      dotnet run --project src/GameLens.Request -- --status {request.RequestId}
    """);
return 0;

static async Task<Dictionary<string, string>> OutputsAsync(AmazonCloudFormationClient cloudFormation, string stackName, CancellationToken cancellationToken)
{
    var stack = (await cloudFormation.DescribeStacksAsync(new DescribeStacksRequest { StackName = stackName }, cancellationToken)).Stacks.Single();
    return stack.Outputs.ToDictionary(o => o.OutputKey, o => o.OutputValue, StringComparer.Ordinal);
}

static async Task<int> StatusAsync(string requestId, CancellationToken cancellationToken)
{
    if (!Guid.TryParseExact(requestId, "D", out _))
    {
        await Console.Error.WriteLineAsync("--status needs the request id printed when the request was queued.");
        return 2;
    }

    using var cloudFormation = new AmazonCloudFormationClient();
    var stack = (await cloudFormation.DescribeStacksAsync(new DescribeStacksRequest { StackName = PipelineStackName }, cancellationToken)).Stacks.Single();
    var bucket = stack.Outputs.Single(o => o.OutputKey == "DataBucketName").OutputValue;

    using var s3 = new AmazonS3Client();
    foreach (var stage in new[] { "collect", "analyze" })
    {
        try
        {
            using var response = await s3.GetObjectAsync(bucket, StorageKeys.Status(requestId, stage), cancellationToken);
            using var reader = new StreamReader(response.ResponseStream, Encoding.UTF8);
            Console.WriteLine($"{stage}: {await reader.ReadToEndAsync(cancellationToken)}");
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            Console.WriteLine($"{stage}: not finished (still running, waiting for a retry, or in the dead-letter queue)");
        }
    }

    return 0;
}

/// <summary>Only what <see cref="JobProgress"/> needs: writing the public status file.</summary>
internal sealed class StatusFileStore(IAmazonS3 s3, string bucket) : IObjectStore
{
    public Task PutAsync(string key, byte[] content, ObjectHeaders headers, CancellationToken cancellationToken)
    {
        var request = new PutObjectRequest { BucketName = bucket, Key = key, InputStream = new MemoryStream(content), ContentType = headers.ContentType };
        request.Headers.CacheControl = headers.CacheControl;
        return s3.PutObjectAsync(request, cancellationToken);
    }

    public Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> TryPutAsync(string key, byte[] content, ObjectHeaders headers, string? ifMatchETag, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> DownloadAsync(string key, string path, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task UploadAsync(string path, string key, ObjectHeaders headers, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken) => throw new NotSupportedException();
}
