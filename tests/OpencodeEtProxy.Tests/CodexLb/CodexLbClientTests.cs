using System.Net;
using System.Text;
using OpencodeEtProxy.CodexLb;

namespace OpencodeEtProxy.Tests.CodexLb;

public sealed class CodexLbClientTests
{
    [Fact]
    public async Task GetModelsAsync_ValidResponse_ReturnsModelsAndBearerHeader()
    {
        string? authorization = null;
        var handler = new FakeHttpMessageHandler(request =>
        {
            authorization = request.Headers.Authorization?.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":[{\"id\":\"gpt-5.6-terra\"}]}", Encoding.UTF8, "application/json") };
        });
        var client = new CodexLbClient(new HttpClient(handler));

        var models = await client.GetModelsAsync(new Uri("https://example.test/v1/"), "secret-value", CancellationToken.None);

        Assert.Equal("Bearer secret-value", authorization);
        Assert.Equal("gpt-5.6-terra", Assert.Single(models).Id);
    }

    [Fact]
    public async Task GetModelsAsync_Unauthorized_ThrowsSafeMessage()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var client = new CodexLbClient(new HttpClient(handler));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetModelsAsync(new Uri("https://example.test/v1/"), "secret-value", CancellationToken.None));

        Assert.DoesNotContain("secret-value", error.Message);
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
    }
}
