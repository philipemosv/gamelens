namespace GameLens.Infrastructure;

/// <summary>Fixed values of the deployment. Nothing here is secret.</summary>
internal static class SiteSettings
{
    /// <summary>
    /// The account's home Region. The AWS-managed organization policy allows only global services
    /// (CloudFront, IAM, S3, Bedrock...) in us-east-1, so CloudFormation runs here (D-037).
    /// CloudFront itself is global; no certificate is needed in us-east-1 without a custom domain.
    /// </summary>
    public const string Region = "us-east-2";

    /// <summary>
    /// The GameLens AWS account. Not a secret (it is in the public deploy logs); pinned so that a
    /// login to the organization's management account can never receive these stacks (D-037).
    /// </summary>
    public const string AccountId = "991265480335";

    /// <summary>Steam's CDN for store images: origin of /store_item_assets/* (live-checked, undocumented; D-043).</summary>
    public const string SteamCdnHost = "shared.akamai.steamstatic.com";

    /// <summary>Requests per second and burst for the whole API (all visitors together).</summary>
    public const double ApiRatePerSecond = 1;

    public const double ApiBurst = 5;

    public const int ApiReservedConcurrency = 5;

    public const string GitHubOidcHost = "token.actions.githubusercontent.com";

    public const string GitHubAudience = "sts.amazonaws.com";

    /// <summary>
    /// The OIDC subject GitHub sends for a job in the <c>production</c> environment of this repo.
    /// Repos created after July 2026 get immutable subjects with owner and repo ids (public numbers),
    /// so a rename or transfer cannot reuse the trust. Read from a real token (D-037), not guessed.
    /// </summary>
    public const string DeploySubject = "repo:philipemosv@19894872/gamelens@1507639964:environment:production";

    /// <summary>
    /// 'self' only: the site loads nothing from other origins. Inline styles stay allowed because
    /// Angular injects component styles as &lt;style&gt; tags; inline scripts do not.
    /// </summary>
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; "
        + "font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'none'; frame-ancestors 'none'";
}
