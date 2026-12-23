using GameLens.Core.Games;
using GameLens.Core.Reviews;
using GameLens.Core.Steam;

namespace GameLens.Publishing.Tests;

public sealed class PublishRunTests : IDisposable
{
    private static readonly Game Sekiro = new("Sekiro", new SteamAppId(814380), new DateOnly(2019, 3, 21), new DateOnly(2019, 3, 21));
    private static readonly Game Hades = new("Hades", new SteamAppId(1145360), new DateOnly(2019, 12, 10), new DateOnly(2020, 9, 17));

    private static readonly System.Text.Json.JsonSerializerOptions WebJson = new(System.Text.Json.JsonSerializerDefaults.Web);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "gamelens-publish-" + Guid.NewGuid().ToString("N"));
    private string Data => Path.Combine(_root, "data");
    private string Out => Path.Combine(_root, "out");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private void WriteSeries(Game game, params MonthlyScore[] months)
    {
        var dir = Path.Combine(Data, game.AppId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(dir);
        var series = new MonthlySeries(new DateTimeOffset(2020, 1, 15, 0, 0, 0, TimeSpan.Zero), months);
        File.WriteAllText(Path.Combine(dir, "monthly.json"), System.Text.Json.JsonSerializer.Serialize(series, WebJson));
    }

    [Fact]
    public void Publish_EveryGameHasASeries_WritesReportsAndIndex()
    {
        WriteSeries(Sekiro, new MonthlyScore("2019-12", 9, 1));
        WriteSeries(Hades, new MonthlyScore("2019-12", 5, 0));

        var result = PublishRun.Publish([Sekiro, Hades], Data, Out);

        Assert.True(result.Published);
        Assert.Equal(2, result.Changed);
        Assert.True(File.Exists(Path.Combine(Out, "games.json")));
        Assert.True(File.Exists(Path.Combine(Out, "reports", "1145360.json")));
    }

    [Fact]
    public void Publish_AGameWithoutASeries_WritesNothing()
    {
        WriteSeries(Sekiro, new MonthlyScore("2019-12", 9, 1));

        var result = PublishRun.Publish([Sekiro, Hades], Data, Out);

        Assert.False(result.Published);
        Assert.Equal(["Hades"], result.Missing);
        Assert.False(Directory.Exists(Out));
    }

    [Fact]
    public void Publish_AnInvalidSeries_ThrowsBeforeWritingAnyFile()
    {
        WriteSeries(Sekiro, new MonthlyScore("2019-12", 9, 1));
        WriteSeries(Hades, new MonthlyScore("2019-10", 5, 0), new MonthlyScore("2019-12", 5, 0));

        Assert.Throws<InvalidDataException>(() => PublishRun.Publish([Sekiro, Hades], Data, Out));
        Assert.False(Directory.Exists(Out));
    }

    [Fact]
    public void Publish_AGameWithThemes_FillsTheAnalysis_AndOneWithoutStaysPartial()
    {
        WriteSeries(Sekiro, new MonthlyScore("2019-12", 9, 1));
        WriteSeries(Hades, new MonthlyScore("2019-12", 5, 0));
        var analysis = new Core.Analysis.AnalysisResult(new DateOnly(2019, 1, 1), new DateOnly(2019, 12, 31), 10, 5, 5, "t", "d",
            [new("camera", "Camera", "It wobbles.", 0.4, 2)], [new("combat", "Combat", "It is tight.", 0.6, 3)]);
        var dir = Path.Combine(Data, "814380", "analysis");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "themes.json"), System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(analysis, WebJson));

        var result = PublishRun.Publish([Sekiro, Hades], Data, Out);

        var sekiro = result.Reports.Single(r => r.AppId == 814380);
        Assert.Equal(10, sekiro.Analysis?.ReviewsAnalyzed);
        Assert.Equal("camera", sekiro.Complaints.Single().Id);
        Assert.Null(result.Reports.Single(r => r.AppId == 1145360).Analysis);
    }

    private void PublishSekiroWithThemes()
    {
        WriteSeries(Sekiro, new MonthlyScore("2019-12", 9, 1));
        var analysis = new Core.Analysis.AnalysisResult(new DateOnly(2019, 1, 1), new DateOnly(2019, 12, 31), 10, 5, 5, "t", "d",
            [new("camera", "Camera", "It wobbles.", 0.4, 2)], [new("combat", "Combat", "It is tight.", 0.6, 3)]);
        var dir = Path.Combine(Data, "814380", "analysis");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "themes.json"), System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(analysis, WebJson));
        Assert.True(PublishRun.Publish([Sekiro], Data, Out).Published);
        File.Delete(Path.Combine(dir, "themes.json"));
    }

    [Fact]
    public void Publish_ThemesFileMissingForAReportWithThemes_WritesNothing()
    {
        PublishSekiroWithThemes();
        var before = File.ReadAllText(Path.Combine(Out, "reports", "814380.json"));

        var result = PublishRun.Publish([Sekiro], Data, Out);

        Assert.False(result.Published);
        Assert.Equal(["Sekiro"], result.WouldLoseThemes);
        Assert.Equal(before, File.ReadAllText(Path.Combine(Out, "reports", "814380.json")));
    }

    [Fact]
    public void Publish_ThemesFileMissing_WithAllowDroppingThemes_PublishesAPartialReport()
    {
        PublishSekiroWithThemes();

        var result = PublishRun.Publish([Sekiro], Data, Out, allowDroppingThemes: true);

        Assert.True(result.Published);
        Assert.Null(result.Reports.Single().Analysis);
    }

    [Fact]
    public void Publish_AnEmptyThemesFile_IsInvalidData()
    {
        WriteSeries(Sekiro, new MonthlyScore("2019-12", 9, 1));
        var dir = Path.Combine(Data, "814380", "analysis");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "themes.json"), "{}");

        Assert.Throws<InvalidDataException>(() => PublishRun.Publish([Sekiro], Data, Out));
    }
}
