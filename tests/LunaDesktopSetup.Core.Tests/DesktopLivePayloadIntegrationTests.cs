using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpencodeEtProxy.Codex;
using OpencodeEtProxy.CodexLb;
using OpencodeEtProxy.Processes;
using Tomlyn;
using Tomlyn.Model;

namespace LunaDesktopSetup.Core.Tests;

public sealed class DesktopLivePayloadIntegrationTests
{
    [DesktopPayloadFact(Timeout = 120_000)]
    public async Task PluginIdentityAsync_RunningServerMigratesLegacyRegistrationAndRetriesCleanupWithoutChangingCredentials()
    {
        using var environment = new SetupTestEnvironment();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var cancellationToken = timeout.Token;
        var payloadPath = Path.GetFullPath(Environment.GetEnvironmentVariable("LUNA_SETUP_PAYLOAD")!);
        var cliPath = Path.GetFullPath(Environment.GetEnvironmentVariable("LUNA_SETUP_DESKTOP_CLI")!);
        var previousPackage = Path.Combine(environment.Root, "legacy-package");
        ZipFile.ExtractToDirectory(payloadPath, previousPackage);
        var marketplace = Path.Combine(previousPackage, "marketplace");
        var currentPlugin = Path.Combine(marketplace, "plugins", CustomProviderLimits.PluginName);
        var previousPlugin = Path.Combine(marketplace, "plugins", CustomProviderLimits.LegacyPluginName);
        Assert.StartsWith(Path.GetFullPath(environment.Root) + Path.DirectorySeparatorChar, Path.GetFullPath(previousPlugin));
        Directory.Move(currentPlugin, previousPlugin);
        var manifestPath = Path.Combine(previousPlugin, "plugin.json");
        var manifest = JsonNode.Parse(File.ReadAllBytes(manifestPath))!.AsObject();
        manifest["name"] = CustomProviderLimits.LegacyPluginName;
        manifest["version"] = "0.3.1";
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        var catalogPath = Path.Combine(marketplace, ".agents", "plugins", "marketplace.json");
        var catalog = JsonNode.Parse(File.ReadAllBytes(catalogPath))!.AsObject();
        catalog["name"] = CustomProviderLimits.LegacyMarketplaceName;
        catalog["plugins"]![0]!["name"] = CustomProviderLimits.LegacyPluginName;
        catalog["plugins"]![0]!["source"]!["path"] = "./plugins/" + CustomProviderLimits.LegacyPluginName;
        File.WriteAllText(catalogPath, catalog.ToJsonString());
        var mcpPath = Path.Combine(previousPlugin, "mcp.json");
        var mcp = JsonNode.Parse(File.ReadAllBytes(mcpPath))!.AsObject();
        var servers = mcp["mcpServers"]!.AsObject();
        servers[CustomProviderLimits.LegacyPluginName] = servers[CustomProviderLimits.PluginName]!.DeepClone();
        servers.Remove(CustomProviderLimits.PluginName);
        File.WriteAllText(mcpPath, mcp.ToJsonString());
        Directory.CreateDirectory(environment.Paths.CodexHome);
        Directory.CreateDirectory(environment.Paths.WorkingDirectory);
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var authPath = Path.Combine(environment.Paths.CodexHome, "auth.json");
        File.WriteAllText(configPath, "cli_auth_credentials_store = \"file\"\r\nidentity_migration_sentinel = true\r\n[features]\r\nplugins = true\r\n");
        File.WriteAllText(authPath, """{"OPENAI_API_KEY":"synthetic-retained-native-key"}""");
        environment.WritePrivateProfile("https://private.example.test", "synthetic-retained-private-key");
        var retainedFiles = Directory.GetFiles(environment.Paths.PrivateProfileHome).Append(authPath).ToDictionary(path => path, File.ReadAllBytes);
        environment.ProcessChecker.Running = true;
        var runner = new IsolatedProcessRunner(new SystemProcessRunner(), environment.Paths.UserProfile);
        var childEnvironment = new Dictionary<string, string> { ["CODEX_HOME"] = environment.Paths.CodexHome };
        var added = await runner.RunAsync(cliPath, ["plugin", "marketplace", "add", marketplace, "--json"], environment.Paths.WorkingDirectory, childEnvironment, TimeSpan.FromSeconds(30), cancellationToken);
        Assert.Equal(0, added.ExitCode);
        added = await runner.RunAsync(cliPath, ["plugin", "add", CustomProviderLimits.LegacyPluginId, "--json"], environment.Paths.WorkingDirectory, childEnvironment, TimeSpan.FromSeconds(30), cancellationToken);
        Assert.Equal(0, added.ExitCode);
        var failLegacyRemoval = true;
        var interruptedRunner = new TestProcessRunner((call, token) =>
        {
            if (failLegacyRemoval && call.Arguments.SequenceEqual(["plugin", "remove", CustomProviderLimits.LegacyPluginId, "--json"]))
            {
                failLegacyRemoval = false;
                return Task.FromResult(new ProcessResult(1, "", "synthetic-legacy-removal-failure"));
            }

            return runner.RunAsync(call.Executable, call.Arguments, call.WorkingDirectory, call.Environment, call.Timeout, token);
        });
        var locator = new TestDesktopLocator(new DesktopInstallation("isolated-real-cli", cliPath, environment.DesktopLocator.Installation!.ExecutablePath));
        using var httpClient = new HttpClient(new TestHttpHandler(HttpStatusCode.OK));
        var service = new DesktopSetupService(environment.Paths, locator, environment.ProcessChecker, interruptedRunner, new CodexLbClient(httpClient), () => File.OpenRead(payloadPath));
        await using var server = await PersistentNativeAppServerProbe.StartAsync(cliPath, environment.Paths, cancellationToken);
        var before = await ReadCatalogAsync(server, cancellationToken);
        Assert.Contains(before.EnumerateArray(), item => item.GetProperty("name").GetString() == CustomProviderLimits.LegacyPluginName);
        var previousState = await service.DetectAsync(cancellationToken);
        Assert.True(previousState.Plugin.IsInstalled);
        Assert.Equal("0.3.1", previousState.Plugin.InstalledVersion);
        var request = new DesktopSetupRequest("https://unsaved.example.test", "synthetic-unused-draft-key", false, false);

        var interrupted = await service.InstallPluginAsync(request, cancellationToken);

        Assert.False(interrupted.Success);
        var partialConfig = Toml.ToModel(File.ReadAllText(configPath));
        var partialPlugins = (TomlTable)partialConfig["plugins"];
        Assert.True(partialPlugins.ContainsKey(CustomProviderLimits.PluginId));
        Assert.True(partialPlugins.ContainsKey(CustomProviderLimits.LegacyPluginId));
        Assert.All(retainedFiles, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));

