using System.Text;

namespace GameLens.Publishing.Tests;

public sealed class CatalogIndexTests
{
    [Theory]
    [InlineData("Pokémon: Red", new[] { "pokemon", "red" })]
    [InlineData("  Hollow   Knight ", new[] { "hollow", "knight" })]
    [InlineData("S.T.A.L.K.E.R. 2", new[] { "s", "t", "a", "l", "k", "e", "r", "2" })]
    [InlineData("東方", new string[0])]
    public void Words_LowerCaseWithoutAccentsOrPunctuation(string name, string[] expected)
    {
        Assert.Equal(expected, CatalogIndex.Words(name));
    }

    [Theory]
    [InlineData("Elden Ring", new[] { "eld", "rin" })]
    [InlineData("The Witcher 3: Wild Hunt", new[] { "hun", "wil", "wit" })]
    [InlineData("Lies of P", new[] { "lie" })]
    [InlineData("Ys", new[] { "ys" })]
    [InlineData("The End", new[] { "end" })]
    [InlineData("東方", new string[0])]
    public void Keys_ThreeLetterPrefixesOfRealWords_ElseTheFirstWord(string name, string[] expected)
    {
        Assert.Equal(expected, CatalogIndex.Keys(name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Build_PutsAGameInEachOfItsShards_ShortNamesFirst()
    {
        var shards = CatalogIndex.Build([new(3, "Hollow Knight Silksong"), new(1, "Hollow Knight"), new(2, "Hades")]);

        Assert.Equal(["Hollow Knight", "Hollow Knight Silksong"], shards["hol"].Select(g => g.Name));
        Assert.Equal([3u], shards["sil"].Select(g => g.AppId));
        Assert.Equal([2u], shards["had"].Select(g => g.AppId));
    }

    [Fact]
    public void SerializeShard_IsCompactAndKeepsUnicode()
    {
        var json = Encoding.UTF8.GetString(CatalogIndex.SerializeShard([new(1, "Pokémon \"Red\"")]));

        Assert.Equal("{\"schemaVersion\":1,\"games\":[[1,\"Pokémon \\\"Red\\\"\"]]}", json);
    }

    [Theory]
    [InlineData(570u, 0u)]
    [InlineData(9999u, 0u)]
    [InlineData(10000u, 1u)]
    [InlineData(1285190u, 128u)]
    public void IdShard_IsTheAppIdDividedByTenThousand(uint appId, uint expected)
    {
        Assert.Equal(expected, CatalogIndex.IdShard(appId));
    }
}
