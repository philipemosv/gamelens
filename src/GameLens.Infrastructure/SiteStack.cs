using System.Reflection;

using Amazon.CDK;
using Amazon.CDK.AWS.Apigatewayv2;
using Amazon.CDK.AWS.CloudFront;
using Amazon.CDK.AWS.CloudFront.Origins;
using Amazon.CDK.AWS.IAM;
using Amazon.CDK.AWS.Lambda;
using Amazon.CDK.AWS.Logs;
using Amazon.CDK.AWS.S3;
using Amazon.CDK.AwsApigatewayv2Integrations;

using Constructs;

using Distribution = Amazon.CDK.AWS.CloudFront.Distribution;
using Function = Amazon.CDK.AWS.CloudFront.Function;
using FunctionProps = Amazon.CDK.AWS.CloudFront.FunctionProps;

namespace GameLens.Infrastructure;

public sealed class SiteStackProps : StackProps
{
    public required DatabaseAccess Database { get; init; }

    /// <summary>Folder with the published functions (becomes the zip of the API function).</summary>
    public required string FunctionsAsset { get; init; }
}

/// <summary>
/// The public site: a private S3 bucket that only this CloudFront distribution may read, and the
/// role GitHub Actions assumes to upload a build. Site files are uploaded by CI, not by CDK.
/// The same distribution serves the API at /api/* (no CORS: one origin for the browser) and
/// game thumbnails from Steam's CDN at /store_item_assets/* (D-043).
/// </summary>
public sealed class SiteStack : Stack
{
    /// <summary>Read by the pipeline stack, which publishes reports under data/ (D-040).</summary>
    public IBucket Bucket { get; }

    public SiteStack(Construct scope, string id, SiteStackProps props)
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

