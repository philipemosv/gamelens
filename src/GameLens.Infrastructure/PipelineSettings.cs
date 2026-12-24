namespace GameLens.Infrastructure;

internal static class PipelineSettings
{
    public const string CollectQueueName = "gamelens-collect";
    public const string AnalyzeQueueName = "gamelens-analyze";
    public const string ImporterName = "gamelens-import-catalog";
    public const string ApiFunctionName = "gamelens-api";

    public const string PipelineErrorsAlarm = "gamelens-pipeline-errors";
    public const string CatalogImportFailedAlarm = "gamelens-catalog-import-failed";
    public const string DatabaseAwakeAlarm = "gamelens-database-awake";

    public static string DeadLetterQueue(string queue) => queue + "-dlq";

    public static string DeadLetterAlarm(string queue) => queue + "-dlq-not-empty";

    /// <summary>Every alarm, by name: the dashboard (in the site stack) shows them without a cross-stack export (D-049).</summary>
    public static readonly string[] AlarmNames =
    [
        PipelineErrorsAlarm, CatalogImportFailedAlarm, DatabaseAwakeAlarm, DeadLetterAlarm(CollectQueueName), DeadLetterAlarm(AnalyzeQueueName),
    ];

    /// <summary>Every function, by name (the collect and analyze functions are named after their queues).</summary>
    public static readonly string[] FunctionNames = [ApiFunctionName, CollectQueueName, AnalyzeQueueName, ImporterName];

    /// <summary>AI evaluation in CI (D-052): fixtures under this prefix of the data bucket, read by this role.</summary>
    public const string EvalPrefix = "eval/";
    public const string EvalRoleName = "gamelens-eval-ci";

    /// <summary>The GitHub environment "eval" of this repository, with immutable owner and repository ids, like the deploy role (D-037).</summary>
    public const string EvalSubject = "repo:philipemosv@19894872/gamelens@1507639964:environment:eval";

    public const int CollectMaxReceiveCount = 5;

    /// <summary>3, not the recommended 5: every analysis attempt may pay for uncached calls.</summary>
    public const int AnalyzeMaxReceiveCount = 3;

    /// <summary>SecureString created by the owner (scripts/set-steam-key.sh): the Steam Web API key for the catalog import.</summary>
    public const string SteamKeyParameter = "/gamelens/steam-api-key";

    /// <summary>SecureString created by the owner (README); CloudFormation cannot create SecureStrings, and the key must not be in a template.</summary>
    public const string DeepSeekKeyParameter = "/gamelens/deepseek-api-key";

    /// <summary>The only model the analyzer may call (D-033).</summary>
    public const string EmbeddingModelArn = "arn:aws:bedrock:us-east-1::foundation-model/cohere.embed-v4:0";

    /// <summary>Instances per function: rates in appsettings.json are per instance, so global rate = this × that (D-040).</summary>
    public const int MaxConcurrency = 2;

    /// <summary>Where `dotnet publish src/GameLens.Functions` writes the zip contents, relative to the repository root.</summary>
    public const string FunctionsPublishDirectory = "artifacts/functions";
}
