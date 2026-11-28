using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpencodeEtProxy.CodexLb;
using OpencodeEtProxy.Processes;
using Tomlyn;
using Tomlyn.Model;

namespace LunaDesktopSetup.Core.Tests;

public sealed class DesktopPayloadIntegrationTests
{
    [DesktopPayloadFact]
    public async Task InstallAndResetAsync_RealDesktopCliMigratesLocalSourceAndRemovesOnlyOwnedRegistration()
    {
        using var environment = new SetupTestEnvironment();
        var payloadPath = Path.GetFullPath(Environment.GetEnvironmentVariable("LUNA_SETUP_PAYLOAD")!);
        var cliPath = Path.GetFullPath(Environment.GetEnvironmentVariable("LUNA_SETUP_DESKTOP_CLI")!);
        var profile = environment.Paths.UserProfile;
        var previousPackage = Path.Combine(environment.Root, "previous-package");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(environment.Paths.CodexHome);
        Directory.CreateDirectory(environment.Paths.WorkingDirectory);
        ZipFile.ExtractToDirectory(payloadPath, previousPackage);
        var previousMarketplace = Path.Combine(previousPackage, "marketplace");
        var expectedVersion = ReadPayloadVersion(payloadPath);
        var processRunner = new IsolatedProcessRunner(new SystemProcessRunner(), profile);
        var childEnvironment = new Dictionary<string, string> { ["CODEX_HOME"] = environment.Paths.CodexHome };
        var addedMarketplace = await processRunner.RunAsync(cliPath, ["plugin", "marketplace", "add", previousMarketplace, "--json"], environment.Paths.WorkingDirectory, childEnvironment, TimeSpan.FromSeconds(60), CancellationToken.None);
        Assert.Equal(0, addedMarketplace.ExitCode);
        var previousInstall = await processRunner.RunAsync(cliPath, ["plugin", "add", "custom-provider-limits@custom-provider-local", "--json"], environment.Paths.WorkingDirectory, childEnvironment, TimeSpan.FromSeconds(60), CancellationToken.None);
        Assert.Equal(0, previousInstall.ExitCode);
        var desktopLocator = new TestDesktopLocator(new DesktopInstallation("isolated-real-cli", cliPath, environment.DesktopLocator.Installation!.ExecutablePath));
        var httpHandler = new TestHttpHandler(HttpStatusCode.OK);
        using var httpClient = new HttpClient(httpHandler);
        var service = new DesktopSetupService(environment.Paths, desktopLocator, environment.ProcessChecker, processRunner, new CodexLbClient(httpClient), () => File.OpenRead(payloadPath));

        var result = await service.InstallPluginAsync(new DesktopSetupRequest("https://provider.example", "isolated-integration-key", false, false), CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.False(result.ProviderApplied);
        Assert.True(result.PrivateProfileApplied);
        Assert.True(result.PluginInstalled);
        var state = await service.DetectAsync(CancellationToken.None);
        Assert.False(state.Provider.IsConfigured);
        Assert.True(state.Plugin.IsInstalled);
        Assert.Equal(expectedVersion, state.Plugin.InstalledVersion);
        var durableMarketplace = Path.Combine(environment.Paths.PackageRoot, expectedVersion, "marketplace");
        var config = Toml.ToModel(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, "config.toml")));
        var source = (string)((TomlTable)((TomlTable)config["marketplaces"])["custom-provider-local"])["source"];
        Assert.Equal(Path.GetFullPath(durableMarketplace), Path.GetFullPath(source).Replace("\\\\?\\", "", StringComparison.Ordinal), StringComparer.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(environment.Paths.CodexHome, ".env")));
        var pluginDirectory = Path.Combine(durableMarketplace, "plugins", "custom-provider-limits");
        Assert.False(File.Exists(Path.Combine(pluginDirectory, "runtime", "node.exe")));
        Assert.True(File.Exists(Path.Combine(pluginDirectory, "bin", "OpencodeEtProxy.exe")));
        var mcp = JsonNode.Parse(File.ReadAllText(Path.Combine(pluginDirectory, "mcp.json")))!;
        Assert.Equal("OpencodeEtProxy.exe", (string?)mcp["mcpServers"]!["custom-provider-limits"]!["command"]);
        Assert.Equal("${PLUGIN_DATA}", (string?)mcp["mcpServers"]!["custom-provider-limits"]!["cwd"]);
        Assert.Equal(pluginDirectory, (string?)mcp["mcpServers"]!["custom-provider-limits"]!["env"]!["CUSTOM_PROVIDER_LIMITS_PACKAGE_ROOT"]);
        Assert.Equal("mcp-server", (string?)mcp["mcpServers"]!["custom-provider-limits"]!["args"]![0]);
        Assert.Contains(Path.Combine(pluginDirectory, "bin"), (string?)mcp["mcpServers"]!["custom-provider-limits"]!["env"]!["PATH"]);
        var listed = await processRunner.RunAsync(cliPath, ["plugin", "list", "--marketplace", "custom-provider-local", "--json"], environment.Paths.WorkingDirectory, childEnvironment, TimeSpan.FromSeconds(60), CancellationToken.None);
        Assert.Equal(0, listed.ExitCode);
        using var installed = JsonDocument.Parse(listed.StandardOutput);
        var plugin = Assert.Single(installed.RootElement.GetProperty("installed").EnumerateArray());
        Assert.Equal("custom-provider-limits@custom-provider-local", plugin.GetProperty("pluginId").GetString());
        Assert.Equal(expectedVersion, plugin.GetProperty("version").GetString());

        var repeated = await service.InstallPluginAsync(new DesktopSetupRequest("https://provider.example", "", true, false), CancellationToken.None);

        Assert.True(repeated.Success, repeated.Message);
        Assert.True(repeated.PluginInstalled);
        Assert.False(repeated.ProviderApplied);

        var authPath = Path.Combine(environment.Paths.CodexHome, "auth.json");
        var historyPath = Path.Combine(environment.Paths.CodexHome, "history.jsonl");
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        File.WriteAllText(authPath, """{"OPENAI_API_KEY":"synthetic-desktop-sign-in"}""");
        File.WriteAllText(historyPath, "synthetic-retained-history");
        File.WriteAllText(configPath, "cli_auth_credentials_store = \"file\"\n" + File.ReadAllText(configPath));

        var removed = await service.RemovePluginAsync(CancellationToken.None);

        Assert.True(removed.Success, removed.Message);
        Assert.True(File.Exists(authPath));
        Assert.True((await service.DetectAsync(CancellationToken.None)).HasSavedKey);
        Assert.False((await service.DetectAsync(CancellationToken.None)).HasLimitsPlugin);
        var keySaved = await service.SaveKeyAsync(new DesktopSetupRequest("https://provider.example", "isolated-replacement-key", false, false), CancellationToken.None);
        Assert.True(keySaved.Success, keySaved.Message);
        Assert.False((await service.DetectAsync(CancellationToken.None)).Provider.IsConfigured);
        Assert.True((await service.ApplyAsync(new DesktopSetupRequest("https://provider.example", "", true, true), CancellationToken.None)).Success);
        Assert.True((await service.UseOpenAiAsync(CancellationToken.None)).Success);
        var nativeState = await service.DetectAsync(CancellationToken.None);
        Assert.True(nativeState.IsNativeProviderActive);
        Assert.True(nativeState.Provider.IsConfigured);
        Assert.False(nativeState.Provider.IsActive);
        Assert.True(nativeState.HasSavedKey);
        Assert.True(nativeState.HasLimitsPlugin);
        Assert.True(File.Exists(authPath));

        var requestsBeforeReset = httpHandler.Requests.Count;
        var reset = await service.ResetAsync(CancellationToken.None);

        Assert.True(reset.Success, reset.Message);
        Assert.False(File.Exists(authPath));
        Assert.Equal("synthetic-retained-history", File.ReadAllText(historyPath));
        var loginStatus = await processRunner.RunAsync(cliPath, ["login", "status"], environment.Paths.WorkingDirectory, childEnvironment, TimeSpan.FromSeconds(60), CancellationToken.None);
        Assert.Equal(1, loginStatus.ExitCode);
        Assert.Contains("Not logged in", loginStatus.StandardError + loginStatus.StandardOutput);
        Assert.Equal(requestsBeforeReset, httpHandler.Requests.Count);
        Assert.False((await service.DetectAsync(CancellationToken.None)).HasCustomSetup);
        Assert.False(Directory.Exists(environment.Paths.PrivateProfileHome));
        Assert.False(Directory.Exists(environment.Paths.PackageRoot));
        Assert.True(Directory.Exists(previousMarketplace));
        var resetConfig = Toml.ToModel(File.ReadAllText(Path.Combine(environment.Paths.CodexHome, "config.toml")));
        Assert.False(resetConfig.TryGetValue("plugins", out var pluginEntries) && ((TomlTable)pluginEntries).ContainsKey("custom-provider-limits@custom-provider-local"));
        Assert.False(resetConfig.TryGetValue("marketplaces", out var marketplaceEntries) && ((TomlTable)marketplaceEntries).ContainsKey("custom-provider-local"));
        Assert.True((await service.ResetAsync(CancellationToken.None)).Success);

        static string ReadPayloadVersion(string path)
        {
            using var archive = ZipFile.OpenRead(path);
            var entry = Assert.Single(archive.Entries, entry => entry.FullName.Replace('\\', '/') == "marketplace/plugins/custom-provider-limits/plugin.json");
            using var manifestStream = entry.Open();
            using var manifest = JsonDocument.Parse(manifestStream);
            return manifest.RootElement.GetProperty("version").GetString()!;
        }
    }
}