        var api = Api(bucket, props);
        var apiDomain = Fn.Select(2, Fn.Split("/", api.ApiEndpoint));
        var thumbnails = new Function(this, "ThumbnailAllowlist", new FunctionProps
        {
            Code = FunctionCode.FromInline(ReadFunction("thumbnail-allowlist.js")),
            Runtime = FunctionRuntime.JS_2_0,
            Comment = "Only game capsules and key art pass to the Steam CDN origin",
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
            AdditionalBehaviors = new Dictionary<string, IBehaviorOptions>
            {
                // Never cached; every header but Host goes to API Gateway, which needs its own Host.
                ["/api/*"] = new BehaviorOptions
                {
                    Origin = new HttpOrigin(apiDomain, new HttpOriginProps
                    {
                        ProtocolPolicy = OriginProtocolPolicy.HTTPS_ONLY,
                        ReadTimeout = Duration.Seconds(30),
                    }),
                    ViewerProtocolPolicy = ViewerProtocolPolicy.HTTPS_ONLY,
                    AllowedMethods = AllowedMethods.ALLOW_ALL,
                    CachePolicy = CachePolicy.CACHING_DISABLED,
                    OriginRequestPolicy = OriginRequestPolicy.ALL_VIEWER_EXCEPT_HOST_HEADER,
                    ResponseHeadersPolicy = headers,
                },
                // Game capsules from Steam's CDN, cached at the edge. Same origin as the page, so the
                // CSP stays 'self'. On a cache miss CloudFront still sends the visitor's IP to Steam
                // in X-Forwarded-For (it always adds it for custom origins).
                ["/store_item_assets/*"] = new BehaviorOptions
                {
                    Origin = new HttpOrigin(SiteSettings.SteamCdnHost, new HttpOriginProps { ProtocolPolicy = OriginProtocolPolicy.HTTPS_ONLY }),
                    ViewerProtocolPolicy = ViewerProtocolPolicy.REDIRECT_TO_HTTPS,
                    AllowedMethods = AllowedMethods.ALLOW_GET_HEAD,
                    CachePolicy = CachePolicy.CACHING_OPTIMIZED,
                    ResponseHeadersPolicy = headers,
                    FunctionAssociations = [new FunctionAssociation { Function = thumbnails, EventType = FunctionEventType.VIEWER_REQUEST }],
                },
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

        OperationsDashboard.Add(this, api, distribution);

        new CfnOutput(this, "BucketName", new CfnOutputProps { Value = bucket.BucketName });
        new CfnOutput(this, "DistributionId", new CfnOutputProps { Value = distribution.DistributionId });
        new CfnOutput(this, "SiteUrl", new CfnOutputProps { Value = $"https://{distribution.DistributionDomainName}" });
        new CfnOutput(this, "DeployRoleArn", new CfnOutputProps { Value = deployRole.RoleArn });
        new CfnOutput(this, "ApiEndpoint", new CfnOutputProps { Value = api.ApiEndpoint });
    }

    /// <summary>
    /// HTTP API (US$ 1 per million requests) with one route, POST /api/analyses, to one function.
    /// Throttled for the whole stage: HTTP APIs cannot limit per client IP, so the database caps
    /// (D-043) are what bound the cost. The execute-api URL also works without CloudFront; the
    /// same throttle and caps apply there.
    /// </summary>
    private HttpApi Api(Bucket bucket, SiteStackProps props)
    {
        var function = LambdaFunctions.New(this, "Api", PipelineSettings.ApiFunctionName, "ApiFunction", Code.FromAsset(props.FunctionsAsset),
            512, Duration.Seconds(25),
            new Dictionary<string, string>
            {
                ["GAMELENS_SITE_BUCKET"] = bucket.BucketName,
                ["GAMELENS_COLLECT_QUEUE_URL"] = $"https://sqs.{Region}.amazonaws.com/{Account}/{PipelineSettings.CollectQueueName}",
            }, "GameLens API (POST /api/analyses)");
        // Caps the instances, and so the parallel calls a burst of visitors can make to the database.
        ((Amazon.CDK.AWS.Lambda.CfnFunction)function.Node.DefaultChild!).ReservedConcurrentExecutions = SiteSettings.ApiReservedConcurrency;
        LambdaFunctions.AddDatabase(function, props.Database);

        // The queue lives in the pipeline stack, which depends on this one: referenced by name, not by a CloudFormation reference.
        LambdaFunctions.Allow(function, ["sqs:SendMessage"], $"arn:aws:sqs:{Region}:{Account}:{PipelineSettings.CollectQueueName}");
        LambdaFunctions.Allow(function, ["s3:ListBucket"], bucket.BucketArn);
        LambdaFunctions.Allow(function, ["s3:GetObject"], bucket.ArnForObjects("data/reports/*"));
        LambdaFunctions.Allow(function, ["s3:PutObject"], bucket.ArnForObjects("data/status/*"));

        // Same alarm metric as the pipeline: an error here means a visitor's request was lost.
        new MetricFilter(this, "ApiErrors", new MetricFilterProps
        {
            LogGroup = function.LogGroup,
            FilterPattern = FilterPattern.StringValue("$.LogLevel", "=", "Error"),
            MetricNamespace = "GameLens",
            MetricName = "PipelineErrors",
            MetricValue = "1",
        });

        var api = new HttpApi(this, "HttpApi", new HttpApiProps
        {
            ApiName = "gamelens-api",
            Description = "GameLens public API, behind the site's CloudFront at /api/*",
            CreateDefaultStage = false,
        });
        new HttpStage(this, "DefaultStage", new HttpStageProps
        {
            HttpApi = api,
            StageName = "$default",
            AutoDeploy = true,
            Throttle = new ThrottleSettings { RateLimit = SiteSettings.ApiRatePerSecond, BurstLimit = SiteSettings.ApiBurst },
        });
        api.AddRoutes(new AddRoutesOptions
        {
            Path = "/api/analyses",
            Methods = [Amazon.CDK.AWS.Apigatewayv2.HttpMethod.POST],
            Integration = new HttpLambdaIntegration("AnalysesIntegration", function),
        });
        return api;
    }

    internal static string ReadRewriteFunction() => ReadFunction("spa-rewrite.js");

    internal static string ReadFunction(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"{name} is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
