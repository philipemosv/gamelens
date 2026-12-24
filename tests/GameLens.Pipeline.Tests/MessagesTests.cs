namespace GameLens.Pipeline.Tests;

public sealed class MessagesTests
{
    private const string Valid = """{"schema":1,"requestId":"6f9619ff-8b86-4011-b42d-00cf4fc964ff","appId":1145360,"name":"Hades","requestedAt":"2026-12-15T12:00:00Z"}""";

    [Fact]
    public void ReadCollect_ValidMessage_RoundTrips()
    {
        var request = Messages.ReadCollect(Valid);

        Assert.Equal(1145360u, request.AppId);
        Assert.Equal(request, Messages.ReadCollect(Messages.Write(request)));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"schema":2,"requestId":"6f9619ff-8b86-4011-b42d-00cf4fc964ff","appId":1,"name":"x","requestedAt":"2026-12-15T12:00:00Z"}""")]
    [InlineData("""{"schema":1,"requestId":"6F9619FF-8B86-4011-B42D-00CF4FC964FF","appId":1,"name":"x","requestedAt":"2026-12-15T12:00:00Z"}""")]
    [InlineData("""{"schema":1,"requestId":"../../site","appId":1,"name":"x","requestedAt":"2026-12-15T12:00:00Z"}""")]
    [InlineData("""{"schema":1,"requestId":"6f9619ff-8b86-4011-b42d-00cf4fc964ff","appId":0,"name":"x","requestedAt":"2026-12-15T12:00:00Z"}""")]
    [InlineData("""{"schema":1,"requestId":"6f9619ff-8b86-4011-b42d-00cf4fc964ff","appId":1,"name":"a\nb","requestedAt":"2026-12-15T12:00:00Z"}""")]
    [InlineData("""{"schema":1,"requestId":"6f9619ff-8b86-4011-b42d-00cf4fc964ff","appId":1,"name":" ","requestedAt":"2026-12-15T12:00:00Z"}""")]
    public void ReadCollect_InvalidMessage_IsRejectedForTheDeadLetterQueue(string body)
    {
        Assert.Throws<InvalidMessageException>(() => Messages.ReadCollect(body));
    }

    [Fact]
    public void ReadCollect_InvalidJson_ReasonDoesNotQuoteTheBody()
    {
        var ex = Assert.Throws<InvalidMessageException>(() => Messages.ReadCollect("secret-looking text"));

        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadAnalyze_ValidMessage_RoundTrips()
    {
        var request = new AnalyzeRequest(Messages.Schema, "6f9619ff-8b86-4011-b42d-00cf4fc964ff", 42);

        Assert.Equal(request, Messages.ReadAnalyze(Messages.Write(request)));
    }
}
