using GameLens.Core.Games;
using GameLens.Core.Reviews;
using GameLens.Core.Steam;

namespace GameLens.Publishing.Tests;

public class ReportBuilderTests
{
    private static readonly Game Sekiro = new("Sekiro", new SteamAppId(814380), new DateOnly(2019, 3, 21), new DateOnly(2019, 3, 21));

    /// <summary>The input behind contracts/report.v1.example.json.</summary>
    private static readonly MonthlySeries Series = new(
        new DateTimeOffset(2019, 6, 10, 12, 0, 0, 789, TimeSpan.Zero),
        [
            new MonthlyScore("2019-03", 100, 20),
            new MonthlyScore("2019-04", 0, 0),
            new MonthlyScore("2019-05", 50, 5),
            new MonthlyScore("2019-06", 7, 1, Partial: true),
        ]);

    private static byte[] Contract(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "contracts", name));

    [Fact]
    public void Serialize_Report_MatchesTheCommittedContractExampleByteForByte()
    {
        var bytes = ContractJson.Serialize(ReportBuilder.Build(Sekiro, Series));

        Assert.Equal(System.Text.Encoding.UTF8.GetString(Contract("report.v1.example.json")), System.Text.Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void Serialize_Index_MatchesTheCommittedContractExampleByteForByte()
    {
        var bytes = ContractJson.Serialize(ReportBuilder.BuildIndex([ReportBuilder.Build(Sekiro, Series)]));

        Assert.Equal(System.Text.Encoding.UTF8.GetString(Contract("games.v1.example.json")), System.Text.Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void ReadReport_TheThemesExampleRoundTripsUnchanged()
    {
        // Proves the C# records and the stage 3 theme shape agree with the example the web app uses.
        var original = Contract("report.v1.with-themes.example.json");
        using var stream = new MemoryStream(original);

        var report = ContractJson.ReadReport(stream);

        Assert.Equal(3, report.Complaints.Count);
        Assert.Equal("combat", report.Praise[0].Id);
        Assert.Equal(System.Text.Encoding.UTF8.GetString(original), System.Text.Encoding.UTF8.GetString(ContractJson.Serialize(report)));
    }

    [Fact]
    public void Build_IsDeterministic()
    {
        Assert.Equal(ContractJson.Serialize(ReportBuilder.Build(Sekiro, Series)), ContractJson.Serialize(ReportBuilder.Build(Sekiro, Series)));
    }

    [Fact]
    public void Build_AsOfComesFromTheData_TruncatedToSeconds()
    {
        Assert.Equal(new DateTimeOffset(2019, 6, 10, 12, 0, 0, TimeSpan.Zero), ReportBuilder.Build(Sekiro, Series).AsOf);
    }

    [Fact]
    public void Build_WithoutThemes_IsPartial()
    {
        var report = ReportBuilder.Build(Sekiro, Series);

        Assert.Null(report.Analysis);
        Assert.Empty(report.Complaints);
        Assert.Empty(report.Praise);
    }

    [Theory]
    [InlineData(157, 183, 85.8)]
    [InlineData(1, 8, 12.5)]
    [InlineData(1, 3, 33.3)]
    [InlineData(2, 3, 66.7)]
    [InlineData(1, 16, 6.3)]     // 6.25 → 6.3: half away from zero, not banker's rounding (6.2)
    [InlineData(0, 0, 0)]        // no reviews: 0, not NaN
    public void Percent_RoundsToOneDecimalHalfAwayFromZero(int part, int total, double expected)
    {
        Assert.Equal(expected, ReportBuilder.Percent(part, total));
    }

    [Fact]
    public void BuildIndex_SortsByNameAndPointsToEachReport()
    {
        var hades = new Game("Hades", new SteamAppId(1145360), new DateOnly(2019, 12, 10), new DateOnly(2020, 9, 17));

        var index = ReportBuilder.BuildIndex([ReportBuilder.Build(Sekiro, Series), ReportBuilder.Build(hades, Series)]);

        Assert.Equal(["Hades", "Sekiro"], index.Games.Select(g => g.Name));
        Assert.Equal("reports/1145360.json", index.Games[0].ReportPath);
    }

    [Fact]
    public void MergeIndex_ReplacesTheSameGameAndKeepsOthersSorted()
    {
        var hades = new Game("Hades", new SteamAppId(1145360), new DateOnly(2019, 12, 10), new DateOnly(2020, 9, 17));
        var current = ReportBuilder.BuildIndex([ReportBuilder.Build(Sekiro, Series), ReportBuilder.Build(hades, Series)]);
        var newer = new MonthlySeries(Series.AsOf, [new MonthlyScore("2019-03", 1, 1)]);
        var celeste = new Game("Celeste", new SteamAppId(504230), new DateOnly(2018, 1, 25), new DateOnly(2018, 1, 25));

        var merged = ReportBuilder.MergeIndex(ReportBuilder.MergeIndex(current, ReportBuilder.Build(Sekiro, newer)), ReportBuilder.Build(celeste, newer));

        Assert.Equal(["Celeste", "Hades", "Sekiro"], merged.Games.Select(g => g.Name));
        Assert.Equal(2, merged.Games.Single(g => g.Name == "Sekiro").TotalReviews);
        Assert.Equal(current.Games.Single(g => g.Name == "Hades"), merged.Games.Single(g => g.Name == "Hades"));
    }

    [Fact]
    public void MergeIndex_NoIndexYet_StartsOne()
    {
        var merged = ReportBuilder.MergeIndex(null, ReportBuilder.Build(Sekiro, Series));

        Assert.Equal([814380u], merged.Games.Select(g => g.AppId));
    }

    [Fact]
    public void WriteIfChanged_DoesNotRewriteIdenticalContent()
    {
        var path = Path.Combine(Path.GetTempPath(), "gamelens-tests", Guid.NewGuid().ToString("N"), "r.json");
        try
        {
            Assert.True(PublishedFiles.WriteIfChanged(path, [1, 2, 3]));
            Assert.False(PublishedFiles.WriteIfChanged(path, [1, 2, 3]));
            Assert.True(PublishedFiles.WriteIfChanged(path, [1, 2, 4]));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void Build_AMissingMonth_IsRejected()
    {
        var gap = new MonthlySeries(Series.AsOf, [new MonthlyScore("2019-03", 1, 0), new MonthlyScore("2019-05", 1, 0)]);

        var ex = Assert.Throws<InvalidDataException>(() => ReportBuilder.Build(Sekiro, gap));
        Assert.Contains("2019-03 to 2019-05", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_APartialMonthBeforeTheLast_IsRejected()
    {
        var bad = new MonthlySeries(Series.AsOf, [new MonthlyScore("2019-03", 1, 0, Partial: true), new MonthlyScore("2019-04", 1, 0)]);

        Assert.Throws<InvalidDataException>(() => ReportBuilder.Build(Sekiro, bad));
    }

    [Fact]
    public void Build_AcrossAYearBoundary_IsContiguous()
    {
        var series = new MonthlySeries(Series.AsOf, [new MonthlyScore("2019-12", 1, 0), new MonthlyScore("2020-01", 1, 0)]);

        Assert.Equal(2, ReportBuilder.Build(Sekiro, series).Monthly.Count);
    }

    [Fact]
    public void Serialize_ReportWithThemes_MatchesTheCommittedContractExampleByteForByte()
    {
        static Core.Analysis.AnalysedTheme T(string id, string title, string summary, double share) => new(id, title, summary, share, 0);
        var analysis = new Core.Analysis.AnalysisResult(
            new DateOnly(2019, 3, 21), new DateOnly(2019, 6, 9), 120, 80, 40, "titan", "deepseek",
            [
                T("difficulty-spikes", "Difficulty spikes", "Some bosses feel far harder than the areas before them.", 0.42),
                T("camera", "Camera in tight spaces", "The camera loses the target near walls and in small rooms.", 0.31),
                T("pc-performance", "PC performance", "Stutter and frame drops on some hardware.", 0.12),
            ],
            [
                T("combat", "Combat and parrying", "Deflecting attacks makes fights tense and rewarding.", 0.58),
                T("level-design", "Level design", "Vertical, interconnected areas worth exploring.", 0.27),
                T("art-direction", "Art direction", "A striking take on Sengoku-era Japan.", 0.19),
            ]);

        var bytes = ContractJson.Serialize(ReportBuilder.Build(Sekiro, Series, analysis));

        Assert.Equal(System.Text.Encoding.UTF8.GetString(Contract("report.v1.with-themes.example.json")), System.Text.Encoding.UTF8.GetString(bytes));
    }
}
