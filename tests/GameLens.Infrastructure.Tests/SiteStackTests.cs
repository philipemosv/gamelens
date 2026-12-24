using System.Diagnostics;
using System.Text.Json;

using Amazon.CDK;
using Amazon.CDK.Assertions;

using GameLens.Infrastructure;

namespace GameLens.Infrastructure.Tests;

public sealed class SiteStackTests
{
    private static readonly Lazy<Template> Site = new(() => TestStacks.Site);
    private static readonly string[] GetHead = ["GET", "HEAD"];

    private static Dictionary<string, object> Props(params (string Key, object Value)[] items) => items.ToDictionary(i => i.Key, i => i.Value);

    [Fact]
    public void Bucket_IsPrivateAndEncrypted()
    {
        Site.Value.HasResourceProperties("AWS::S3::Bucket", Props(
            ("PublicAccessBlockConfiguration", Props(("BlockPublicAcls", true), ("BlockPublicPolicy", true), ("IgnorePublicAcls", true), ("RestrictPublicBuckets", true))),
            ("BucketEncryption", Match.ObjectLike(Props(("ServerSideEncryptionConfiguration", Match.AnyValue()))))));
    }

    [Fact]
    public void BucketPolicy_AllowsOnlyThisDistribution_AndDeniesPlainHttp()
    {
        var statements = Statements("AWS::S3::BucketPolicy");
        var allows = statements.Where(st => st.GetProperty("Effect").GetString() == "Allow").ToList();

        Assert.NotEmpty(allows);
        Assert.All(allows, st =>
        {
            Assert.Equal("cloudfront.amazonaws.com", st.GetProperty("Principal").GetProperty("Service").GetString());
            var sourceArn = st.GetProperty("Condition").GetProperty("StringEquals").GetProperty("AWS:SourceArn").GetRawText();
            Assert.Contains("SiteE53D7754", sourceArn, StringComparison.Ordinal);   // the distribution's logical id
        });
        Assert.Equal(["s3:GetObject", "s3:ListBucket"], allows.SelectMany(Actions).Order(StringComparer.Ordinal));
        Assert.Contains(statements, st => st.GetProperty("Effect").GetString() == "Deny"
            && st.GetProperty("Condition").GetProperty("Bool").GetProperty("aws:SecureTransport").GetString() == "false");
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
        const string Csp = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; "
            + "font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'none'; frame-ancestors 'none'";

        Site.Value.HasResourceProperties("AWS::CloudFront::ResponseHeadersPolicy", Props(("ResponseHeadersPolicyConfig", Match.ObjectLike(Props(
            ("SecurityHeadersConfig", Match.ObjectLike(Props(
                ("ContentSecurityPolicy", Props(("ContentSecurityPolicy", Csp), ("Override", true))),
                ("FrameOptions", Props(("FrameOption", "DENY"), ("Override", true))),
                ("StrictTransportSecurity", Match.ObjectLike(Props(("AccessControlMaxAgeSec", 31_536_000))))))))))));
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
    public void DeployRole_CanOnlyUploadOutsideDataAndInvalidate()
    {
        var granted = Statements("AWS::IAM::Policy", role: "GitHubDeploy")
            .SelectMany(st => Actions(st).Select(a => $"{st.GetProperty("Effect").GetString()} {a} on {Resource(st)}"))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
        [
            "Allow cloudfront:CreateInvalidation on distribution/SiteE53D7754",
            "Allow s3:ListBucket on SiteBucket397A1860",
            "Allow s3:PutObject on SiteBucket397A1860/*",
            "Deny s3:PutObject on SiteBucket397A1860/data/*",
        ], granted);

        var role = Resources("AWS::IAM::Role").Single(r => r.GetProperty("Properties").TryGetProperty("RoleName", out var n) && n.GetString() == "gamelens-github-deploy")
            .GetProperty("Properties");
        Assert.False(role.TryGetProperty("ManagedPolicyArns", out _));
        Assert.False(role.TryGetProperty("Policies", out _));
    }

