namespace GameLens.Infrastructure;

/// <summary>Fixed values of the deployment. Nothing here is secret.</summary>
internal static class SiteSettings
{
    public const string Region = "us-east-1";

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
