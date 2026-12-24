using Amazon.CloudFormation;
using Amazon.CloudFormation.Model;
using Amazon.RDSDataService;

using GameLens.Database;

using Microsoft.Extensions.Logging;

// Applies the database migrations (src/GameLens.Database/Migrations) through the Data API, with the
// owner's short-lived login. Run after the first deploy of GameLensData and after adding a migration,
// before deploying functions that need it (README "Database"):
//   AWS_PROFILE=gamelens-admin AWS_REGION=us-east-2 dotnet run --project src/GameLens.Migrate
// The CI role has no database permission: schema changes are always a deliberate owner step.

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

using var loggers = LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true));
using var cloudFormation = new AmazonCloudFormationClient();
var stack = (await cloudFormation.DescribeStacksAsync(new DescribeStacksRequest { StackName = "GameLensData" }, cancellation.Token)).Stacks.Single();
var outputs = stack.Outputs.ToDictionary(o => o.OutputKey, o => o.OutputValue, StringComparer.Ordinal);

using var rdsData = new AmazonRDSDataServiceClient();
var db = new RdsDataApi(rdsData, new DataApiTarget(outputs["ClusterArn"], outputs["SecretArn"], outputs["DatabaseName"]),
    TimeSpan.FromSeconds(90), TimeProvider.System, loggers.CreateLogger<RdsDataApi>());

Console.WriteLine("Connecting (the database may take ~15-30 s to resume)...");
var applied = await new Migrator(db, loggers.CreateLogger<Migrator>()).ApplyAsync(cancellation.Token);
Console.WriteLine(applied.Count == 0 ? "Database is up to date." : $"Applied: {string.Join(", ", applied)}");
return 0;
