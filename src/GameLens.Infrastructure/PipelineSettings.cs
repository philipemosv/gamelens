namespace GameLens.Infrastructure;

internal static class PipelineSettings
{
    public const string CollectQueueName = "gamelens-collect";
    public const string AnalyzeQueueName = "gamelens-analyze";

    /// <summary>SecureString created by the owner (README); CloudFormation cannot create SecureStrings, and the key must not be in a template.</summary>
    public const string DeepSeekKeyParameter = "/gamelens/deepseek-api-key";

    /// <summary>The only model the analyzer may call (D-033).</summary>
    public const string EmbeddingModelArn = "arn:aws:bedrock:us-east-1::foundation-model/cohere.embed-v4:0";

    /// <summary>Instances per function: rates in appsettings.json are per instance, so global rate = this × that (D-040).</summary>
    public const int MaxConcurrency = 2;

    /// <summary>Where `dotnet publish src/GameLens.Functions` writes the zip contents, relative to the repository root.</summary>
    public const string FunctionsPublishDirectory = "artifacts/functions";
}
