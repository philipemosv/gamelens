using Amazon.CDK;
using Amazon.CDK.AWS.IAM;

using Constructs;

namespace GameLens.Infrastructure;

/// <summary>
/// Lets GitHub Actions prove who it is to AWS with a short-lived token instead of an access key.
/// One provider per account and URL, shared by every role that trusts GitHub (stage 5 adds more),
/// so it lives apart from the site: destroying the site keeps CI identity.
/// </summary>
public sealed class GitHubOidcStack : Stack
{
    public GitHubOidcStack(Construct scope, string id, IStackProps? props = null)
        : base(scope, id, props)
    {
        // The plain CloudFormation resource: no Lambda-backed custom resource.
        new OidcProviderNative(this, "GitHub", new OidcProviderNativeProps
        {
            Url = $"https://{SiteSettings.GitHubOidcHost}",
            ClientIds = [SiteSettings.GitHubAudience],
        });
    }

    /// <summary>The provider's ARN is predictable, so other stacks name it instead of importing an export.</summary>
    public static string ProviderArn(Stack stack) =>
        $"arn:{stack.Partition}:iam::{stack.Account}:oidc-provider/{SiteSettings.GitHubOidcHost}";
}
