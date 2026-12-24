using Amazon.CDK;

using GameLens.Infrastructure;

// Deployed by the owner with short-lived admin credentials (README, "Infrastructure"):
// dotnet publish src/GameLens.Functions -c Release -r linux-arm64 -o artifacts/functions
// npx aws-cdk@2.1152.0 deploy GameLensGitHubOidc GameLensSite GameLensPipeline [-c alertEmail=...]
var current = System.Environment.GetEnvironmentVariable("CDK_DEFAULT_ACCOUNT");
if (current is not null && current != SiteSettings.AccountId)
{
    // The CLI sets CDK_DEFAULT_ACCOUNT from the logged-in credentials.
    await Console.Error.WriteLineAsync(
        $"Refusing to run: logged in to account ...{current[^4..]}, but GameLens lives in ...{SiteSettings.AccountId[^4..]}. "
        + "Sign out of the console, sign in to the GameLens account and run `aws login` again.");
    return 1;
}

var app = new App();
var env = new Amazon.CDK.Environment
{
    // Explicit: CDK itself also refuses credentials for any other account.
    Account = SiteSettings.AccountId,
    Region = SiteSettings.Region,
};

var oidc = new GitHubOidcStack(app, "GameLensGitHubOidc", new StackProps { Env = env, Description = "GitHub Actions OIDC provider (shared)" });
var site = new SiteStack(app, "GameLensSite", new StackProps { Env = env, Description = "GameLens public site: S3 + CloudFront" });
site.AddStackDependency(oidc);

// cdk.json runs this program from src/GameLens.Infrastructure.
var functions = Path.GetFullPath(Path.Combine("..", "..", PipelineSettings.FunctionsPublishDirectory));
if (!File.Exists(Path.Combine(functions, "GameLens.Functions.dll")))
{
    await Console.Error.WriteLineAsync(
        $"No published functions in {functions}. Run from the repository root first: "
        + $"dotnet publish src/GameLens.Functions -c Release -r linux-arm64 -o {PipelineSettings.FunctionsPublishDirectory}");
    return 1;
}

_ = new PipelineStack(app, "GameLensPipeline", new PipelineStackProps
{
    Env = env,
    Description = "GameLens on-demand analysis: SQS + Lambda",
    SiteBucket = site.Bucket,
    FunctionsAsset = functions,
    AlertEmail = app.Node.TryGetContext("alertEmail") as string,
});

app.Synth();
return 0;
