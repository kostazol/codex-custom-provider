using OpencodeEtProxy.CodexLb;

namespace OpencodeEtProxy.Tests.CodexLb;

public sealed class CodexLbConnectionTests
{
    [Theory]
    [InlineData("https://example.test/team", "https://example.test/team/")]
    [InlineData("https://example.test/team/v1/", "https://example.test/team/")]
    [InlineData("https://example.test/team/backend-api/codex/", "https://example.test/team/")]
    [InlineData("http://localhost:1234/v1", "http://localhost:1234/")]
    public void Constructor_EndpointSuffix_PreservesDeploymentPath(string url, string root)
    {
        var connection = new CodexLbConnection(url);

        Assert.Equal(root, connection.BaseUri.ToString());
        Assert.Equal(root + "v1/", connection.OpenAiBaseUri.ToString());
        Assert.Equal(root + "backend-api/codex", connection.CodexBaseUri.ToString());
        Assert.Equal(root + "backend-api/codex/models", connection.CodexModelsUri.ToString());
    }

    [Theory]
    [InlineData("https://user:secret@example.test")]
    [InlineData("https://@example.test")]
    [InlineData("https://example.test/v1/../v1")]
    [InlineData("https://example.test?key=secret")]
    [InlineData("https://example.test#secret")]
    [InlineData("https://example.test/v1/v1")]
    [InlineData("https://example.test/v1/backend-api/codex")]
    [InlineData("https://example.test/backend-api/codex/v1")]
    [InlineData("https://example.test/backend-api/codex/backend-api/codex")]
    [InlineData("https://example.test/v1/models")]
    [InlineData("https://example.test/%76%31")]
    [InlineData("https://example.test/%2e%2e/v1")]
    [InlineData("https://example.test/a//v1")]
    [InlineData("http://example.test")]
    [InlineData("not-a-url")]
    public void Constructor_InvalidUrl_RejectsWithoutEchoingInput(string url)
    {
        var error = Assert.Throws<ArgumentException>(() => new CodexLbConnection(url));

        Assert.DoesNotContain(url, error.Message);
        Assert.DoesNotContain("secret", error.Message);
    }
}
