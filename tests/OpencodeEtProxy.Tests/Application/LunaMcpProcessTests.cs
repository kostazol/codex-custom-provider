using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace OpencodeEtProxy.Tests.Application;

public sealed class LunaMcpProcessTests
{
    [Fact]
    public async Task RealStdioEntryPoint_ExposesCompatibleUiAndPersonalQuotaFailuresAndClosesCleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), "luna-native-mcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../desktop-plugin"));
        try
        {
            foreach (var directory in new[] { "ui", "assets" })
            {
                Directory.CreateDirectory(Path.Combine(root, directory));
                foreach (var path in Directory.GetFiles(Path.Combine(source, directory)))
                {
                    File.Copy(path, Path.Combine(root, directory, Path.GetFileName(path)));
                }
            }

            File.Copy(Path.Combine(source, "connection.json"), Path.Combine(root, "connection.json"));
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Command = "dotnet",
                Arguments = [Path.Combine(AppContext.BaseDirectory, "OpencodeEtProxy.dll"), "mcp-server"],
                WorkingDirectory = Path.GetTempPath(),
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["CODEX_HOME"] = Path.Combine(root, "home"),
                    ["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"] = "0",
                    ["CUSTOM_PROVIDER_LIMITS_PACKAGE_ROOT"] = root,
                    ["LUNA_CODEX_HOME"] = "relative-home",
                    ["LOCALAPPDATA"] = root,
                    ["CODEXLB_API_KEY"] = null
                }
            });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);
            var serverInfo = Assert.IsType<Implementation>(client.ServerInfo);
            Assert.Equal("custom-provider-limits", serverInfo.Name);
            Assert.Equal("Custom Provider Limits", serverInfo.Title);
            Assert.Equal("0.4.5", serverInfo.Version);
            var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
            Assert.Equal(new[] { "custom_provider_limits", "custom_provider_usage" }, tools.Select(tool => tool.Name));
            Assert.DoesNotContain("luna", JsonSerializer.Serialize(tools.Select(tool => tool.ProtocolTool)), StringComparison.OrdinalIgnoreCase);
            var launch = tools[0].ProtocolTool;
            Assert.True(launch.Annotations!.ReadOnlyHint);
            Assert.False(launch.Annotations.DestructiveHint);
            Assert.Equal(LunaMcpServer.ResourceUri, (string?)launch.Meta!["ui"]!["resourceUri"]);
            Assert.Equal("global", (string?)launch.Meta["openai/ui"]!["entrypoints"]![0]!["type"]);
            Assert.Equal("thread", (string?)launch.Meta["openai/ui"]!["entrypoints"]![1]!["type"]);
            var resources = await client.ListResourcesAsync(cancellationToken: timeout.Token);
            Assert.Single(resources);
            Assert.Empty(await client.ListResourceTemplatesAsync(cancellationToken: timeout.Token));
            var resource = await client.ReadResourceAsync(LunaMcpServer.ResourceUri, cancellationToken: timeout.Token);
            var html = Assert.IsType<TextResourceContents>(Assert.Single(resource.Contents));
            Assert.Equal("text/html;profile=mcp-app", html.MimeType);
            Assert.Contains("Custom Provider Limits", html.Text);
            Assert.DoesNotContain("luna", html.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("ui/initialize", html.Text);
            Assert.DoesNotContain("CUSTOM_PROVIDER_LIMITS_APP_SCRIPT", html.Text);
            Assert.DoesNotContain("CODEXLB_API_KEY", html.Text);
            Assert.Equal("fullscreen", (string?)html.Meta!["openai/ui"]!["availableDisplayModes"]![1]);
            var unavailable = await client.CallToolAsync("custom_provider_limits", cancellationToken: timeout.Token);
            Assert.False(unavailable.IsError);
            Assert.Equal("unavailable", unavailable.StructuredContent!.Value.GetProperty("status").GetString());
            var refreshed = await client.CallToolAsync("custom_provider_usage", cancellationToken: timeout.Token);
            Assert.True(refreshed.IsError);
            var legacyResource = await client.ReadResourceAsync("ui://luna-limits/dashboard", cancellationToken: timeout.Token);
            Assert.Equal(html.Text, Assert.IsType<TextResourceContents>(Assert.Single(legacyResource.Contents)).Text);
            var legacyRefresh = await client.CallToolAsync("luna_usage", cancellationToken: timeout.Token);
            Assert.True(legacyRefresh.IsError);
            await Assert.ThrowsAsync<McpProtocolException>(() => client.CallToolAsync("custom_provider_usage", new Dictionary<string, object?> { ["key"] = "synthetic" }, cancellationToken: timeout.Token).AsTask());
            await Assert.ThrowsAsync<McpProtocolException>(() => client.ReadResourceAsync("file:///unrelated", cancellationToken: timeout.Token).AsTask());
            Assert.False(Directory.Exists(Path.Combine(root, "home")));
        }
        finally
        {
            Assert.StartsWith(Path.Combine(Path.GetTempPath(), "luna-native-mcp-"), root);
            Directory.Delete(root, true);
        }
    }
}
