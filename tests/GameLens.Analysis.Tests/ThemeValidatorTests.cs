namespace GameLens.Analysis.Tests;

public class ThemeValidatorTests
{
    private static readonly string[] Reviews =
        ["the camera gets stuck behind walls every single time i fight a boss in a small room and i die"];

    private static ThemeDraft Draft(string title = "Camera in tight spaces", string summary = "The camera loses the target near walls.") =>
        new(title, summary, true, "m");

    [Fact]
    public void Validate_ShortOwnWords_Passes()
    {
        Assert.Empty(ThemeValidator.Validate(Draft(), Reviews));
    }

    [Fact]
    public void Validate_TooLong_IsRejected()
    {
        Assert.NotEmpty(ThemeValidator.Validate(Draft(title: new string('a', 61)), Reviews));
        Assert.NotEmpty(ThemeValidator.Validate(Draft(summary: new string('a', 201)), Reviews));
    }

    [Fact]
    public void Validate_LinksAndMarkup_AreRejected()
    {
        Assert.NotEmpty(ThemeValidator.Validate(Draft(summary: "Buy keys at cheapkeys.com now."), Reviews));
        Assert.NotEmpty(ThemeValidator.Validate(Draft(title: "<b>Camera</b>"), Reviews));
        Assert.NotEmpty(ThemeValidator.Validate(Draft(title: "Camera | lock-on"), Reviews));   // breaks markdown tables
    }

    [Fact]
    public void Validate_CopyingEightWordsFromAReview_IsRejected()
    {
        Assert.NotEmpty(ThemeValidator.Validate(Draft(summary: "Players say the camera gets stuck behind walls every single time."), Reviews));
        Assert.Empty(ThemeValidator.Validate(Draft(summary: "Players say the camera gets stuck behind walls often."), Reviews));
    }

    [Fact]
    public void Validate_CopyWithCurlyApostrophesInTheReview_IsStillRejected()
    {
        string[] reviews = ["honestly it doesn’t matter how many times you try because the boss won’t ever let you breathe"];

        var errors = ThemeValidator.Validate(Draft(summary: "It doesn't matter how many times you try because the boss wins."), reviews);

        Assert.Contains(errors, e => e.Contains("copies", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Free keys at t.me/freekeys")]
    [InlineData("Details on bit.ly/abc123")]
    [InlineData("Visit sekiro.xyz today")]
    public void Validate_ShortLinksAndOtherDomains_AreRejected(string summary)
    {
        Assert.Contains(ThemeValidator.Validate(Draft(summary: summary), Reviews), e => e.Contains("link", StringComparison.Ordinal));
    }
}
