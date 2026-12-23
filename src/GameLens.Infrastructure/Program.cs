using Amazon.CDK;

using GameLens.Infrastructure;

// Deployed by the owner with short-lived admin credentials (README, "Infrastructure"):
// npx aws-cdk@2.1152.0 deploy GameLensGitHubOidc GameLensSite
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

app.Synth();
return 0;
