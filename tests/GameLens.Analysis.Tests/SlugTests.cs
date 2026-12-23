namespace GameLens.Analysis.Tests;

public class SlugTests
{
    [Theory]
    [InlineData("Camera in tight spaces!", "camera-in-tight-spaces")]
    [InlineData("  Pokémon-like   grind ", "pokemon-like-grind")]
    [InlineData("!!!", "theme")]
    public void From_MakesAUrlSafeId(string title, string expected)
    {
        Assert.Equal(expected, Slug.From(title));
    }
}