        var retried = await service.InstallPluginAsync(request, cancellationToken);

        Assert.True(retried.Success, retried.Message);
        var after = await ReadCatalogAsync(server, cancellationToken);
        Assert.True(after.GetArrayLength() > 0, server.DiagnosticTail);
        var plugin = Assert.Single(after.EnumerateArray());
        Assert.Equal(CustomProviderLimits.PluginName, plugin.GetProperty("name").GetString());
        Assert.Equal(CustomProviderLimits.PluginId, plugin.GetProperty("pluginId").GetString());
        Assert.Equal(JsonValueKind.Null, plugin.GetProperty("toolsError").ValueKind);
        Assert.DoesNotContain("luna", JsonSerializer.Serialize(plugin.GetProperty("tools")), StringComparison.OrdinalIgnoreCase);
        var finalConfig = Toml.ToModel(File.ReadAllText(configPath));
        Assert.Equal(true, finalConfig["identity_migration_sentinel"]);
        Assert.False(((TomlTable)finalConfig["plugins"]).ContainsKey(CustomProviderLimits.LegacyPluginId));
        Assert.False(((TomlTable)finalConfig["marketplaces"]).ContainsKey(CustomProviderLimits.LegacyMarketplaceName));
        Assert.All(retainedFiles, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
        Assert.Equal(previousState.Plugin.AvailableVersion, (await service.DetectAsync(cancellationToken)).Plugin.InstalledVersion);

        var removed = await service.RemovePluginAsync(cancellationToken);
        Assert.True(removed.Success, removed.Message);
        Assert.Empty((await ReadCatalogAsync(server, cancellationToken)).EnumerateArray());
        added = await runner.RunAsync(cliPath, ["plugin", "marketplace", "add", marketplace, "--json"], environment.Paths.WorkingDirectory, childEnvironment, TimeSpan.FromSeconds(30), cancellationToken);
        Assert.Equal(0, added.ExitCode);
        added = await runner.RunAsync(cliPath, ["plugin", "add", CustomProviderLimits.LegacyPluginId, "--json"], environment.Paths.WorkingDirectory, childEnvironment, TimeSpan.FromSeconds(30), cancellationToken);
        Assert.Equal(0, added.ExitCode);
        Assert.True((await service.DetectAsync(cancellationToken)).HasLimitsPlugin);
        var previousCache = Path.Combine(environment.Paths.CodexHome, "plugins", "cache", CustomProviderLimits.LegacyMarketplaceName, CustomProviderLimits.LegacyPluginName);
        var previousCachedWorker = Path.Combine(previousCache, "0.3.1", "bin", "OpencodeEtProxy.exe");
        var deferredCache = Path.Combine(environment.Paths.WorkingDirectory, "recovery", "deferred-plugin-cache.json");
        using (new FileStream(previousCachedWorker, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            removed = await service.RemovePluginAsync(cancellationToken);
            Assert.True(removed.Success, removed.Message);
            Assert.Empty((await ReadCatalogAsync(server, cancellationToken)).EnumerateArray());
            Assert.True(File.Exists(previousCachedWorker));
            Assert.Equal(new[] { CustomProviderLimits.LegacyPluginId }, JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(deferredCache)));
        }

        await server.DisposeAsync();
        environment.ProcessChecker.Running = false;
        removed = await service.RemovePluginAsync(cancellationToken);
        Assert.True(removed.Success, removed.Message);
        Assert.False(Directory.Exists(previousCache));
        Assert.False(File.Exists(deferredCache));
        Assert.All(retainedFiles, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
    }

    [DesktopPayloadFact(Timeout = 120_000)]
    public async Task PluginLifecycleAsync_RealServiceUpdatesRunningAppServerAndDefersPackageCleanup()
    {
        using var environment = new SetupTestEnvironment();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var cancellationToken = timeout.Token;
        var payloadPath = Path.GetFullPath(Environment.GetEnvironmentVariable("LUNA_SETUP_PAYLOAD")!);
        var cliPath = Path.GetFullPath(Environment.GetEnvironmentVariable("LUNA_SETUP_DESKTOP_CLI")!);
        const string previousVersion = "0.3.0";
        const string previousMarker = "<!-- live-previous-payload -->";
        using var shippingArchive = ZipFile.OpenRead(payloadPath);
        var manifestText = ReadEntry(shippingArchive, "marketplace/plugins/custom-provider-limits/plugin.json");
        var manifest = JsonNode.Parse(manifestText)!.AsObject();
        var currentVersion = (string)manifest["version"]!;
        Assert.NotEqual(previousVersion, currentVersion);
        var currentIcon = ReadEntry(shippingArchive, "marketplace/plugins/custom-provider-limits/assets/icon.svg");
        Assert.Contains("</svg>", currentIcon);
        var previousIcon = currentIcon.Replace("</svg>", previousMarker + "</svg>", StringComparison.Ordinal);
        var previousPayload = CreatePreviousPayload(shippingArchive, previousVersion, previousIcon);
        using (var previousArchive = new ZipArchive(new MemoryStream(previousPayload, false), ZipArchiveMode.Read))
        {
            Assert.Equal(ReadEntry(shippingArchive, "marketplace/plugins/custom-provider-limits/mcp.json"), ReadEntry(previousArchive, "marketplace/plugins/custom-provider-limits/mcp.json"));
        }

        Directory.CreateDirectory(environment.Paths.CodexHome);
        Directory.CreateDirectory(environment.Paths.WorkingDirectory);
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        var authPath = Path.Combine(environment.Paths.CodexHome, "auth.json");
        var mainEnvironmentPath = Path.Combine(environment.Paths.CodexHome, ".env");
        File.WriteAllText(configPath, "cli_auth_credentials_store = \"file\"\r\ndesktop_live_sentinel = \"retained\"\r\n[features]\r\nplugins = true\r\n");
        File.WriteAllText(authPath, """{"OPENAI_API_KEY":"synthetic-retained-sign-in"}""");
        File.WriteAllText(mainEnvironmentPath, "UNRELATED_SETTING=\"retained\"\r\n");
        environment.WritePrivateProfile("https://private.example.test", "synthetic-private-key");
        var retainedFiles = Directory.GetFiles(environment.Paths.PrivateProfileHome).Append(authPath).Append(mainEnvironmentPath).ToDictionary(path => path, File.ReadAllBytes);
        environment.ProcessChecker.Running = true;
        var locator = new TestDesktopLocator(new DesktopInstallation("isolated-real-cli", cliPath, environment.DesktopLocator.Installation!.ExecutablePath));
        var runner = new IsolatedProcessRunner(new SystemProcessRunner(), environment.Paths.UserProfile);
        var handler = new TestHttpHandler(HttpStatusCode.OK);
        using var httpClient = new HttpClient(handler);
        var previousService = new DesktopSetupService(environment.Paths, locator, environment.ProcessChecker, runner, new CodexLbClient(httpClient), () => new MemoryStream(previousPayload, false));
        var currentService = new DesktopSetupService(environment.Paths, locator, environment.ProcessChecker, runner, new CodexLbClient(httpClient), () => File.OpenRead(payloadPath));
        var request = new DesktopSetupRequest("https://draft.example.test", "synthetic-unused-draft-key", false, false);
        await using var server = await PersistentNativeAppServerProbe.StartAsync(cliPath, environment.Paths, cancellationToken);
        var before = await ReadCatalogAsync(server, cancellationToken);
        Assert.Empty(before.EnumerateArray());

        var installed = await previousService.InstallPluginAsync(request, cancellationToken);

        Assert.True(installed.Success, installed.Message);
        Assert.True(installed.PluginInstalled);
        Assert.False(installed.ProviderApplied);
        Assert.False(installed.PrivateProfileApplied);
        Assert.Equal(previousIcon, await ReadLaunchIconAsync(server, cancellationToken));
        var previousWorker = PackageWorker(environment.Paths, previousVersion);
        Assert.True(File.Exists(previousWorker));
        AssertRetainedState();

        var updated = await currentService.InstallPluginAsync(request, cancellationToken);

        Assert.True(updated.Success, updated.Message);
        Assert.True(updated.PluginInstalled);
        Assert.False(updated.ProviderApplied);
        Assert.False(updated.PrivateProfileApplied);
        Assert.Equal(currentIcon, await ReadLaunchIconAsync(server, cancellationToken));
        var currentWorker = PackageWorker(environment.Paths, currentVersion);
        Assert.True(File.Exists(previousWorker));
        Assert.True(File.Exists(currentWorker));
        var updatedState = await currentService.DetectAsync(cancellationToken);
        Assert.Equal(currentVersion, updatedState.Plugin.InstalledVersion);
        Assert.False(updatedState.Provider.IsConfigured);
        AssertRetainedState();

        var removed = await currentService.RemovePluginAsync(cancellationToken);

        Assert.True(removed.Success, removed.Message);
        var afterRemoval = await ReadCatalogAsync(server, cancellationToken);
        Assert.Empty(afterRemoval.EnumerateArray());
        var listed = await runner.RunAsync(cliPath, ["plugin", "list", "--json"], environment.Paths.WorkingDirectory, new Dictionary<string, string> { ["CODEX_HOME"] = environment.Paths.CodexHome }, TimeSpan.FromSeconds(30), cancellationToken);
        Assert.Equal(0, listed.ExitCode);
        using var registry = JsonDocument.Parse(listed.StandardOutput);
        Assert.Empty(registry.RootElement.GetProperty("installed").EnumerateArray());
        Assert.False((await currentService.DetectAsync(cancellationToken)).HasLimitsPlugin);
        Assert.True(File.Exists(previousWorker));
        Assert.True(File.Exists(currentWorker));
        AssertRetainedState();
        Assert.All(handler.Requests, uri => Assert.Equal("private.example.test", uri.Host));
        Assert.All(handler.Keys, key => Assert.Equal("synthetic-private-key", key));

        await server.DisposeAsync();
        environment.ProcessChecker.Running = false;
        var cleaned = await currentService.RemovePluginAsync(cancellationToken);

        Assert.True(cleaned.Success, cleaned.Message);
        Assert.False(Directory.Exists(environment.Paths.PackageRoot));
        AssertRetainedState();

        void AssertRetainedState()
        {
            Assert.All(retainedFiles, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
            var config = Toml.ToModel(File.ReadAllText(configPath));
            Assert.Equal("retained", config["desktop_live_sentinel"]);
            Assert.False(config.ContainsKey("model_provider"));
        }
    }

    [DesktopPayloadFact(Timeout = 120_000)]
    public async Task LegacyCommandRemovalAsync_RunningNativeServerUnregistersLockedCacheAndDefersSourceCleanup()
    {
        using var environment = new SetupTestEnvironment();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var cancellationToken = timeout.Token;
        var cliPath = Path.GetFullPath(Environment.GetEnvironmentVariable("LUNA_SETUP_DESKTOP_CLI")!);
        var payloadPath = Path.GetFullPath(Environment.GetEnvironmentVariable("LUNA_SETUP_PAYLOAD")!);
        environment.WriteProvider("https://main.example.test", "synthetic-main-key");
        environment.WritePrivateProfile("https://private.example.test", "synthetic-private-key");
        Directory.CreateDirectory(environment.Paths.WorkingDirectory);
        var configPath = Path.Combine(environment.Paths.CodexHome, "config.toml");
        File.AppendAllText(configPath, "\r\n[features]\r\nplugins = true\r\n");
        var authPath = Path.Combine(environment.Paths.CodexHome, "auth.json");
        File.WriteAllText(authPath, """{"OPENAI_API_KEY":"synthetic-retained-sign-in"}""");
        var retainedFiles = Directory.GetFiles(environment.Paths.PrivateProfileHome).Append(authPath).Append(Path.Combine(environment.Paths.CodexHome, ".env")).ToDictionary(path => path, File.ReadAllBytes);
        var source = Path.Combine(environment.Paths.UserProfile, "plugins", CodexPluginInstaller.PluginName);
        Directory.CreateDirectory(Path.Combine(source, ".codex-plugin"));
        Directory.CreateDirectory(Path.Combine(source, "bin"));
        File.WriteAllText(Path.Combine(source, ".opencode-et-proxy-plugin.json"), """{"owner":"OpencodeEtProxy","version":1}""");
        File.WriteAllText(Path.Combine(source, ".codex-plugin", "plugin.json"), """{"name":"codex-lb-limits","version":"1.0.0","description":"Isolated legacy-removal regression"}""");
        File.WriteAllText(Path.Combine(source, "bin", "OpencodeEtProxy.exe"), "synthetic legacy file held by the native cache");
        var catalogPath = Path.Combine(environment.Paths.UserProfile, ".agents", "plugins", "marketplace.json");
        Directory.CreateDirectory(Path.GetDirectoryName(catalogPath)!);
        File.WriteAllText(catalogPath, """{"name":"personal","plugins":[{"name":"codex-lb-limits","source":{"source":"local","path":"./plugins/codex-lb-limits"}}]}""");
        var runner = new IsolatedProcessRunner(new SystemProcessRunner(), environment.Paths.UserProfile);
        var childEnvironment = new Dictionary<string, string> { ["CODEX_HOME"] = environment.Paths.CodexHome };
        var added = await runner.RunAsync(cliPath, ["plugin", "add", "codex-lb-limits@personal", "--json"], environment.Paths.WorkingDirectory, childEnvironment, TimeSpan.FromSeconds(30), cancellationToken);
        Assert.Equal(0, added.ExitCode);
        var locator = new TestDesktopLocator(new DesktopInstallation("isolated-real-cli", cliPath, environment.DesktopLocator.Installation!.ExecutablePath));
        using var httpClient = new HttpClient(new TestHttpHandler(HttpStatusCode.OK));
        var service = new DesktopSetupService(environment.Paths, locator, environment.ProcessChecker, runner, new CodexLbClient(httpClient), () => File.OpenRead(payloadPath));
        environment.ProcessChecker.Running = true;
        await using var server = await PersistentNativeAppServerProbe.StartAsync(cliPath, environment.Paths, cancellationToken);
        var cache = Path.Combine(environment.Paths.CodexHome, "plugins", "cache", "personal", CodexPluginInstaller.PluginName);
        var cachedExecutable = Path.Combine(cache, "1.0.0", "bin", "OpencodeEtProxy.exe");
        Assert.True(File.Exists(cachedExecutable));
        var deferred = Path.Combine(environment.Paths.WorkingDirectory, "recovery", "deferred-plugin-cache.json");
        using (new FileStream(cachedExecutable, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var removed = await service.RemovePluginAsync(cancellationToken);

            Assert.True(removed.Success, removed.Message);
            var config = Toml.ToModel(File.ReadAllText(configPath));
            Assert.False(config.TryGetValue("plugins", out var plugins) && plugins is TomlTable entries && entries.ContainsKey("codex-lb-limits@personal"));
            Assert.Equal("codex-lb", config["model_provider"]);
            Assert.False((await service.DetectAsync(cancellationToken)).HasLimitsPlugin);
            Assert.True(File.Exists(cachedExecutable));
            Assert.True(File.Exists(Path.Combine(source, ".opencode-et-proxy-plugin.json")));
            Assert.Equal(new[] { "codex-lb-limits@personal" }, JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(deferred)));
            Assert.All(retainedFiles, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
            var current = await server.RequestAsync("config/read", new { includeLayers = true }, cancellationToken);
            Assert.False(current.GetProperty("config").TryGetProperty("plugins", out var livePlugins) && livePlugins.ValueKind == JsonValueKind.Object && livePlugins.TryGetProperty("codex-lb-limits@personal", out _));
        }

        await server.DisposeAsync();
        environment.ProcessChecker.Running = false;
        var cleaned = await service.RemovePluginAsync(cancellationToken);

        Assert.True(cleaned.Success, cleaned.Message);
        Assert.False(Directory.Exists(source));
        Assert.False(Directory.Exists(cache));
        Assert.False(File.Exists(deferred));
        Assert.All(retainedFiles, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
    }

    private static async Task<JsonElement> ReadCatalogAsync(PersistentNativeAppServerProbe server, CancellationToken cancellationToken)
    {
        var status = await server.RequestAsync("mcpServerStatus/list", new { detail = "toolsAndAuthOnly", limit = 100 }, cancellationToken);
        return status.GetProperty("data").Clone();
    }

    private static async Task<string> ReadLaunchIconAsync(PersistentNativeAppServerProbe server, CancellationToken cancellationToken)
    {
        var catalog = await ReadCatalogAsync(server, cancellationToken);
        Assert.True(catalog.GetArrayLength() > 0, server.DiagnosticTail);
        var plugin = Assert.Single(catalog.EnumerateArray(), item => item.GetProperty("pluginId").GetString() == "custom-provider-limits@custom-provider-local" && item.GetProperty("name").GetString() == "custom-provider-limits");
        Assert.Equal(JsonValueKind.Null, plugin.GetProperty("toolsError").ValueKind);
        var tool = Assert.Single(plugin.GetProperty("tools").EnumerateObject(), property => property.Value.GetProperty("name").GetString() == "custom_provider_limits").Value;
        var icon = Assert.Single(tool.GetProperty("icons").EnumerateArray(), item => item.GetProperty("src").GetString()!.StartsWith("data:image/svg+xml;base64,", StringComparison.Ordinal));
        var source = icon.GetProperty("src").GetString()!;
        return Encoding.UTF8.GetString(Convert.FromBase64String(source[(source.IndexOf(',') + 1)..]));
    }

    private static string PackageWorker(DesktopSetupPaths paths, string version)
    {
        return Path.Combine(paths.PackageRoot, version, "marketplace", "plugins", "custom-provider-limits", "bin", "OpencodeEtProxy.exe");
    }

    private static string ReadEntry(ZipArchive archive, string path)
    {
        var entry = Assert.Single(archive.Entries, entry => entry.FullName.Replace('\\', '/') == path);
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static byte[] CreatePreviousPayload(ZipArchive current, string version, string icon)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var source in current.Entries)
            {
                var path = source.FullName.Replace('\\', '/');
                var entry = archive.CreateEntry(path);
                if (path == "marketplace/plugins/custom-provider-limits/plugin.json" || path == "marketplace/plugins/custom-provider-limits/assets/icon.svg")
                {
                    var content = icon;
                    if (path.EndsWith("plugin.json", StringComparison.Ordinal))
                    {
                        var manifest = JsonNode.Parse(ReadEntry(current, path))!.AsObject();
                        manifest["version"] = version;
                        content = manifest.ToJsonString();
                    }

                    using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                    writer.Write(content);
                }
                else
                {
                    using var input = source.Open();
                    using var output = entry.Open();
                    input.CopyTo(output);
                }
            }
        }

        return stream.ToArray();
    }
}
