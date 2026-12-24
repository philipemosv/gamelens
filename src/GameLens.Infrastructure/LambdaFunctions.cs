using Amazon.CDK;
using Amazon.CDK.AWS.IAM;
using Amazon.CDK.AWS.Lambda;
using Amazon.CDK.AWS.Logs;

using Constructs;

namespace GameLens.Infrastructure;

/// <summary>The shape every GameLens function shares: .NET 10 on arm64, one zip, logs kept two weeks.</summary>
internal static class LambdaFunctions
{
    public static Function New(Construct scope, string id, string name, string handlerClass, Code code, int memoryMb, Duration timeout,
        Dictionary<string, string> environment, string description)
    {
        var logs = new LogGroup(scope, id + "Logs", new LogGroupProps
        {
            LogGroupName = "/aws/lambda/" + name,
            // The default is "never expire": logs would be stored (and billed) forever.
            Retention = RetentionDays.TWO_WEEKS,
            RemovalPolicy = RemovalPolicy.DESTROY,
        });
        return new Function(scope, id, new FunctionProps
        {
            FunctionName = name,
            Runtime = Runtime.DOTNET_10,
            Architecture = Architecture.ARM_64,
            Handler = $"GameLens.Functions::GameLens.Functions.{handlerClass}::HandleAsync",
            Code = code,
            MemorySize = memoryMb,
            Timeout = timeout,
            Environment = environment,
            LogGroup = logs,
            Description = description,
        });
    }

    public static void Allow(Function function, string[] actions, params string[] resources) =>
        function.AddToRolePolicy(new PolicyStatement(new PolicyStatementProps { Actions = actions, Resources = resources }));

    /// <summary>Environment of a function that uses the database.</summary>
    public static void AddDatabase(Function function, DatabaseAccess database)
    {
        function.AddEnvironment("GAMELENS_DB_CLUSTER_ARN", database.Cluster.ClusterArn);
        function.AddEnvironment("GAMELENS_DB_SECRET_ARN", database.Secret.SecretArn);
        function.AddEnvironment("GAMELENS_DB_NAME", database.DatabaseName);

        // Least privilege: one statement at a time on this cluster (no batch, no transactions), and
        // only this secret. The Data API reads the secret with the caller's own permissions.
        Allow(function, ["rds-data:ExecuteStatement"], database.Cluster.ClusterArn);
        Allow(function, ["secretsmanager:GetSecretValue"], database.Secret.SecretArn);
    }
}
