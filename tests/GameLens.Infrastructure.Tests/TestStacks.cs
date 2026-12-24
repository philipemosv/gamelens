using Amazon.CDK;
using Amazon.CDK.Assertions;

namespace GameLens.Infrastructure.Tests;

/// <summary>The four stacks as Program.cs wires them, with a placeholder functions folder.</summary>
internal static class TestStacks
{
    private static readonly Lazy<(Template Data, Template Site, Template Pipeline)> Default = new(() => Build());

    public static Template Data => Default.Value.Data;

    public static Template Site => Default.Value.Site;

    public static Template Pipeline => Default.Value.Pipeline;

    public static (Template Data, Template Site, Template Pipeline) Build(string? alertEmail = null)
    {
        var app = new App();
        var env = new Amazon.CDK.Environment { Account = "111122223333", Region = "us-east-2" };
        var asset = Path.Combine(Path.GetTempPath(), "gamelens-functions-asset");
        Directory.CreateDirectory(asset);
        File.WriteAllText(Path.Combine(asset, "GameLens.Functions.dll"), "placeholder");

        var data = new DataStack(app, "Data", new StackProps { Env = env });
        var site = new SiteStack(app, "Site", new SiteStackProps { Env = env, Database = data.Access, FunctionsAsset = asset });
        var pipeline = new PipelineStack(app, "Pipeline", new PipelineStackProps
        {
            Env = env,
            SiteBucket = site.Bucket,
            Database = data.Access,
            FunctionsAsset = asset,
            AlertEmail = alertEmail,
        });
        return (Template.FromStack(data), Template.FromStack(site), Template.FromStack(pipeline));
    }
}
