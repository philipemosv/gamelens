namespace GameLens.Analysis.Tests;

public class ReviewTextTests
{
    [Fact]
    public void Clean_CollapsesWhitespace_AndCapsTheLength()
    {
        Assert.Equal("a b c", ReviewText.Clean("  a \n\n b\t c  "));
        Assert.Equal(ReviewText.MaxLength, ReviewText.Clean(new string('x', 5000)).Length);
    }

    [Fact]
    public void IsEligible_ShortReview_IsRejected()
    {
        Assert.False(ReviewText.IsEligible("Great game, 10/10, would parry again."));
    }

    [Fact]
    public void IsEligible_AsciiArt_IsRejected()
    {
        var art = string.Concat(Enumerable.Repeat("░░▒▒▓▓██ ", 20));

        Assert.False(ReviewText.IsEligible(ReviewText.Clean(art)));
    }

    [Fact]
    public void DuplicateKey_IgnoresCaseSpacingAndPunctuation()
    {
        Assert.Equal(ReviewText.DuplicateKey("Git gud, scrub!"), ReviewText.DuplicateKey("git   GUD scrub"));
    }
}
