using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using OpencodeEtProxy.Application;
using OpencodeEtProxy.Processes;

namespace OpencodeEtProxy.Tests.Application;

public sealed class UsageWorkerProcessTests
{
    [Fact]
    public async Task WorkerEntryPoint_ReadsPersonalQuotaWithLibraryDependencyAndRedirectedStreams()
    {
        Assert.Equal("OpencodeEtProxy.Core", typeof(InstallerApplication).Assembly.GetName().Name);
        var worker = Path.Combine(AppContext.BaseDirectory, "OpencodeEtProxy.dll");
        Assert.True(File.Exists(worker), "The worker entry assembly must be copied to the test output.");
        var root = Path.Combine(Path.GetTempPath(), "luna-worker-" + Guid.NewGuid().ToString("N"));
        var home = Path.Combine(root, "codex-home");
        Directory.CreateDirectory(root);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var endpoint = (IPEndPoint)listener.LocalEndpoint;
            var server = ServeUsageAsync();
            var environment = new Dictionary<string, string>
            {
                ["CODEXLB_API_KEY"] = "worker-synthetic-key",
                ["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"] = "0"
            };
            var result = await new SystemProcessRunner().RunAsync("dotnet", [worker, "usage", "--client", "codex", "--json", "--no-prompt", "--url", $"http://127.0.0.1:{endpoint.Port}", "--codex-home", home], root, environment, TimeSpan.FromSeconds(20), cancellation.Token);
            Assert.Equal(ExitCodes.Success, result.ExitCode);
            Assert.Empty(result.StandardError);
            using var document = JsonDocument.Parse(result.StandardOutput);
            Assert.Equal(0, document.RootElement.GetProperty("limits")[0].GetProperty("remaining_value").GetInt64());
            Assert.DoesNotContain("worker-synthetic-key", result.StandardOutput);
            Assert.False(Directory.Exists(home));
            await server;
        }
        finally
        {
            cancellation.Cancel();
            listener.Stop();
            Assert.StartsWith(Path.Combine(Path.GetTempPath(), "luna-worker-"), root);
            Directory.Delete(root, true);
        }

        async Task ServeUsageAsync()
        {
            using var client = await listener.AcceptTcpClientAsync(cancellation.Token);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
            Assert.Equal("GET /v1/usage HTTP/1.1", await reader.ReadLineAsync(cancellation.Token));
            var headers = new List<string>();
            while (await reader.ReadLineAsync(cancellation.Token) is { Length: > 0 } header)
            {
                headers.Add(header);
            }

            Assert.Contains(headers, header => header.Equals("Authorization: Bearer worker-synthetic-key", StringComparison.OrdinalIgnoreCase));
            const string body = """{"limits":[{"source":"api_key_limit","limit_type":"requests","remaining_value":0}]}""";
            var response = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.ASCII.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}");
            await stream.WriteAsync(response, cancellation.Token);
        }
    }
}
