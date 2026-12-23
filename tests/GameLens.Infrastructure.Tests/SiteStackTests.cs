using System.Diagnostics;
using System.Text.Json;

using Amazon.CDK;
using Amazon.CDK.Assertions;

using GameLens.Infrastructure;

namespace GameLens.Infrastructure.Tests;

public sealed class SiteStackTests
{
    private static readonly Lazy<Template> Site = new(() =>
    {
        var app = new App();
        return Template.FromStack(new SiteStack(app, "Site", new StackProps { Env = new Amazon.CDK.Environment { Account = "111122223333", Region = "us-east-2" } }));
    });

    private static Dictionary<string, object> Props(params (string Key, object Value)[] items) => items.ToDictionary(i => i.Key, i => i.Value);

    [Fact]
    public void Bucket_IsPrivateAndEncrypted()
    {
        Site.Value.HasResourceProperties("AWS::S3::Bucket", Props(
            ("PublicAccessBlockConfiguration", Props(("BlockPublicAcls", true), ("BlockPublicPolicy", true), ("IgnorePublicAcls", true), ("RestrictPublicBuckets", true))),
            ("BucketEncryption", Match.ObjectLike(Props(("ServerSideEncryptionConfiguration", Match.AnyValue()))))));
    }

    [Fact]
    public void BucketPolicy_LetsOnlyThisDistributionReadAndList()
    {
        Site.Value.HasResourceProperties("AWS::S3::BucketPolicy", Props(("PolicyDocument", Props(("Statement", Match.ArrayWith(
        [
            Match.ObjectLike(Props(
                ("Effect", "Allow"),
                ("Principal", Props(("Service", "cloudfront.amazonaws.com"))),
                ("Action", Match.ArrayWith(["s3:ListBucket"])),
                ("Condition", Props(("StringEquals", Props(("AWS:SourceArn", Match.AnyValue()))))))),
        ]))))));
    }

    [Fact]
    public void Distribution_RedirectsToHttps_UsesOac_AndRewritesRoutes()
    {
        var behavior = Match.ObjectLike(Props(
            ("ViewerProtocolPolicy", "redirect-to-https"),
            ("FunctionAssociations", Match.ArrayWith([Match.ObjectLike(Props(("EventType", "viewer-request")))]))));
        var config = Match.ObjectLike(Props(
            ("DefaultRootObject", "index.html"),
            ("Origins", Match.ArrayWith([Match.ObjectLike(Props(("OriginAccessControlId", Match.AnyValue())))])),
            ("DefaultCacheBehavior", behavior)));

        Site.Value.HasResourceProperties("AWS::CloudFront::Distribution", Props(("DistributionConfig", config)));
        Site.Value.ResourceCountIs("AWS::CloudFront::OriginAccessControl", 1);
    }

    [Fact]
    public void Headers_SendStrictCspAndHsts()
    {
        Site.Value.HasResourceProperties("AWS::CloudFront::ResponseHeadersPolicy", Props(("ResponseHeadersPolicyConfig", Match.ObjectLike(Props(
            ("SecurityHeadersConfig", Match.ObjectLike(Props(
                ("ContentSecurityPolicy", Props(("ContentSecurityPolicy", SiteSettings.ContentSecurityPolicy), ("Override", true))),
                ("StrictTransportSecurity", Match.ObjectLike(Props(("AccessControlMaxAgeSec", 31_536_000))))))))))));
        Assert.Contains("script-src 'self';", SiteSettings.ContentSecurityPolicy, StringComparison.Ordinal);
    }

    [Fact]
    public void DeployRole_TrustsOnlyTheProductionEnvironmentOfThisRepo()
    {
        Site.Value.HasResourceProperties("AWS::IAM::Role", Props(
            ("RoleName", "gamelens-github-deploy"),
            ("MaxSessionDuration", 3600),
            ("AssumeRolePolicyDocument", Props(("Statement", new object[]
            {
                Match.ObjectLike(Props(
                    ("Action", "sts:AssumeRoleWithWebIdentity"),
                    ("Principal", Props(("Federated", Match.AnyValue()))),
                    ("Condition", Props(("StringEquals", Props(
                        ("token.actions.githubusercontent.com:aud", "sts.amazonaws.com"),
                        ("token.actions.githubusercontent.com:sub", "repo:philipemosv@19894872/gamelens@1507639964:environment:production"))))))),
            }), ("Version", "2012-10-17")))));
    }

    [Fact]
    public void DeployRole_CanOnlyUploadAndInvalidate()
    {
        var policies = Site.Value.FindResources("AWS::IAM::Policy");
        var json = JsonSerializer.Serialize(policies);
        using var doc = JsonDocument.Parse(json);
        var actions = doc.RootElement.EnumerateObject()
            .SelectMany(p => p.Value.GetProperty("Properties").GetProperty("PolicyDocument").GetProperty("Statement").EnumerateArray())
            .SelectMany(s => s.GetProperty("Action") is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray().Select(x => x.GetString()!) : [s.GetProperty("Action").GetString()!])
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(["cloudfront:CreateInvalidation", "s3:DeleteObject", "s3:ListBucket", "s3:PutObject"], actions);
    }

    [Theory]
    [InlineData("/", "/index.html")]
    [InlineData("/games/814380", "/index.html")]
    [InlineData("/games/814380/", "/index.html")]
    [InlineData("/main-NBPFKLKH.js", "/main-NBPFKLKH.js")]
    [InlineData("/favicon.ico", "/favicon.ico")]
    [InlineData("/data/reports/814380.json", "/data/reports/814380.json")]
    [InlineData("/data/reports/missing", "/data/reports/missing")]
    [InlineData("/media/inter-400.woff2", "/media/inter-400.woff2")]
    public void RewriteFunction_SendsRoutesToIndex_AndFilesToS3(string uri, string expected)
    {
        // Runs the real function file in Node (the CDK library already needs Node).
        var script = SiteStack.ReadRewriteFunction()
            + $"\nprocess.stdout.write(handler({{request:{{uri:{JsonSerializer.Serialize(uri)}}}}}).uri);";
        var start = new ProcessStartInfo("node") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        using var node = Process.Start(start)!;
        node.StandardInput.Write(script);
        node.StandardInput.Close();
        var output = node.StandardOutput.ReadToEnd();
        node.WaitForExit();

        Assert.Equal(expected, output);
    }
}

public sealed class GitHubOidcStackTests
{
    private static readonly string[] StsAudience = ["sts.amazonaws.com"];

    [Fact]
    public void Provider_TrustsGitHubTokensForSts()
    {
        var template = Template.FromStack(new GitHubOidcStack(new App(), "Oidc"));

        template.HasResourceProperties("AWS::IAM::OIDCProvider", new Dictionary<string, object>
        {
            ["Url"] = "https://token.actions.githubusercontent.com",
            ["ClientIdList"] = StsAudience,
        });
    }
}
