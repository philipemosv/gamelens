using GameLens.Core.Steam;

namespace GameLens.Core.Tests.Steam;

public class SteamAppIdTests
{
    [Fact]
    public void Constructor_RejectsZero()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SteamAppId(0));
    }

    [Theory]
    [InlineData("814380", 814380u)]
    [InlineData("1", 1u)]
    public void TryParse_AcceptsPositiveIntegers(string text, uint expected)
    {
        Assert.True(SteamAppId.TryParse(text, out var appId));
        Assert.Equal(expected, appId.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData(" 814380")]
    [InlineData("8143.80")]
    [InlineData("abc")]
    [InlineData("99999999999")]
    public void TryParse_RejectsInvalidInput(string? text)
    {
        Assert.False(SteamAppId.TryParse(text, out _));
    }

    [Fact]
    public void Default_IsNotValid()
    {
        Assert.False(default(SteamAppId).IsValid);
        Assert.True(new SteamAppId(814380).IsValid);
    }

    [Fact]
    public void ToString_ReturnsTheNumber()
    {
        Assert.Equal("814380", new SteamAppId(814380).ToString());
    }
}
