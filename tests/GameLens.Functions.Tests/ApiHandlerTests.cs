using System.Text;

using Amazon.Lambda.APIGatewayEvents;

using GameLens.Pipeline;

namespace GameLens.Functions.Tests;

public sealed class ApiHandlerTests
{
    private static APIGatewayHttpApiV2ProxyRequest Post(string? body, bool base64 = false) => new()
    {
        RouteKey = ApiHandler.Route,
        Body = body is null ? null : base64 ? Convert.ToBase64String(Encoding.UTF8.GetBytes(body)) : body,
        IsBase64Encoded = base64,
    };

    [Theory]
    [InlineData("{\"appId\":504230}", false, 504230u)]
    [InlineData("{\"appId\":504230}", true, 504230u)]
    [InlineData("{\"appId\":2147483647}", false, 2147483647u)]
    [InlineData("{\"appId\":2147483648}", false, null)]
    [InlineData("{\"appId\":0}", false, null)]
    [InlineData("{\"appId\":-1}", false, null)]
    [InlineData("{\"appId\":1.5}", false, null)]
    [InlineData("{\"appId\":\"504230\"}", false, null)]
    [InlineData("[504230]", false, null)]
    [InlineData("not json", false, null)]
    [InlineData("", false, null)]
    public void ReadAppId_AcceptsOnlyAPositiveIntegerAppId(string body, bool base64, uint? expected)
    {
        Assert.Equal(expected, ApiHandler.ReadAppId(Post(body, base64)));
    }

    [Fact]
    public void ReadAppId_BodyOverTheLimit_IsRejected()
    {
        var body = "{\"appId\":504230,\"pad\":\"" + new string('x', ApiHandler.MaxBodyBytes) + "\"}";

        Assert.Null(ApiHandler.ReadAppId(Post(body)));
    }

    [Fact]
    public void Reply_WithRetryAfter_SetsTheHeaderAndTheField_AndIsNeverCached()
    {
        var response = ApiHandler.Reply(new RequestReply(429, RequestReply.DailyLimit, 3600));

        Assert.Equal(429, response.StatusCode);
        Assert.Equal("{\"state\":\"daily-limit\",\"retryAfterSeconds\":3600}", response.Body);
        Assert.Equal("3600", response.Headers["Retry-After"]);
        Assert.Equal("no-store", response.Headers["Cache-Control"]);
    }

    [Fact]
    public async Task Handle_OtherRoute_Is404WithoutCallingAnything()
    {
        var response = await ApiHandler.HandleAsync(new APIGatewayHttpApiV2ProxyRequest { RouteKey = "GET /api/analyses" }, null!,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, TestContext.Current.CancellationToken);

        Assert.Equal(404, response.StatusCode);
    }
}