    private static List<JsonElement> Resources(string type)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(Site.Value.FindResources(type)));
        return [.. doc.RootElement.EnumerateObject().Select(p => p.Value.Clone())];
    }

    /// <param name="role">Only policies attached to a role whose logical id contains this.</param>
    private static List<JsonElement> Statements(string type, string? role = null) =>
        [.. Resources(type)
            .Where(r => role is null || r.GetProperty("Properties").GetProperty("Roles").GetRawText().Contains(role, StringComparison.Ordinal))
            .SelectMany(r => r.GetProperty("Properties").GetProperty("PolicyDocument").GetProperty("Statement").EnumerateArray())];

    private static IEnumerable<string> Actions(JsonElement statement) =>
        statement.GetProperty("Action") is { ValueKind: JsonValueKind.Array } many
            ? many.EnumerateArray().Select(a => a.GetString()!)
            : [statement.GetProperty("Action").GetString()!];

    /// <summary>A readable resource: logical ids and suffixes from the CloudFormation intrinsic, no account or partition.</summary>
    private static string Resource(JsonElement statement)
    {
        var raw = statement.GetProperty("Resource").GetRawText();
        var ids = System.Text.RegularExpressions.Regex.Matches(raw, @"(Site[A-Za-z0-9]+|distribution/|/data/[a-z]+/\*|/data/\*|/\*)")
            .Select(m => m.Value).ToList();
        return string.Concat(ids);
    }

    [Fact]
    public void Distribution_SendsApiToApiGateway_Uncached_WithEveryMethod()
    {
        var api = Match.ObjectLike(Props(
            ("PathPattern", "/api/*"),
            ("ViewerProtocolPolicy", "https-only"),
            ("AllowedMethods", Match.ArrayWith(["POST"])),
            ("CachePolicyId", "4135ea2d-6df8-44a3-9df3-4b5a84be39ad"),            // Managed-CachingDisabled
            ("OriginRequestPolicyId", "b689b0a8-53d0-40ab-baf2-68738e2966ac")));   // Managed-AllViewerExceptHostHeader
        Site.Value.HasResourceProperties("AWS::CloudFront::Distribution", Props(("DistributionConfig", Match.ObjectLike(Props(
            ("CacheBehaviors", Match.ArrayWith([api])))))));
    }

    [Fact]
    public void Distribution_ServesSteamThumbnails_ThroughTheAllowlist()
    {
        var thumbnails = Match.ObjectLike(Props(
            ("PathPattern", "/store_item_assets/*"),
            ("AllowedMethods", GetHead),
            ("FunctionAssociations", Match.ArrayWith([Match.ObjectLike(Props(("EventType", "viewer-request")))]))));
        Site.Value.HasResourceProperties("AWS::CloudFront::Distribution", Props(("DistributionConfig", Match.ObjectLike(Props(
            ("CacheBehaviors", Match.ArrayWith([thumbnails])),
            ("Origins", Match.ArrayWith([Match.ObjectLike(Props(("DomainName", "shared.akamai.steamstatic.com")))])))))));
    }

    [Fact]
    public void Api_HasOneRoute_AndAStageThrottle()
    {
        Site.Value.ResourceCountIs("AWS::ApiGatewayV2::Route", 1);
        Site.Value.HasResourceProperties("AWS::ApiGatewayV2::Route", Props(("RouteKey", "POST /api/analyses")));
        Site.Value.HasResourceProperties("AWS::ApiGatewayV2::Stage", Props(
            ("StageName", "$default"),
            ("DefaultRouteSettings", Match.ObjectLike(Props(("ThrottlingRateLimit", 1), ("ThrottlingBurstLimit", 5))))));
    }

    [Fact]
    public void ApiFunction_HasReservedConcurrency_AndATimeoutBelowTheGateway()
    {
        Site.Value.HasResourceProperties("AWS::Lambda::Function", Props(
            ("FunctionName", "gamelens-api"), ("Timeout", 25), ("ReservedConcurrentExecutions", 5), ("Runtime", "dotnet10")));
    }

    [Fact]
    public void ApiFunction_CanOnlyReadReports_WriteStatus_QueueOneGame_AndCallTheDatabase()
    {
        var granted = Statements("AWS::IAM::Policy", role: "ApiServiceRole")
            .SelectMany(st => Actions(st).Select(a => $"{a} on {ApiResource(st)}"))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
        [
            "rds-data:ExecuteStatement on cluster",
            "s3:GetObject on SiteBucket397A1860/data/reports/*",
            "s3:ListBucket on SiteBucket397A1860",
            "s3:PutObject on SiteBucket397A1860/data/status/*",
            "secretsmanager:GetSecretValue on secret",
            "sqs:SendMessage on gamelens-collect",
        ], granted);

        static string ApiResource(JsonElement st)
        {
            var raw = st.GetProperty("Resource").GetRawText();
            return raw.Contains(":cluster:", StringComparison.Ordinal) ? "cluster"
                : raw.Contains("DatabaseSecret", StringComparison.Ordinal) ? "secret"
                : raw.Contains("gamelens-collect", StringComparison.Ordinal) ? "gamelens-collect"
                : Resource(st);
        }
    }

    [Theory]
    [InlineData("/store_item_assets/steam/apps/504230/capsule_231x87.jpg", "pass")]
    [InlineData("/store_item_assets/steam/apps/504230/library_hero.jpg", "pass")]
    [InlineData("/store_item_assets/steam/apps/504230/library_hero_2x.jpg", "403")]
    [InlineData("/store_item_assets/steam/apps/504230/header.jpg", "403")]
    [InlineData("/store_item_assets/steam/apps/abc/capsule_231x87.jpg", "403")]
    [InlineData("/store_item_assets/steam/apps/504230/capsule_231x87.jpg/../../x", "403")]
    [InlineData("/store_item_assets/other/file.js", "403")]
    public void ThumbnailFunction_PassesOnlyCapsulesAndKeyArt(string uri, string expected)
    {
        var output = RunFunction(SiteStack.ReadFunction("thumbnail-allowlist.js"),
            $"var r = handler({{request:{{uri:{JsonSerializer.Serialize(uri)}, querystring:{{a:{{value:'1'}}}}}}}});"
            + "process.stdout.write(r.statusCode ? String(r.statusCode) : (Object.keys(r.querystring).length === 0 ? 'pass' : 'querystring kept'));");

        Assert.Equal(expected, output);
    }

    private static string RunFunction(string source, string call)
    {
        // Runs the real function file in Node (the CDK library already needs Node).
        var start = new ProcessStartInfo("node") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        using var node = Process.Start(start)!;
        node.StandardInput.Write(source + "\n" + call);
        node.StandardInput.Close();
        var output = node.StandardOutput.ReadToEnd();
        node.WaitForExit();
        return output;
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
        var output = RunFunction(SiteStack.ReadRewriteFunction(), $"process.stdout.write(handler({{request:{{uri:{JsonSerializer.Serialize(uri)}}}}}).uri);");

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
