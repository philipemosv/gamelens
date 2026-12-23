using System.Reflection;

using Amazon.CDK;
using Amazon.CDK.AWS.CloudFront;
using Amazon.CDK.AWS.CloudFront.Origins;
using Amazon.CDK.AWS.IAM;
using Amazon.CDK.AWS.S3;

using Constructs;

namespace GameLens.Infrastructure;

/// <summary>
/// The public site: a private S3 bucket that only this CloudFront distribution may read, and the
/// role GitHub Actions assumes to upload a build. Site files are uploaded by CI, not by CDK.
/// </summary>
public sealed class SiteStack : Stack
{
    /// <summary>Read by the pipeline stack, which publishes reports under data/ (D-040).</summary>
    public IBucket Bucket { get; }

    public SiteStack(Construct scope, string id, IStackProps? props = null)
        : base(scope, id, props)
    {
        var bucket = new Bucket(this, "SiteBucket", new BucketProps
        {
            BlockPublicAccess = BlockPublicAccess.BLOCK_ALL,
            Encryption = BucketEncryption.S3_MANAGED,
            EnforceSSL = true,
            ObjectOwnership = ObjectOwnership.BUCKET_OWNER_ENFORCED,
            // The build can be uploaded again at any time. Empty the bucket before `cdk destroy`.
            RemovalPolicy = RemovalPolicy.DESTROY,
        });

        Bucket = bucket;

        var rewrite = new Function(this, "SpaRewrite", new FunctionProps
        {
            Code = FunctionCode.FromInline(ReadRewriteFunction()),
            Runtime = FunctionRuntime.JS_2_0,
            Comment = "Angular routes to /index.html; files and /data/ untouched",
        });

        var headers = new ResponseHeadersPolicy(this, "SecurityHeaders", new ResponseHeadersPolicyProps
        {
            Comment = "GameLens security headers",
            SecurityHeadersBehavior = new ResponseSecurityHeadersBehavior
            {
                ContentSecurityPolicy = new ResponseHeadersContentSecurityPolicy { ContentSecurityPolicy = SiteSettings.ContentSecurityPolicy, Override = true },
                // No preload: cloudfront.net is not our domain.
                StrictTransportSecurity = new ResponseHeadersStrictTransportSecurity { AccessControlMaxAge = Duration.Days(365), IncludeSubdomains = false, Preload = false, Override = true },
                ContentTypeOptions = new ResponseHeadersContentTypeOptions { Override = true },
                FrameOptions = new ResponseHeadersFrameOptions { FrameOption = HeadersFrameOption.DENY, Override = true },
                ReferrerPolicy = new ResponseHeadersReferrerPolicy { ReferrerPolicy = HeadersReferrerPolicy.STRICT_ORIGIN_WHEN_CROSS_ORIGIN, Override = true },
            },
        });

        var distribution = new Distribution(this, "Site", new DistributionProps
        {
            Comment = "GameLens site",
            DefaultRootObject = "index.html",
            DefaultBehavior = new BehaviorOptions
            {
                // LIST as well as READ: without s3:ListBucket, S3 answers 403 for a missing file.
                // The grant is limited to this distribution (AWS:SourceArn).
                Origin = S3BucketOrigin.WithOriginAccessControl(bucket, new S3BucketOriginWithOACProps
                {
                    OriginAccessLevels = [AccessLevel.READ, AccessLevel.LIST],
                }),
                ViewerProtocolPolicy = ViewerProtocolPolicy.REDIRECT_TO_HTTPS,
                // Follows each file's Cache-Control (set by the deploy job) and compresses.
                CachePolicy = CachePolicy.CACHING_OPTIMIZED,
                ResponseHeadersPolicy = headers,
                FunctionAssociations = [new FunctionAssociation { Function = rewrite, EventType = FunctionEventType.VIEWER_REQUEST }],
            },
            // North America and Europe edges only: cheapest class; other visitors are served from these.
            PriceClass = PriceClass.PRICE_CLASS_100,
            HttpVersion = HttpVersion.HTTP2_AND_3,
            EnableLogging = false,
        });

        // CDK warns that LIST lets a request for "/" list the bucket. Here "/" always becomes
        // /index.html (DefaultRootObject and the rewrite function), and every file is public anyway.
        Annotations.Of(distribution).AcknowledgeWarning(
            "@aws-cdk/aws-cloudfront-origins:listBucketSecurityRisk",
            "DefaultRootObject is set and the viewer-request function rewrites / to /index.html; the content is public.");

        var deployRole = new Role(this, "GitHubDeploy", new RoleProps
        {
            RoleName = "gamelens-github-deploy",
            Description = "GitHub Actions (production environment of this repo) uploads the site build",
            AssumedBy = new WebIdentityPrincipal(GitHubOidcStack.ProviderArn(this), new Dictionary<string, object>
            {
                ["StringEquals"] = new Dictionary<string, object>
                {
                    [$"{SiteSettings.GitHubOidcHost}:aud"] = SiteSettings.GitHubAudience,
                    [$"{SiteSettings.GitHubOidcHost}:sub"] = SiteSettings.DeploySubject,
                },
            }),
            MaxSessionDuration = Duration.Hours(1),
        });
        deployRole.AddToPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Actions = ["s3:ListBucket"],
            Resources = [bucket.BucketArn],
        }));
        deployRole.AddToPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Actions = ["s3:PutObject"],
            Resources = [bucket.ArnForObjects("*")],
        }));
        // data/ belongs to the analysis pipeline (D-040). Nothing is ever deleted by CI: hashed
        // files stay for visitors with an old page open.
        deployRole.AddToPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Effect = Effect.DENY,
            Actions = ["s3:PutObject"],
            Resources = [bucket.ArnForObjects("data/*")],
        }));
        distribution.GrantCreateInvalidation(deployRole);

        new CfnOutput(this, "BucketName", new CfnOutputProps { Value = bucket.BucketName });
        new CfnOutput(this, "DistributionId", new CfnOutputProps { Value = distribution.DistributionId });
        new CfnOutput(this, "SiteUrl", new CfnOutputProps { Value = $"https://{distribution.DistributionDomainName}" });
        new CfnOutput(this, "DeployRoleArn", new CfnOutputProps { Value = deployRole.RoleArn });
    }

    internal static string ReadRewriteFunction()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("spa-rewrite.js")
            ?? throw new InvalidOperationException("spa-rewrite.js is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
