using System.Net;
using System.Text.Json;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.CodexLb;
using OpencodeEtProxy.Tests.CodexLb;

namespace OpencodeEtProxy.Tests.Application;

internal sealed class LunaUsageTestEnvironment : IDisposable
{
    private readonly HttpClient httpClient;

    public LunaUsageTestEnvironment()
    {
        Root = Path.Combine(Path.GetTempPath(), "luna-native-reader-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "connection.json"), """{"baseUrl":"https://example.test"}""");
        Environment = new Dictionary<string, string> { ["LOCALAPPDATA"] = Root, ["CODEX_HOME"] = Path.Combine(Root, "normal") };
        httpClient = new HttpClient(new FakeHttpMessageHandler(request =>
        {
            Requests++;
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal(ExpectedKey, request.Headers.Authorization?.Parameter);
            Assert.Equal("/v1/usage", request.RequestUri?.AbsolutePath);
            return new HttpResponseMessage(StatusCode) { Content = new StringContent(Body) };
        }));
    }

    public string Root { get; }
    public string PrivateHome => Path.Combine(Root, "OpencodeEtProxy", "LunaLimits", "codex-home");
    public Dictionary<string, string> Environment { get; }
    public string ExpectedKey { get; set; } = "synthetic-key";
    public int Requests { get; private set; }
    public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.OK;
    public string Body { get; set; } = """{"limits":[{"source":"api_key_limit","remaining_value":0}],"account_pool_usage":{"primary":99}}""";

    public LunaUsageReader CreateReader()
    {
        return new LunaUsageReader(new CodexLbClient(httpClient), Root, name => Environment.GetValueOrDefault(name));
    }

    public static void WriteHome(string home, string server, string key, bool managed)
    {
        Directory.CreateDirectory(home);
        var marker = managed ? "# Managed by Luna Limits.\r\n" : string.Empty;
        File.WriteAllText(Path.Combine(home, "config.toml"), marker + "[model_providers.codex-lb]\r\nbase_url = " + JsonSerializer.Serialize(server) + "\r\n");
        File.WriteAllText(Path.Combine(home, ".env"), new CodexEnvEditor().Apply(marker, key));
    }

    public void Dispose()
    {
        httpClient.Dispose();
        Assert.StartsWith(Path.Combine(Path.GetTempPath(), "luna-native-reader-"), Root);
        Directory.Delete(Root, true);
    }
}
