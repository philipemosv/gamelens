using Amazon.CDK;

using GameLens.Infrastructure;

// Deployed by the owner with short-lived admin credentials (README, "Infrastructure"):
// npx aws-cdk@2.1152.0 deploy GameLensGitHubOidc GameLensSite
var app = new App();
var env = new Amazon.CDK.Environment
{
    Account = System.Environment.GetEnvironmentVariable("CDK_DEFAULT_ACCOUNT"),
    Region = SiteSettings.Region,
};

var oidc = new GitHubOidcStack(app, "GameLensGitHubOidc", new StackProps { Env = env, Description = "GitHub Actions OIDC provider (shared)" });
var site = new SiteStack(app, "GameLensSite", new StackProps { Env = env, Description = "GameLens public site: S3 + CloudFront" });
site.AddStackDependency(oidc);

app.Synth();
